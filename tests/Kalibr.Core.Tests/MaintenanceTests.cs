using Kalibr.Core.Apps;
using Kalibr.Core.Cleanup;
using Kalibr.Core.Hardware;
using Kalibr.Core.Safety;
using Kalibr.Core.Security;

namespace Kalibr.Core.Tests;

public class MaintenanceTests
{
    [Fact]
    public void AppCatalog_NeverContainsProtectedApps_AndNamesAreSafe()
    {
        Assert.All(AppCatalog.All, a =>
        {
            Assert.False(ProtectedItems.IsNeverRemoveApp(a.Package), a.Package);
            Assert.True(AppCatalog.IsSafePackageName(a.Package), a.Package);
        });
        Assert.Equal(AppCatalog.All.Count, AppCatalog.All.Select(a => a.Package.ToLowerInvariant()).Distinct().Count());
    }

    [Theory]
    [InlineData("Clipchamp.Clipchamp", true)]
    [InlineData("Microsoft.Copilot", true)]
    [InlineData("Microsoft.MSPaint", true)]
    [InlineData("Microsoft.XboxApp", true)]
    [InlineData("SpotifyAB.SpotifyMusic", false)]
    [InlineData("Microsoft.WindowsCamera", false)]
    [InlineData("Microsoft.WindowsSoundRecorder", false)]
    public void AppCatalog_DefaultChecks(string package, bool expected)
    {
        Assert.Equal(expected, AppCatalog.All.Single(a => a.Package == package).DefaultChecked);
    }

    [Fact]
    public void AppCatalog_Present_IgnoresProtectedAndUnknown()
    {
        var present = AppCatalog.Present(new[] { "Microsoft.WindowsStore", "Microsoft.WindowsAlarms", "Some.Other", "microsoft.bingnews" });
        Assert.Equal(new[] { "Microsoft.BingNews", "Microsoft.WindowsAlarms" }, present.Select(a => a.Package).OrderBy(p => p));
    }

    [Theory]
    [InlineData("Microsoft.Copilot'; Remove-Item C:\\ -Recurse; '")]
    [InlineData("a b")]
    [InlineData("")]
    public void AppCatalog_UnsafeNames(string name)
    {
        Assert.False(AppCatalog.IsSafePackageName(name));
    }

    [Fact]
    public void Cleanup_DangerousItemsAreNotPreChecked()
    {
        Assert.All(CleanupCatalog.All.Where(i => i.Dangerous), i => Assert.False(i.DefaultChecked, i.Id));
        foreach (string id in new[] { CleanupCatalog.ResetBase, CleanupCatalog.Prefetch, CleanupCatalog.WindowsOld, CleanupCatalog.RestorePoints, CleanupCatalog.Hibernation, CleanupCatalog.Downloads })
        {
            Assert.True(CleanupCatalog.Get(id).Dangerous, id);
        }

        Assert.NotNull(CleanupCatalog.Get(CleanupCatalog.Downloads).Warning);
    }

    private static string? Env(string name) => name switch
    {
        "TEMP" => @"C:\Users\u\AppData\Local\Temp",
        "LOCALAPPDATA" => @"C:\Users\u\AppData\Local",
        "PROGRAMDATA" => @"C:\ProgramData",
        "WINDIR" => @"C:\Windows",
        "DOWNLOADS" => @"C:\Users\u\Downloads",
        "STEAM" => @"C:\Program Files (x86)\Steam",
        "CHROME_PROFILES" => @"C:\Users\u\AppData\Local\Google\Chrome\User Data\Default|C:\Users\u\AppData\Local\Google\Chrome\User Data\Profile 1",
        _ => null,
    };

    private static readonly string[] Forbidden = { @"C:\Windows", @"C:\Users", @"C:\Users\u", @"C:\ProgramData", @"C:\Users\u\AppData\Local" };

    [Fact]
    public void CleanupPaths_ResolvesExpectedFolders()
    {
        var paths = CleanupPaths.Resolve(CleanupCatalog.All.Select(i => i.Id), Env, Forbidden).Select(f => f.Path).ToList();
        Assert.Contains(@"C:\Windows\Temp", paths);
        Assert.Contains(@"C:\Windows\SoftwareDistribution\Download", paths);
        Assert.Contains(@"C:\Windows\Prefetch", paths);
        Assert.Contains(@"C:\Users\u\AppData\Local\NVIDIA\DXCache", paths);
        Assert.Contains(@"C:\Program Files (x86)\Steam\steamapps\shadercache", paths);
        Assert.Contains(@"C:\Users\u\AppData\Local\Google\Chrome\User Data\Profile 1\GPUCache", paths);
        Assert.Contains(@"C:\Users\u\Downloads", paths);
        Assert.DoesNotContain(paths, p => Forbidden.Contains(p, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void CleanupPaths_EmptyVariables_NeverBecomeDriveRoot()
    {
        var paths = CleanupPaths.Resolve(CleanupCatalog.All.Select(i => i.Id), _ => string.Empty, Forbidden);
        Assert.Empty(paths);

        var relative = CleanupPaths.Resolve(new[] { CleanupCatalog.Temp, CleanupCatalog.Downloads }, n => n == "WINDIR" ? @"C:\Windows" : "Temp", Forbidden);
        Assert.Equal(new[] { @"C:\Windows\Temp" }, relative.Select(r => r.Path));
    }

    [Fact]
    public void CleanupPaths_DownloadsAsDriveRoot_IsRefused()
    {
        Assert.Empty(CleanupPaths.Resolve(new[] { CleanupCatalog.Downloads }, n => n == "DOWNLOADS" ? @"D:\" : null, Forbidden));
    }

    [Theory]
    [InlineData("CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US", "Google LLC")]
    [InlineData("CN=NVIDIA Corporation, OU=2-J, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US", "NVIDIA Corporation")]
    [InlineData("CN=\"Evil, Inc\", O=\"Google LLC, Fake\"", "Google LLC, Fake")]
    [InlineData("CN=Someone", null)]
    [InlineData(null, null)]
    public void Publisher_Organization(string? subject, string? expected)
    {
        Assert.Equal(expected, Publisher.Organization(subject));
    }

    [Fact]
    public void Publisher_IsTrusted_RequiresValidSignatureAndExactOrganization()
    {
        const string google = "CN=Google LLC, O=Google LLC, C=US";
        Assert.True(Publisher.IsTrusted(new SignatureInfo(true, google, string.Empty), Publisher.Google));
        Assert.False(Publisher.IsTrusted(new SignatureInfo(false, google, string.Empty), Publisher.Google));
        Assert.False(Publisher.IsTrusted(new SignatureInfo(true, "CN=x, O=Google LLC Fake", string.Empty), Publisher.Google));
    }

    [Theory]
    [InlineData(0, "0 МБ")]
    [InlineData(1000, "< 1 МБ")]
    [InlineData(350L * 1024 * 1024, "350 МБ")]
    [InlineData(2_576_980_378L, "2,4 ГБ")]
    public void FileSizes(long bytes, string expected)
    {
        Assert.Equal(expected, HardwareText.FileSize(bytes));
    }
}
