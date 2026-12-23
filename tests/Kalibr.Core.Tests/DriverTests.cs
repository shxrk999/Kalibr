using Kalibr.Core.Drivers;

namespace Kalibr.Core.Tests;

public class DriverTests
{
    private static NvRelease Release(string v, params string[] products) => new(v, "GeForce Driver", $"https://us.download.nvidia.com/Windows/{v}/x.exe", "2026", products);

    [Fact]
    public void CuratedDrivers_FilterModelsAndDistinguishDowngrades()
    {
        NvRelease legacy = Assert.Single(NvidiaDriverCatalog.Candidates("NVIDIA GeForce GTX 1050 Ti", laptop: false));
        Assert.Equal("581.80", legacy.Version);
        Assert.Equal(DriverCheckOutcome.DowngradeAvailable, NvidiaDriverCatalog.Compare(legacy, "582.78").Outcome);
        Assert.Equal(DriverCheckOutcome.UpToDate, NvidiaDriverCatalog.Compare(legacy, "581.80").Outcome);

        NvRelease[] notebook = NvidiaDriverCatalog.Candidates("NVIDIA GeForce RTX 4060 Laptop GPU", laptop: true).ToArray();
        Assert.Equal(new[] { "617.42", "596.36", "581.80" }, notebook.Select(release => release.Version));
        Assert.All(notebook, release => Assert.Contains("-notebook-", release.Url));
        Assert.Empty(NvidiaDriverCatalog.Candidates("NVIDIA GeForce RTX 4060 Laptop GPU", laptop: false));
        Assert.Empty(NvidiaDriverCatalog.Candidates("NVIDIA GeForce RTX 9999", laptop: false));
    }

    [Fact]
    public void Normalize_IgnoresNvidiaPrefixAndCase()
    {
        Assert.Equal(NvidiaLookup.Normalize("NVIDIA GeForce GTX 1050 Ti"), NvidiaLookup.Normalize("GeForce  GTX 1050 Ti"));
        Assert.Equal(NvidiaLookup.Normalize("NVIDIA GeForce RTX 4070"), NvidiaLookup.Normalize("nvidia geforce rtx 4070"));
    }

    [Fact]
    public void FindProduct_DesktopOrNotebookSeries()
    {
        var products = new[]
        {
            new NvProduct("GeForce GTX 1050 Ti", 101, 825, "GeForce 10 Series"),
            new NvProduct("GeForce GTX 1050 Ti", 102, 836, "GeForce 10 Series (Notebooks)"),
        };
        Assert.Equal(825, NvidiaLookup.FindProduct("NVIDIA GeForce GTX 1050 Ti", products, laptop: false)?.Pfid);
        Assert.Equal(836, NvidiaLookup.FindProduct("NVIDIA GeForce GTX 1050 Ti", products, laptop: true)?.Pfid);
        Assert.Null(NvidiaLookup.FindProduct("NVIDIA GeForce RTX 9999", products, false));
    }

    [Fact]
    public void LookupUrls_LegacyQueriesAllVariants()
    {
        var p = new NvProduct("GeForce GTX 1050 Ti", 101, 825, "GeForce 10 Series");
        IReadOnlyList<string> legacy = NvidiaLookup.LookupUrls(p, legacy: true);
        Assert.Equal(4, legacy.Count);
        Assert.Contains(legacy, u => u.Contains("isWHQL=0&upCRD=1", StringComparison.Ordinal));
        Assert.All(legacy, u => Assert.Contains("psid=101&pfid=825", u, StringComparison.Ordinal));
        Assert.Single(NvidiaLookup.LookupUrls(p, legacy: false));
    }

    [Fact]
    public void ParseRelease_DecodesFields()
    {
        const string json = """
        {"Success":"1","IDS":[{"downloadInfo":{"Version":"582.78","Name":"GeForce%20Security%20Update%20Driver","ReleaseDateTime":"Wed%20Sep%2030%2C%202026",
        "DownloadURL":"https%3A%2F%2Fus.download.nvidia.com%2FWindows%2F582.78%2F582.78-desktop.exe",
        "series":[{"seriesname":"GeForce%2010%20Series","products":[{"productName":"GeForce%20GTX%201050%20Ti"},{"productName":"GeForce%20GTX%201060"}]}]}}]}
        """;
        NvRelease? r = NvidiaLookup.ParseRelease(json);
        Assert.NotNull(r);
        Assert.Equal("582.78", r.Version);
        Assert.Equal("GeForce Security Update Driver", r.Name);
        Assert.Equal("https://us.download.nvidia.com/Windows/582.78/582.78-desktop.exe", r.Url);
        Assert.Contains("GeForce GTX 1050 Ti", r.Products);
        Assert.Null(NvidiaLookup.ParseRelease("{\"Success\":\"0\",\"IDS\":[]}"));
        Assert.Null(NvidiaLookup.ParseRelease("не json"));
    }

    [Fact]
    public void Choose_OnlyDriversThatSupportTheCard()
    {
        NvRelease newestWithoutCard = Release("590.10", "GeForce RTX 4070");
        NvRelease withCard = Release("582.78", "GeForce GTX 1050 Ti");
        NvRelease olderStudio = Release("581.57", "GeForce GTX 1050 Ti");

        DriverCheck check = NvidiaLookup.Choose(new[] { newestWithoutCard, withCard, olderStudio }, "NVIDIA GeForce GTX 1050 Ti", "581.57", legacy: true, Array.Empty<string>());
        Assert.Equal(DriverCheckOutcome.UpdateAvailable, check.Outcome);
        Assert.Equal("582.78", check.Release?.Version);

        Assert.Equal(DriverCheckOutcome.UpToDate, NvidiaLookup.Choose(new[] { withCard }, "NVIDIA GeForce GTX 1050 Ti", "582.78", true, Array.Empty<string>()).Outcome);
        Assert.Equal(DriverCheckOutcome.NotFound, NvidiaLookup.Choose(new[] { newestWithoutCard }, "NVIDIA GeForce GTX 1050 Ti", "582.78", false, Array.Empty<string>()).Outcome);
    }

    [Fact]
    public void Choose_KnownSecurityUpdate_WhenNewerThanService()
    {
        // Сервис отдал 581.57, но на сервере NVIDIA есть Security Update 582.28 — 581.57 не последний.
        DriverCheck check = NvidiaLookup.Choose(new[] { Release("581.57", "GeForce GTX 1050 Ti") }, "NVIDIA GeForce GTX 1050 Ti", "581.57", legacy: true, new[] { "582.28" });
        Assert.Equal(DriverCheckOutcome.UpdateAvailable, check.Outcome);
        Assert.Equal("582.28", check.Release?.Version);
        Assert.Equal(NvidiaLookup.SecurityReleaseUrl("582.28"), check.Release?.Url);

        // Для новых карт известные выпуски Security Update не используются.
        Assert.Equal(DriverCheckOutcome.UpToDate, NvidiaLookup.Choose(new[] { Release("581.57", "GeForce RTX 4070") }, "NVIDIA GeForce RTX 4070", "581.57", false, new[] { "582.28" }).Outcome);
    }

    [Theory]
    [InlineData(true, true, "-s -noreboot -clean")]
    [InlineData(false, true, "-s -noreboot")]
    [InlineData(true, false, "-clean")]
    [InlineData(false, false, "")]
    public void InstallerArguments(bool clean, bool silent, string expected)
    {
        Assert.Equal(expected, NvidiaLookup.InstallerArguments(clean, silent));
    }

    private static (string, string) Inf(string path, string text) => (path, text);

    [Fact]
    public void InfSelector_PrefersCurrentWindowsFolder()
    {
        var infs = new[]
        {
            Inf(@"C:\d\WIN10\64\rt640x64.inf", "[Manufacturer]\n%R%=Realtek,NTamd64\nPCI\\VEN_10EC&DEV_8168"),
            Inf(@"C:\d\WIN11\64\rt25cx21x64.inf", "[Manufacturer]\n%R%=Realtek,NTamd64.10.0\nPCI\\VEN_10EC&DEV_8168"),
            Inf(@"C:\d\WIN11\32\rt.inf", "[Manufacturer]\n%R%=Realtek,NTx86\nPCI\\VEN_10EC&DEV_8168"),
            Inf(@"C:\d\WIN11\64\other.inf", "PCI\\VEN_10EC&DEV_8125 NTamd64"),
        };
        Assert.Equal(@"C:\d\WIN11\64\rt25cx21x64.inf", InfSelector.Select(infs, "VEN_10EC&DEV_8168", windows11: true));
        Assert.Equal(@"C:\d\WIN10\64\rt640x64.inf", InfSelector.Select(infs, "VEN_10EC&DEV_8168", windows11: false));
        Assert.Null(InfSelector.Select(infs, "VEN_8086&DEV_15BC", true));
    }

    [Theory]
    [InlineData(@"PCI\VEN_10EC&DEV_8168&SUBSYS_7C131462&REV_15\4&1234", "VEN_10EC&DEV_8168")]
    [InlineData(@"pci\ven_8086&dev_15bc&subsys", "VEN_8086&DEV_15BC")]
    [InlineData("USB\\VID_046D", null)]
    public void VenDev(string id, string? expected)
    {
        Assert.Equal(expected, InfSelector.VenDev(id));
    }

    [Fact]
    public void NicSites()
    {
        Assert.Equal(VendorSites.Realtek, VendorSites.ForNic("VEN_10EC&DEV_8168", "Realtek PCIe GbE Family Controller"));
        Assert.Equal(VendorSites.IntelEthernet, VendorSites.ForNic("VEN_8086&DEV_15BC", "Intel(R) Ethernet Connection"));
        Assert.Equal(VendorSites.Killer, VendorSites.ForNic("VEN_8086&DEV_15F3", "Killer E3100G 2.5 Gigabit Ethernet Controller"));
        Assert.Null(VendorSites.ForNic("VEN_14E4&DEV_1677", "Broadcom"));
    }

    [Fact]
    public void BoardSites()
    {
        BoardSite msi = VendorSites.ForBoard("Micro-Star International Co., Ltd.", "H310M PRO-VD PLUS", false, string.Empty, string.Empty);
        Assert.Equal("https://www.msi.com/Motherboard/H310M-PRO-VD-PLUS/support", msi.Url);
        Assert.Equal(msi.Url, msi.Choose(200));
        Assert.Equal(msi.Url, msi.Choose(403));
        Assert.Equal(msi.Url, msi.Choose(null));
        Assert.Equal(msi.SearchUrl, msi.Choose(404));

        BoardSite x99 = VendorSites.ForBoard("HUANANZHI", "X99-F8", false, string.Empty, string.Empty);
        Assert.Null(x99.Url);
        Assert.Null(x99.SearchUrl);
        Assert.Contains("Windows Update", x99.Note);

        BoardSite blank = VendorSites.ForBoard("ASUSTeK COMPUTER INC.", "Default string", false, string.Empty, string.Empty);
        Assert.Null(blank.Url);
        Assert.NotNull(blank.Note);

        BoardSite gigabyte = VendorSites.ForBoard("Gigabyte Technology Co., Ltd.", "B450M DS3H", false, string.Empty, string.Empty);
        Assert.Equal(gigabyte.SearchUrl, gigabyte.Choose(null));

        BoardSite lenovo = VendorSites.ForBoard("LENOVO", "LNVNB161216", true, "LENOVO", "82JW");
        Assert.Equal("https://pcsupport.lenovo.com/", lenovo.Url);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(28, "нет драйвера")]
    [InlineData(10, "ошибка (код 10)")]
    public void DeviceProblems(int code, string? expected)
    {
        Assert.Equal(expected, DeviceRules.Problem(code));
    }

    [Fact]
    public void DeviceRules_SkipsAndOldDates()
    {
        Assert.True(DeviceRules.IsSkipped(22));
        Assert.True(DeviceRules.IsSkipped(45));
        Assert.False(DeviceRules.IsSkipped(28));
        Assert.Equal(string.Empty, DeviceRules.DateText(new DateTime(1968, 1, 1)));
        Assert.Equal("21.06.2006", DeviceRules.DateText(new DateTime(2006, 6, 21)));
    }
}
