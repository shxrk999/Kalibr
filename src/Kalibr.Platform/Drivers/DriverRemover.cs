using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Safety;
using Kalibr.Platform.Cleanup;
using Kalibr.Platform.SystemImpl;
using Microsoft.Win32;

namespace Kalibr.Platform.Drivers;

/// <summary>Сбор плана удаления драйвера видеокарты. Только чтение.</summary>
public static partial class DriverRemovalScanner
{
    private static readonly Guid FolderLocalAppDataLow = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

    public static RemovalPlan Scan(GpuVendor vendor)
    {
        GpuVendorProfile profile = GpuVendorProfile.For(vendor);
        var items = new List<RemovalItem>();
        var warnings = new List<string>();

        // Пакеты драйверов в хранилище
        IReadOnlyList<DriverPackage> packages = Array.Empty<DriverPackage>();
        try
        {
            (int code, string xml) = ProcessRunner.Run("pnputil.exe", "/enum-drivers /format xml", 120);
            int start = xml.IndexOf('<');
            packages = code == 0 && start >= 0 ? DriverRemovalRules.ParsePnputilXml(xml[start..]).Where(profile.IsPackage).ToArray() : Array.Empty<DriverPackage>();
            if (code != 0 || start < 0)
            {
                warnings.Add("Список пакетов драйверов недоступен (pnputil): " + xml.Trim());
            }
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException or System.TimeoutException)
        {
            warnings.Add("Список пакетов драйверов недоступен: " + ex.Message);
        }

        // Службы — до пакетов в списке: их останавливают первыми
        foreach (ServiceImage s in Services().Where(s => profile.IsService(s, packages)))
        {
            items.Add(new RemovalItem(RemovalKind.Service, s.Name, s.Name));
        }

        foreach (PnpDevice d in Devices().Where(profile.IsDevice))
        {
            items.Add(new RemovalItem(RemovalKind.Device, d.InstanceId, d.Name));
        }

        foreach (DriverPackage p in packages)
        {
            items.Add(new RemovalItem(RemovalKind.DriverPackage, p.PublishedName, $"{p.OriginalName} ({p.PublishedName}, {p.ClassName}, {p.Version})"));
        }

        foreach (SystemFileInfo f in SystemFiles(profile))
        {
            items.Add(new RemovalItem(RemovalKind.SystemFile, f.Path, f.Path));
        }

        foreach (string pattern in profile.Folders)
        {
            if (DriverRemovalRules.ResolveFolder(pattern, Folder) is { } dir && Directory.Exists(dir))
            {
                items.Add(new RemovalItem(RemovalKind.Folder, dir, dir));
            }
        }

        foreach (string key in profile.RegistryKeys.Where(KeyExists))
        {
            items.Add(new RemovalItem(RemovalKind.RegistryKey, key, key));
        }

        foreach ((string key, string name) in UninstallEntries(profile))
        {
            items.Add(new RemovalItem(RemovalKind.RegistryKey, key, $"«{name}» в «Программах и компонентах»"));
        }

        foreach (string pattern in profile.ShaderCaches)
        {
            if (DriverRemovalRules.ResolveFolder(pattern, Folder) is { } dir && Directory.Exists(dir) &&
                !items.Any(i => i.Kind == RemovalKind.ShaderCache && i.Target.Equals(dir, StringComparison.OrdinalIgnoreCase)))
            {
                items.Add(new RemovalItem(RemovalKind.ShaderCache, dir, dir));
            }
        }

        return new RemovalPlan(vendor, items, warnings);
    }

    public static string? Folder(string name) => name switch
    {
        "PF" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "PF86" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        "PD" => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "LAD" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AD" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LALOW" => KnownFolder(FolderLocalAppDataLow),
        _ => null,
    };

    private static IEnumerable<PnpDevice> Devices()
    {
        using var searcher = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, Manufacturer, ClassGuid, Service FROM Win32_PnPEntity");
        foreach (ManagementBaseObject d in searcher.Get())
        {
            yield return new PnpDevice(d["DeviceID"]?.ToString() ?? string.Empty, d["Name"]?.ToString() ?? string.Empty,
                d["PNPClass"]?.ToString() ?? string.Empty, d["Manufacturer"]?.ToString() ?? string.Empty,
                d["ClassGuid"]?.ToString(), d["Service"]?.ToString());
        }
    }

    private static IEnumerable<ServiceImage> Services()
    {
        using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? root = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (root == null)
        {
            yield break;
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string name in root.GetSubKeyNames())
        {
            using RegistryKey? key = root.OpenSubKey(name);
            if (key?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
            {
                continue;
            }

            string path = Environment.ExpandEnvironmentVariables(raw);
            if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            {
                path = Path.Combine(windows, path[12..]);
            }
            else if (path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase))
            {
                path = Path.Combine(windows, path);
            }
            else if (path.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                path = path[4..];
            }

            string? exe = Core.Autoruns.AutorunRules.ExecutableOf(path);
            string company = string.Empty;
            if (exe != null && File.Exists(exe))
            {
                company = FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? string.Empty;
            }

            yield return new ServiceImage(name, path, company);
        }
    }

    private static IEnumerable<SystemFileInfo> SystemFiles(GpuVendorProfile profile)
    {
        foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86 })
        {
            string dir = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(dir))
            {
                // Быстрый отбор по имени, затем — компания и защита ресурсов Windows.
                var probe = new SystemFileInfo(file, profile.Company, false);
                if (!profile.IsSystemFile(probe))
                {
                    continue;
                }

                string company;
                try
                {
                    company = FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim() ?? string.Empty;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }

                var info = new SystemFileInfo(file, company, SfcIsFileProtected(IntPtr.Zero, file));
                if (profile.IsSystemFile(info))
                {
                    yield return info;
                }
            }
        }
    }

    private static IEnumerable<(string Key, string Name)> UninstallEntries(GpuVendorProfile profile)
    {
        foreach (string root in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = hklm.OpenSubKey(root);
            if (key == null)
            {
                continue;
            }

            foreach (string sub in key.GetSubKeyNames())
            {
                using RegistryKey? entry = key.OpenSubKey(sub);
                string publisher = entry?.GetValue("Publisher") as string ?? string.Empty;
                string name = entry?.GetValue("DisplayName") as string ?? string.Empty;
                if (name.Length > 0 && profile.IsUninstallEntry(publisher, name))
                {
                    yield return ($@"HKLM\{root}\{sub}", name);
                }
            }
        }
    }

    private static bool KeyExists(string path)
    {
        (string hive, string sub) = RegPath.Split(path);
        using RegistryKey root = RegistryKey.OpenBaseKey(hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = root.OpenSubKey(sub);
        return key != null;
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

    /// <summary>Файл под защитой ресурсов Windows (sfc.dll).</summary>
    [LibraryImport("sfc.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SfcIsFileProtected(IntPtr rpcHandle, string fileName);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>
/// Удаление драйвера по плану: службы, устройства, пакеты (pnputil /delete-driver /uninstall /force), файлы с компанией
/// производителя, папки, реестр (с копией .reg), кэш шейдеров. Файлы под защитой Windows не трогаются; занятые
/// удаляются при перезагрузке (MoveFileEx DELAY_UNTIL_REBOOT); права — по SID «Администраторы».
/// </summary>
public sealed partial class DriverRemover
{
    private const uint MoveFileDelayUntilReboot = 0x4;

    private readonly Core.Logging.IActionLog log;
    private readonly string backupRoot;

    public DriverRemover(RollbackJournal journal, RollbackService rollback, Core.Logging.IActionLog log, IRegistry registry, string backupRoot)
    {
        InstallationPolicy = new DriverInstallationPolicy(journal, rollback, log, registry);
        this.log = log;
        this.backupRoot = backupRoot;
    }

    public DriverInstallationPolicy InstallationPolicy { get; }

    /// <summary>Выполняет план. progress получает строки для окна журнала операции.</summary>
    public (int Done, int Failed, int OnReboot) Execute(RemovalPlan plan, Action<string> progress, CancellationToken token)
    {
        if (!plan.CanExecuteFor(plan.Vendor))
        {
            throw new InvalidOperationException("Список удаления пуст или неполон. Проверьте журнал.");
        }
        int done = 0, failed = 0, onReboot = 0;
        string backup = Path.Combine(backupRoot, $"driver-{plan.Vendor.ToString().ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(backup);

        void Report(RemovalItem item, bool ok, string message)
        {
            if (ok)
            {
                done++;
            }
            else
            {
                failed++;
            }

            progress($"{(ok ? "✓" : "✗")} {item.Title}{(message.Length > 0 ? " — " + message : string.Empty)}");
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.Service))
        {
            token.ThrowIfCancellationRequested();
            StopService(item.Target);
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.Device))
        {
            token.ThrowIfCancellationRequested();
            (int code, string output) = ProcessRunner.Run("pnputil.exe", $"/remove-device \"{item.Target}\"", 120);
            Report(item, code is 0 or 3010, code is 0 or 3010 ? string.Empty : LastLine(output));
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.DriverPackage))
        {
            token.ThrowIfCancellationRequested();
            (int code, string output) = ProcessRunner.Run("pnputil.exe", $"/delete-driver {item.Target} /uninstall /force", 300);
            Report(item, code is 0 or 3010, code is 0 or 3010 ? string.Empty : LastLine(output));
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.Service))
        {
            token.ThrowIfCancellationRequested();
            if (!ServiceExists(item.Target))
            {
                Report(item, true, "удалена вместе с драйвером");
                continue;
            }

            (int code, string output) = ProcessRunner.Run("sc.exe", $"delete \"{item.Target}\"", 60);
            Report(item, code == 0, code == 0 ? string.Empty : LastLine(output));
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.SystemFile))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(item.Target))
            {
                Report(item, true, "файл уже отсутствует");
                continue;
            }
            if (!SafePath.IsDirectPath(item.Target))
            {
                Report(item, false, "ссылка или недоступный путь");
                continue;
            }
            if (DriverRemovalScanner.SfcIsFileProtected(IntPtr.Zero, item.Target))
            {
                Report(item, true, "под защитой Windows — пропущен");
                continue;
            }
            string company = FileVersionInfo.GetVersionInfo(item.Target).CompanyName?.Trim() ?? string.Empty;
            if (!GpuVendorProfile.For(plan.Vendor).IsSystemFile(new SystemFileInfo(item.Target, company, false)))
            {
                Report(item, false, "принадлежность файла драйверу не подтверждена");
                continue;
            }

            (bool ok, bool later) = DeleteFile(item.Target);
            onReboot += later ? 1 : 0;
            Report(item, ok, later ? "будет удалён при перезагрузке" : string.Empty);
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.Folder).Concat(plan.Of(RemovalKind.ShaderCache)))
        {
            token.ThrowIfCancellationRequested();
            if (!SafePath.IsSafeToClean(item.Target, out string reason))
            {
                Report(item, false, reason);
                continue;
            }

            (bool ok, int later) = DeleteFolder(item.Target, item.Kind == RemovalKind.ShaderCache, token);
            onReboot += later;
            Report(item, ok, (ok ? "" : "не всё удалось удалить. ") + (later > 0 ? $"При перезагрузке удалится объектов: {later}" : string.Empty));
        }

        foreach (RemovalItem item in plan.Of(RemovalKind.RegistryKey))
        {
            token.ThrowIfCancellationRequested();
            string file = Path.Combine(backup, Guid.NewGuid().ToString("N") + ".reg");
            (int code, string output) = ProcessRunner.Run("reg.exe", $"export \"{item.Target}\" \"{file}\" /y", 60);
            if (!HasRegistryBackup(code, file))
            {
                Report(item, false, "резервная копия не создана, раздел сохранён. " + LastLine(output));
                continue;
            }
            token.ThrowIfCancellationRequested();
            Report(item, DeleteKey(item.Target), string.Empty);
        }

        log.Action($"Удаление драйвера {GpuVendorProfile.For(plan.Vendor).Title}: выполнено {done}, ошибок {failed}, при перезагрузке {onReboot}. Копия реестра: {backup}");
        return (done, failed, onReboot);
    }

    internal static bool HasRegistryBackup(int exitCode, string file) =>
        exitCode == 0 && SafePath.IsDirectPath(file) && new FileInfo(file) is { Exists: true, Length: > 0 };

    private static void StopService(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status != ServiceControllerStatus.Stopped && sc.CanStop)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            // Нет службы или не остановилась — удаление пакета и перезагрузка доделают остальное.
        }
    }

    private static bool ServiceExists(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            _ = sc.Status;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Удалить файл; нет прав — забрать по SID «Администраторы»; занят — удалить при перезагрузке.</summary>
    private static (bool Ok, bool Later) DeleteFile(string file)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                return (true, false);
            }
            catch (UnauthorizedAccessException) when (attempt == 0)
            {
                TakeOwnership(file, recursive: false);
            }
            catch (IOException)
            {
                break;
            }
            catch (UnauthorizedAccessException)
            {
                break;
            }
        }

        bool scheduled = MoveFileEx(file, null, MoveFileDelayUntilReboot);
        return (scheduled, scheduled);
    }

    private static (bool Ok, int Later) DeleteFolder(string dir, bool contentsOnly, CancellationToken token)
    {
        if (!Directory.Exists(dir))
        {
            return (true, 0);
        }

        if (!SafePath.IsDirectPath(dir))
        {
            return (false, 0);
        }
        (long _, int skipped) = SystemCleaner.ClearContents(dir, token);
        if (skipped > 0 && SafePath.CanChangeTreePermissions(dir))
        {
            TakeOwnership(dir, recursive: true);
            (_, skipped) = SystemCleaner.ClearContents(dir, token);
        }

        if (skipped > 0)
        {
            return ScheduleRemaining(dir, contentsOnly, p => MoveFileEx(p, null, MoveFileDelayUntilReboot), token);
        }

        if (contentsOnly)
        {
            return (true, 0);
        }
        try
        {
            Directory.Delete(dir, false);
            return (true, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ScheduleRemaining(dir, false, p => MoveFileEx(p, null, MoveFileDelayUntilReboot), token);
        }
    }

    // При перезагрузке Windows удаляет только пустые папки. Сначала планируем содержимое, затем каталоги.
    internal static (bool Ok, int Later) ScheduleRemaining(string dir, bool contentsOnly, Func<string, bool> schedule, CancellationToken token)
    {
        if (!SafePath.IsSafeToClean(dir, out _) || !SafePath.IsDirectPath(dir))
        {
            return (false, 0);
        }
        int later = 0;
        bool ok = true;
        try
        {
            foreach (FileSystemInfo item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    ok = false;
                }
                else if (item is DirectoryInfo sub)
                {
                    var nested = ScheduleRemaining(sub.FullName, false, schedule, token);
                    ok &= nested.Ok;
                    later += nested.Later;
                }
                else if (schedule(item.FullName))
                {
                    later++;
                }
                else
                {
                    ok = false;
                }
            }
            if (ok && !contentsOnly)
            {
                token.ThrowIfCancellationRequested();
                ok = schedule(dir);
                later += ok ? 1 : 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ok = false;
        }
        return (ok, later);
    }

    /// <summary>takeown (ответ «y» или «Д» для русской Windows) и icacls по SID группы «Администраторы».</summary>
    private static void TakeOwnership(string path, bool recursive)
    {
        string r = recursive ? " /r" : string.Empty;
        (int code, _) = ProcessRunner.Run("takeown.exe", $"/f \"{path}\" /a{r} /d y", 600);
        if (code != 0 && recursive)
        {
            ProcessRunner.Run("takeown.exe", $"/f \"{path}\" /a{r} /d Д", 600);
        }

        ProcessRunner.Run("icacls.exe", $"\"{path}\" /grant *S-1-5-32-544:F{(recursive ? " /t" : string.Empty)} /c /q", 600);
    }

    private static bool DeleteKey(string path)
    {
        (string hive, string sub) = RegPath.Split(path);
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
            root.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static string LastLine(string text) => text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? string.Empty;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string? newName, uint flags);
}
