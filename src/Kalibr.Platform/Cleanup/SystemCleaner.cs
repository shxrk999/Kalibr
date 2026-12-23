using System.Diagnostics;
using System.Runtime.InteropServices;
using Kalibr.Core.Cleanup;
using Kalibr.Core.Safety;
using Kalibr.Core.Services;
using Kalibr.Platform.SystemImpl;
using Microsoft.Win32;

namespace Kalibr.Platform.Cleanup;

public sealed record CleanupItemResult(string ItemId, string Title, long Bytes, int Skipped, string Message, bool Ok);

/// <summary>
/// Очистка системы. Удаляется только содержимое проверенных папок; ссылки (junction, symlink) не раскрываются,
/// занятые файлы пропускаются. Команды Windows: wsreset, DISM, takeown/icacls (по SID «Администраторы»), vssadmin, powercfg.
/// </summary>
public sealed partial class SystemCleaner
{
    private static readonly Guid FolderDownloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid FolderLocalAppDataLow = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");
    private readonly IServiceManager services;

    public SystemCleaner(IServiceManager services)
    {
        this.services = services;
    }

    public static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

    public static string WindowsOld => Path.Combine(SystemDrive, "Windows.old");

    /// <summary>Известные папки для CleanupPaths.Resolve.</summary>
    public static string? Folder(string name) => name switch
    {
        "TEMP" => Path.GetTempPath().TrimEnd('\\'),
        "LOCALAPPDATA" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOCALAPPDATALOW" => KnownFolder(FolderLocalAppDataLow),
        "PROGRAMDATA" => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "WINDIR" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "DOWNLOADS" => KnownFolder(FolderDownloads),
        "STEAM" => SteamPath(),
        "CHROME_PROFILES" => ChromeProfiles(),
        _ => null,
    };

    public static IReadOnlyList<CleanupFolder> Folders(IEnumerable<string> ids) => CleanupPaths.Resolve(ids, Folder);

    /// <summary>Оценка размера (байт) без изменений; null — заранее неизвестно.</summary>
    public long? Estimate(string id)
    {
        switch (id)
        {
            case CleanupCatalog.RecycleBin:
                var info = new ShQueryRbInfo { CbSize = Marshal.SizeOf<ShQueryRbInfo>() };
                return SHQueryRecycleBinW(null, ref info) == 0 ? info.Size : null;
            case CleanupCatalog.WindowsOld:
                return Directory.Exists(WindowsOld) ? FolderSize(WindowsOld) : 0;
            case CleanupCatalog.Hibernation:
                FileInfo? hiber = new DirectoryInfo(SystemDrive).EnumerateFiles("hiberfil.sys").FirstOrDefault();
                return hiber?.Length ?? 0;
            case CleanupCatalog.StoreCache or CleanupCatalog.ComponentStore or CleanupCatalog.ResetBase or CleanupCatalog.RestorePoints:
                return null;
            default:
                return Folders(new[] { id }).Sum(f => FolderSize(f.Path));
        }
    }

    public CleanupItemResult Run(string id, CancellationToken token)
    {
        CleanupItem item = CleanupCatalog.Get(id);
        long bytes = 0;
        int skipped = 0;
        string message = "Готово";
        bool ok = true;

        void Clear()
        {
            foreach (CleanupFolder folder in Folders(new[] { id }))
            {
                (long b, int s) = ClearContents(folder.Path, token);
                bytes += b;
                skipped += s;
            }
        }

        switch (id)
        {
            case CleanupCatalog.UpdateCache:
                if (services.Get("wuauserv") is { Running: true })
                {
                    services.Stop("wuauserv", TimeSpan.FromSeconds(60)); // обратно не запускается — Windows запустит сама
                }

                Clear();
                break;
            case CleanupCatalog.Caches:
                CloseSteam();
                Clear();
                break;
            case CleanupCatalog.RecycleBin:
                bytes = Estimate(id) ?? 0;
                int hr = SHEmptyRecycleBinW(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
                if (hr != 0 && hr != unchecked((int)0x8000FFFF))
                {
                    (ok, message) = (false, $"Корзину не удалось очистить (код 0x{hr:X8})");
                }

                break;
            case CleanupCatalog.StoreCache:
                (ok, message) = Command("wsreset.exe", string.Empty, 180);
                break;
            case CleanupCatalog.ComponentStore:
                (ok, message) = Command("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", 3600);
                break;
            case CleanupCatalog.ResetBase:
                (ok, message) = Command("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /ResetBase", 3600);
                break;
            case CleanupCatalog.WindowsOld:
                (bytes, skipped, ok, message) = DeleteWindowsOld(token);
                break;
            case CleanupCatalog.RestorePoints:
                (ok, message) = Command("vssadmin.exe", "delete shadows /all /quiet", 600);
                break;
            case CleanupCatalog.Hibernation:
                bytes = Estimate(id) ?? 0;
                (ok, message) = Command("powercfg.exe", "-h off", 120);
                break;
            default:
                Clear();
                break;
        }

        if (skipped > 0 && ok)
        {
            message = $"Готово. Пропущено занятых или недоступных файлов и папок: {skipped}";
        }

        return new CleanupItemResult(id, item.Title, bytes, skipped, message, ok);
    }

    /// <summary>Свободное место на всех локальных дисках (для подсчёта освобождённого).</summary>
    public static long FreeSpace() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Sum(d => d.AvailableFreeSpace);

    /// <summary>Удаляет содержимое папки, сама папка остаётся. Ссылки удаляются как ссылки, без захода внутрь.</summary>
    public static (long Bytes, int Skipped) ClearContents(string dir, CancellationToken token)
    {
        long bytes = 0;
        int skipped = 0;
        if (!Directory.Exists(dir))
        {
            return (0, 0);
        }
        if (!SafePath.IsSafeToClean(dir, out _) || !SafePath.IsDirectPath(dir))
        {
            return (0, 1);
        }

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, 1);
        }

        foreach (FileSystemInfo entry in entries)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    entry.Delete(); // удаляется только ссылка
                    continue;
                }

                if (entry is FileInfo file)
                {
                    long length = file.Length;
                    if (file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }

                    file.Delete();
                    bytes += length;
                }
                else if (entry is DirectoryInfo sub)
                {
                    (long b, int s) = ClearContents(sub.FullName, token);
                    bytes += b;
                    skipped += s;
                    if (s == 0)
                    {
                        sub.Delete(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        return (bytes, skipped);
    }

    public static long FolderSize(string dir)
    {
        if (!SafePath.IsSafeToClean(dir, out _) || !SafePath.IsDirectPath(dir))
        {
            return 0;
        }

        long total = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles("*", options))
            {
                total += f.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return total;
    }

    /// <summary>
    /// Windows.old: takeown с ответом на английском («/d y») и на русском («/d Д») языке Windows,
    /// права — по SID группы «Администраторы» (S-1-5-32-544), не по имени.
    /// </summary>
    private static (long, int, bool, string) DeleteWindowsOld(CancellationToken token)
    {
        string path = WindowsOld;
        if (!Directory.Exists(path))
        {
            return (0, 0, true, "Папки Windows.old нет");
        }

        token.ThrowIfCancellationRequested();
        if (!SafePath.CanChangeTreePermissions(path))
        {
            return (0, 1, false, "В Windows.old есть ссылки или недоступные папки. Изменение прав и удаление отменены.");
        }
        long size = FolderSize(path);
        (int code, _) = ProcessRunner.Run("takeown.exe", $"/f \"{path}\" /a /r /d y", 1800);
        if (code != 0)
        {
            ProcessRunner.Run("takeown.exe", $"/f \"{path}\" /a /r /d Д", 1800);
        }

        ProcessRunner.Run("icacls.exe", $"\"{path}\" /grant *S-1-5-32-544:F /t /c /q", 1800);
        (long bytes, int skipped) = ClearContents(path, token);
        try
        {
            Directory.Delete(path, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            skipped++;
        }

        return (Math.Max(bytes, skipped == 0 ? size : bytes), skipped, skipped == 0, skipped == 0 ? "Windows.old удалена" : "Часть файлов Windows.old удалить не удалось");
    }

    private static (bool Ok, string Message) Command(string file, string args, int timeoutSeconds)
    {
        (int code, string output) = ProcessRunner.Run(file, args, timeoutSeconds);
        string last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? string.Empty;
        return code == 0 ? (true, last.Length > 0 ? last : "Готово") : (false, $"{file}: {last} (код {code})");
    }

    /// <summary>Steam закрывается штатно (steam.exe -shutdown), оставшиеся процессы — принудительно.</summary>
    private static void CloseSteam()
    {
        Process[] running = Process.GetProcessesByName("steam");
        if (running.Length == 0)
        {
            return;
        }

        string? exe = SteamPath() is { } dir ? Path.Combine(dir, "steam.exe") : null;
        if (exe != null && File.Exists(exe))
        {
            Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })?.Dispose();
            foreach (Process p in running)
            {
                p.WaitForExit(15000);
            }
        }

        foreach (string name in new[] { "steam", "steamwebhelper" })
        {
            foreach (Process p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try
                    {
                        p.Kill(true);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
        }
    }

    private static string? SteamPath()
    {
        using RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return (key?.GetValue("SteamPath") as string)?.Replace('/', '\\');
    }

    private static string? ChromeProfiles()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data");
        if (!Directory.Exists(root))
        {
            return null;
        }

        var profiles = Directory.GetDirectories(root)
            .Where(d => Path.GetFileName(d) is "Default" || Path.GetFileName(d).StartsWith("Profile ", StringComparison.Ordinal));
        return string.Join('|', profiles);
    }

    private static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) != 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(path);
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    /// <summary>SHQUERYRBINFO: в 64-битной Windows выравнивание 8 байт (pshpack8), размер 24.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public int CbSize;
        public long Size;
        public long NumItems;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string? rootPath, ref ShQueryRbInfo info);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBinW(IntPtr hwnd, string? rootPath, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
