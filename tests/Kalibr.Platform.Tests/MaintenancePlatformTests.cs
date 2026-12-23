using System.Diagnostics;
using Kalibr.Core.Cleanup;
using Kalibr.Core.Security;
using Kalibr.Core.Safety;
using Kalibr.Platform.Apps;
using Kalibr.Platform.Cleanup;
using Kalibr.Platform.Security;
using Kalibr.Platform.SystemImpl;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

public sealed class MaintenancePlatformTests : IDisposable
{
    private readonly ITestOutputHelper output;
    private readonly string root = Path.Combine(Path.GetTempPath(), "kalibr-clean-" + Guid.NewGuid().ToString("N"));

    public MaintenancePlatformTests(ITestOutputHelper output)
    {
        this.output = output;
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void ClearContents_DeletesFilesKeepsFolder_AndDoesNotFollowJunctions()
    {
        string target = Path.Combine(root, "outside");
        string keep = Path.Combine(target, "important.txt");
        Directory.CreateDirectory(target);
        File.WriteAllText(keep, "не удалять");

        string cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(Path.Combine(cache, "sub", "deep"));
        File.WriteAllText(Path.Combine(cache, "a.bin"), new string('x', 1000));
        File.WriteAllText(Path.Combine(cache, "sub", "deep", "b.bin"), new string('y', 500));
        File.SetAttributes(Path.Combine(cache, "a.bin"), FileAttributes.ReadOnly);

        // Junction внутри очищаемой папки указывает наружу.
        string link = Path.Combine(cache, "link");
        using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            p.WaitForExit();
        }

        Assert.True(Directory.Exists(link));
        Assert.False(SafePath.CanChangeTreePermissions(cache));
        Assert.Equal((0L, 1), SystemCleaner.ClearContents(link, CancellationToken.None));
        Assert.Equal(0, SystemCleaner.FolderSize(link));
        string sub = Directory.CreateDirectory(Path.Combine(target, "inside")).FullName;
        File.WriteAllText(Path.Combine(sub, "keep.txt"), "важно");
        string redirected = Path.Combine(link, "inside");
        Assert.Equal((0L, 1), SystemCleaner.ClearContents(redirected, CancellationToken.None));
        Assert.Equal(0, SystemCleaner.FolderSize(redirected));
        Assert.False(SafePath.CanChangeTreePermissions(redirected));
        Assert.True(File.Exists(Path.Combine(sub, "keep.txt")));
        (long bytes, int skipped) = SystemCleaner.ClearContents(cache, CancellationToken.None);

        Assert.Equal(1500, bytes);
        Assert.Equal(0, skipped);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.GetFileSystemEntries(cache));
        Assert.True(File.Exists(keep), "Файл за junction не должен удаляться");
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void ClearContents_LockedFile_IsSkipped()
    {
        string file = Path.Combine(root, "locked.txt");
        File.WriteAllText(file, "занят");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            (long _, int skipped) = SystemCleaner.ClearContents(root, CancellationToken.None);
            Assert.Equal(1, skipped);
        }

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void RealFolders_AreSafe_AndEstimated()
    {
        foreach (CleanupFolder f in SystemCleaner.Folders(CleanupCatalog.All.Select(i => i.Id)))
        {
            Assert.True(Kalibr.Core.Safety.SafePath.IsSafeToClean(f.Path, out string reason), f.Path + " " + reason);
            output.WriteLine($"{f.ItemId,-14} {f.Path}");
        }

        var cleaner = new SystemCleaner(new Services.WindowsServiceManager());
        foreach (CleanupItem item in CleanupCatalog.All)
        {
            output.WriteLine($"{item.Title}: {cleaner.Estimate(item.Id)?.ToString() ?? "—"}");
        }

        Assert.NotNull(cleaner.Estimate(CleanupCatalog.RecycleBin));
    }

    [Fact]
    public void Authenticode_SignedAndTampered()
    {
        string dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        SignatureInfo ms = Authenticode.Verify(dotnet);
        output.WriteLine($"dotnet.exe: {ms.Valid} {ms.Subject}");
        Assert.True(Publisher.IsTrusted(ms, Publisher.Microsoft));
        Assert.False(Publisher.IsTrusted(ms, Publisher.Google));

        if (ChromeInstaller.ExePath() is { } chrome)
        {
            SignatureInfo g = Authenticode.Verify(chrome);
            output.WriteLine($"chrome.exe {ChromeInstaller.InstalledVersion()}: {g.Valid} {g.Subject}");
            Assert.True(Publisher.IsTrusted(g, Publisher.Google));
        }

        // Подписанный файл с изменённым байтом — подпись недействительна.
        string copy = Path.Combine(root, "tampered.exe");
        File.Copy(dotnet, copy);
        byte[] bytes = File.ReadAllBytes(copy);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);
        SignatureInfo tampered = Authenticode.Verify(copy);
        Assert.False(tampered.Valid);
        Assert.Null(tampered.Subject);
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void Authenticode_UnsignedOrMissing_HasNoPublisher()
    {
        string plain = Path.Combine(root, "plain.exe");
        Assert.False(Authenticode.Verify(plain).Valid);
        File.WriteAllText(plain, "не подписан");
        SignatureInfo unsigned = Authenticode.Verify(plain);
        Assert.False(unsigned.Valid);
        Assert.Null(unsigned.Subject);
    }

    [Fact]
    public void Appx_Present_ReadsInstalledPackages()
    {
        (int exitCode, string outputText) = ProcessRunner.Run("powershell.exe",
            "-NoProfile -NonInteractive -Command \"Get-AppxPackage -ErrorAction Stop | Select-Object -ExpandProperty Name -Unique\"", 120);
        Assert.Equal(0, exitCode);
        string[] installed = outputText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(installed);

        IReadOnlySet<string> present = new AppxManager().Present();
        output.WriteLine($"Пакетов: {present.Count}");
        Assert.All(installed, package => Assert.Contains(package, present));
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void Appx_RefusesProtectedAndUnknown()
    {
        var appx = new AppxManager();
        Assert.Throws<Kalibr.Core.Changes.SafetyViolationException>(() => appx.Remove("Microsoft.WindowsStore"));
        Assert.Throws<Kalibr.Core.Changes.SafetyViolationException>(() => appx.Remove("Microsoft.WindowsTerminal"));
    }
}
