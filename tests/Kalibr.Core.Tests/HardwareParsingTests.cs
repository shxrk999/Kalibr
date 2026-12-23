using Kalibr.Core.Hardware;

namespace Kalibr.Core.Tests;

public class HardwareParsingTests
{
    [Theory]
    [InlineData("32.0.15.8278", "582.78")]
    [InlineData("31.0.15.8157", "581.57")]
    [InlineData("32.0.15.8228", "582.28")]
    [InlineData("27.21.14.5671", "456.71")]
    [InlineData("30.0.14.7141", "471.41")]
    [InlineData("", null)]
    [InlineData("abc", null)]
    public void NvidiaDriverVersion(string windows, string? expected)
    {
        Assert.Equal(expected, HardwareText.NvidiaDriverVersion(windows));
    }

    [Fact]
    public void NvidiaVersionsCompare()
    {
        Assert.True(HardwareText.CompareNvidiaVersions("581.57", "582.28") < 0);
        Assert.True(HardwareText.CompareNvidiaVersions("582.78", "582.28") > 0);
    }

    [Theory]
    [InlineData("H310M PRO-VD PLUS (MS-7C13)", "H310M PRO-VD PLUS")]
    [InlineData("B450 TOMAHAWK MAX (MS-7C02)", "B450 TOMAHAWK MAX")]
    [InlineData("PRIME Z390-A", "PRIME Z390-A")]
    public void BoardProduct(string raw, string expected)
    {
        Assert.Equal(expected, HardwareText.CleanBoardProduct(raw));
    }

    [Theory]
    [InlineData("Micro-Star International Co., Ltd.", "MSI")]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("Gigabyte Technology Co., Ltd.", "Gigabyte")]
    [InlineData("HUANANZHI", "Huananzhi")]
    public void Vendor(string raw, string expected)
    {
        Assert.Equal(expected, HardwareText.ShortVendor(raw));
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz", "Intel Core i3-9100F")]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor", "AMD Ryzen 5 3600")]
    [InlineData("Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz", "Intel Xeon E5-2666 v3")]
    public void CpuName(string raw, string expected)
    {
        Assert.Equal(expected, HardwareText.CleanCpuName(raw));
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz", CpuKind.IntelCore, 9, 3)]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400F", CpuKind.IntelCore, 12, 5)]
    [InlineData("Intel(R) Core(TM) i7-6700K CPU @ 4.00GHz", CpuKind.IntelCore, 6, 7)]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor", CpuKind.AmdRyzen, 5, 7)]
    [InlineData("AMD Ryzen 5 PRO 4650G with Radeon Graphics", CpuKind.AmdRyzen, 4, 5)]
    public void CpuModels(string name, CpuKind kind, int gen, int tier)
    {
        CpuModel m = CpuModel.Parse(name);
        Assert.Equal(kind, m.Kind);
        Assert.Equal(gen, m.Generation);
        Assert.Equal(tier, m.Tier);
    }

    [Theory]
    [InlineData("Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz", 3, true)]
    [InlineData("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz", 4, true)]
    [InlineData("Intel(R) Xeon(R) CPU E5-2650L v2 @ 1.70GHz", 2, false)]
    [InlineData("Intel(R) Xeon(R) CPU E5-2690 0 @ 2.90GHz", 1, false)]
    [InlineData("Intel(R) Xeon(R) CPU E5-2670 @ 2.60GHz", 1, false)]
    public void Xeon(string name, int version, bool x99)
    {
        CpuModel m = CpuModel.Parse(name);
        Assert.True(m.IsXeon);
        Assert.Equal("E5", m.XeonFamily);
        Assert.Equal(version, m.XeonVersion);
        Assert.Equal(x99, m.IsX99Xeon);
    }

    [Theory]
    [InlineData("KF426C16BB/8", 2666)]
    [InlineData("KF560C40BBK2-32", 6000)]
    [InlineData("HX432C16FB3/8", 3200)]
    [InlineData("KVR26N19S8/8", 2666)]
    [InlineData("CT8G4DFS8266.M8FD", 2666)]
    [InlineData("CT16G4DFD832A", 3200)]
    [InlineData("CT16G4SFRA32A.C8FE", 3200)]
    [InlineData("BL8G32C16U4B.M8FE1", 3200)]
    [InlineData("CMK16GX4M2B3200C16", 3200)]
    [InlineData("F4-3600C16D-16GTZNC", 3600)]
    [InlineData("PVS416G320C6", 3200)]
    [InlineData("M378A1K43CB2-CTD", 2666)]
    [InlineData("HMA81GU6CJR8N-VK", 2666)]
    [InlineData("MTA8ATF1G64AZ-2G6E1", 2666)]
    [InlineData("859B", null)]
    [InlineData("", null)]
    public void MemoryPartNumbers(string part, int? expected)
    {
        Assert.Equal(expected, MemoryInfo.SpeedFromPartNumber(part));
    }

    private static MemoryModule Module(string locator, string bank = "") => new() { CapacityBytes = 8L << 30, DeviceLocator = locator, BankLabel = bank };

    [Fact]
    public void Channels()
    {
        Assert.Equal(ChannelMode.Dual, MemoryInfo.DetectChannels(new[] { Module("ChannelA-DIMM0", "BANK 0"), Module("ChannelB-DIMM0", "BANK 2") }));
        Assert.Equal(ChannelMode.Single, MemoryInfo.DetectChannels(new[] { Module("ChannelA-DIMM0"), Module("ChannelA-DIMM1") }));
        Assert.Equal(ChannelMode.Dual, MemoryInfo.DetectChannels(new[] { Module("DIMM_A2"), Module("DIMM_B2") }));
        Assert.Equal(ChannelMode.Dual, MemoryInfo.DetectChannels(new[] { Module("DIMM 0", "P0 CHANNEL A"), Module("DIMM 0", "P0 CHANNEL B") }));
        Assert.Equal(ChannelMode.Quad, MemoryInfo.DetectChannels(new[] { Module("DIMM_A1"), Module("DIMM_B1"), Module("DIMM_C1"), Module("DIMM_D1") }));
        Assert.Equal(ChannelMode.Single, MemoryInfo.DetectChannels(new[] { Module("DIMM1") }));
        Assert.Equal(ChannelMode.Unknown, MemoryInfo.DetectChannels(new[] { Module("DIMM1"), Module("DIMM2") }));
    }

    [Theory]
    [InlineData("NVIDIA GeForce GTX 1050 Ti", GpuFamily.NvidiaGtx10)]
    [InlineData("NVIDIA GeForce GT 1030", GpuFamily.NvidiaGtx10)]
    [InlineData("NVIDIA GeForce GTX 970", GpuFamily.NvidiaGtx900)]
    [InlineData("NVIDIA GeForce GTX 1660 SUPER", GpuFamily.NvidiaGtx16)]
    [InlineData("NVIDIA GeForce RTX 2060", GpuFamily.NvidiaRtx20)]
    [InlineData("NVIDIA GeForce RTX 3060 Ti", GpuFamily.NvidiaRtx30)]
    [InlineData("NVIDIA GeForce RTX 4070", GpuFamily.NvidiaRtx40)]
    [InlineData("NVIDIA GeForce RTX 5080", GpuFamily.NvidiaRtx50)]
    [InlineData("NVIDIA TITAN V", GpuFamily.NvidiaVolta)]
    [InlineData("Radeon RX 580 Series", GpuFamily.AmdPolaris)]
    [InlineData("AMD Radeon RX 570", GpuFamily.AmdPolaris)]
    [InlineData("AMD Radeon RX 480", GpuFamily.AmdPolaris)]
    [InlineData("AMD Radeon RX 5700 XT", GpuFamily.AmdRdna)]
    [InlineData("AMD Radeon RX 6600", GpuFamily.AmdRdna)]
    [InlineData("AMD Radeon RX 9070 XT", GpuFamily.AmdRdna)]
    [InlineData("Radeon RX Vega", GpuFamily.AmdVega)]
    [InlineData("AMD Radeon R9 200 Series", GpuFamily.AmdGcnOlder)]
    [InlineData("AMD Radeon HD 7850", GpuFamily.AmdGcnOlder)]
    [InlineData("Intel(R) Arc(TM) A750 Graphics", GpuFamily.IntelArc)]
    [InlineData("Intel(R) UHD Graphics 630", GpuFamily.IntelIntegrated)]
    public void GpuFamilies(string name, GpuFamily family)
    {
        Assert.Equal(family, GpuCatalog.Classify(name));
    }

    [Fact]
    public void OldRadeonAndRebar()
    {
        Assert.True(GpuCatalog.IsOldRadeon(GpuCatalog.Classify("Radeon RX 580 Series")));
        Assert.False(GpuCatalog.IsOldRadeon(GpuCatalog.Classify("AMD Radeon RX 6600")));
        Assert.True(GpuCatalog.SupportsResizableBar(GpuFamily.AmdRdna, "AMD Radeon RX 6600"));
        Assert.False(GpuCatalog.SupportsResizableBar(GpuFamily.AmdRdna, "AMD Radeon RX 5700 XT"));
        Assert.False(GpuCatalog.SupportsResizableBar(GpuFamily.NvidiaGtx10, "NVIDIA GeForce GTX 1050 Ti"));
        Assert.True(GpuCatalog.SupportsResizableBar(GpuFamily.NvidiaRtx30, "RTX 3060"));
    }

    [Theory]
    [InlineData("H310M PRO-VD PLUS (MS-7C13)", "H310")]
    [InlineData("B450 TOMAHAWK MAX", "B450")]
    [InlineData("PRIME Z390-A", "Z390")]
    [InlineData("ROG STRIX B550-F GAMING", "B550")]
    [InlineData("X99-F8", "X99")]
    [InlineData("MAG B660M MORTAR", "B660")]
    [InlineData("Default string", null)]
    public void Chipset(string board, string? expected)
    {
        Assert.Equal(expected, PlatformRules.ChipsetFromBoard(board));
    }

    [Fact]
    public void MemoryLimits()
    {
        var i3 = PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz"), "Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz", "H310");
        Assert.Equal(2400, i3?.LimitMHz);

        var i5z = PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Core(TM) i5-9600K"), "i5-9600K", "Z390");
        Assert.Null(i5z);

        var i7 = PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Core(TM) i7-10700"), "i7-10700", "B460");
        Assert.Equal(2933, i7?.LimitMHz);

        Assert.Equal(2133, PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz"), "E5-2666 v3", "X99")?.LimitMHz);
        Assert.Equal(1600, PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Xeon(R) CPU E5-2670 @ 2.60GHz"), "E5-2670", null)?.LimitMHz);
        Assert.Equal(1866, PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Xeon(R) CPU E5-2680 v2"), "E5-2680 v2", null)?.LimitMHz);
        Assert.Equal(2400, PlatformRules.MemoryLimit(CpuModel.Parse("Intel(R) Xeon(R) CPU E5-2680 v4"), "E5-2680 v4", null)?.LimitMHz);
    }

    [Fact]
    public void DirectXSettings_KeepsOtherPairs()
    {
        Assert.Equal("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;", DirectXSettings.Set("VRROptimizeEnable=0;", "SwapEffectUpgradeEnable", "1"));
        Assert.Equal("SwapEffectUpgradeEnable=0;VRROptimizeEnable=1;", DirectXSettings.Set("SwapEffectUpgradeEnable=1;VRROptimizeEnable=1;", "SwapEffectUpgradeEnable", "0"));
        Assert.Equal("1", DirectXSettings.Parse("SwapEffectUpgradeEnable=1;")["SwapEffectUpgradeEnable"]);
    }
}
