using Kalibr.Core.Analysis;
using Kalibr.Core.Hardware;
using Kalibr.Core.Model;

namespace Kalibr.Core.Tests;

public class RecommendationTests
{
    private static readonly DateTime Now = new(2026, 11, 11);
    private const long Gb = 1L << 30;

    /// <summary>Пример ПК с четырьмя потоками и памятью на частоте ниже паспортной.</summary>
    private static HardwareSnapshot ThisPc() => new()
    {
        Cpu = new CpuInfo { Name = "Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz", Cores = 4, Threads = 4, BaseClockMHz = 3600 },
        Gpus = new[]
        {
            new GpuInfo
            {
                Name = "NVIDIA GeForce GTX 1050 Ti", Vendor = GpuVendor.Nvidia, VramBytes = 4 * Gb, DriverVersion = "32.0.15.8278",
                DriverDate = new DateTime(2026, 6, 25), PcieCurrentWidth = 16, PcieMaxWidth = 16, PcieCurrentGen = 1, PcieMaxGen = 3,
                LargestBarBytes = 288L << 20,
            },
        },
        Memory = new[]
        {
            new MemoryModule { CapacityBytes = 8 * Gb, SpeedMHz = 2400, ConfiguredMHz = 2400, Type = "DDR4", PartNumber = "CT8G4DFS8266.M8FD", DeviceLocator = "ChannelA-DIMM0" },
            new MemoryModule { CapacityBytes = 8 * Gb, SpeedMHz = 2400, ConfiguredMHz = 2400, Type = "DDR4", PartNumber = "KF426C16BB/8", DeviceLocator = "ChannelB-DIMM0" },
        },
        Disks = new[] { new DiskInfo { Model = "KINGSTON SA400S37/480G", Media = DiskMedia.Ssd, Bus = "SATA", SizeBytes = 480_103_981_056, IsSystem = true } },
        SystemDriveSizeBytes = 479_000_000_000,
        SystemDriveFreeBytes = 200_000_000_000,
        Monitors = new[] { new MonitorInfo { Name = "Test Display", Width = 1920, Height = 1080, CurrentHz = 165, MaxHz = 165 } },
        Networks = new[] { new NetworkInfo { Name = "Realtek PCIe GbE Family Controller", SpeedBps = 1_000_000_000, IsConnected = true } },
        Os = new OsInfo { ProductName = "Windows 11 Pro", DisplayVersion = "25H2", Build = 26200, Ubr = 9974 },
        Board = new BoardInfo { Manufacturer = "Micro-Star International Co., Ltd.", Product = "H310M PRO-VD PLUS (MS-7C13)" },
        MemoryIntegrityOn = false,
        WindowedGameOptimization = true,
    };

    private static IReadOnlyList<Recommendation> Build(HardwareSnapshot s) => RecommendationEngine.Build(s, Now);

    private static string[] Keys(HardwareSnapshot s) => Build(s).Select(r => r.Key).ToArray();

    [Fact]
    public void InvalidSavedAnalysis_IsIgnoredAndCanBeReplaced()
    {
        using var dir = new TempDir();
        var path = dir.File("analysis.json");
        var store = new AnalysisStore(path);
        File.WriteAllText(path, "{\"Cpu\":null}");
        Assert.Null(store.Load());
        File.WriteAllText(path, "{\"Gpus\":[null]}");
        Assert.Null(store.Load());
        store.Save(ThisPc());
        Assert.Equal(ThisPc().Cpu.Name, store.Load()?.Cpu.Name);
    }

    [Fact]
    public void MissingData_DoesNotProduceAnAllClear()
    {
        var recs = Build(ThisPc() with { Warnings = ["Состояние диска недоступно"] });
        Assert.DoesNotContain(recs, r => r.Key == "ok");
        Assert.Contains(recs, r => r.Key == "incomplete" && r.Text.Contains("диска", StringComparison.Ordinal));
    }

    [Fact]
    public void ThisPc_OnlyPlatformLimitInfo_NoXmpAdvice()
    {
        IReadOnlyList<Recommendation> recs = Build(ThisPc());
        Assert.DoesNotContain(recs, r => r.Key == "ram-xmp");
        Recommendation limit = Assert.Single(recs, r => r.Key == "ram-limit");
        Assert.Equal(Severity.Info, limit.Severity);
        Assert.Contains("2400", limit.Title);
        Assert.DoesNotContain(recs, r => r.Key is "gpu-rebar" or "gpu-pcie" or "monitor-hz");
        Assert.Contains(recs, r => r.Key == "ok");
    }

    [Fact]
    public void XmpOff_OnUnlockedPlatform()
    {
        HardwareSnapshot s = ThisPc() with
        {
            Cpu = new CpuInfo { Name = "Intel(R) Core(TM) i5-9600K CPU" },
            Board = new BoardInfo { Product = "PRIME Z390-A" },
            Memory = new[]
            {
                new MemoryModule { CapacityBytes = 8 * Gb, SpeedMHz = 2133, ConfiguredMHz = 2133, PartNumber = "CMK16GX4M2B3200C16", DeviceLocator = "DIMM_A2" },
                new MemoryModule { CapacityBytes = 8 * Gb, SpeedMHz = 2133, ConfiguredMHz = 2133, PartNumber = "CMK16GX4M2B3200C16", DeviceLocator = "DIMM_B2" },
            },
        };
        Recommendation r = Assert.Single(Build(s), x => x.Key == "ram-xmp");
        Assert.Equal(Severity.Important, r.Severity);
        Assert.Contains("3200", r.Title);
    }

    [Fact]
    public void NoXmpAdvice_OnLaptopOrXeon()
    {
        HardwareSnapshot slow = ThisPc() with
        {
            Cpu = new CpuInfo { Name = "AMD Ryzen 5 3600 6-Core Processor" },
            Board = new BoardInfo { Product = "B450 TOMAHAWK MAX" },
            Memory = new[] { new MemoryModule { CapacityBytes = 16 * Gb, SpeedMHz = 2133, ConfiguredMHz = 2133, PartNumber = "F4-3600C16D-16GTZNC", DeviceLocator = "DIMM_A2" } },
        };
        Assert.Contains("ram-xmp", Keys(slow));
        Assert.DoesNotContain("ram-xmp", Keys(slow with { IsLaptop = true }));
        Assert.Contains("laptop", Keys(slow with { IsLaptop = true }));
        Assert.DoesNotContain("ram-xmp", Keys(slow with { Cpu = new CpuInfo { Name = "Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz" } }));
    }

    [Fact]
    public void X99Xeon_CStatesAdvice_ImportantOnWindows11()
    {
        HardwareSnapshot s = ThisPc() with { Cpu = new CpuInfo { Name = "Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz" } };
        Recommendation r = Assert.Single(Build(s), x => x.Key == "x99-cstates");
        Assert.Equal(Severity.Important, r.Severity);
        Assert.Contains("Package C State Limit = C0/C1", r.Text);
        Assert.Contains("F4", r.Text);

        HardwareSnapshot win10 = s with { Os = new OsInfo { Build = 19045 } };
        Assert.Equal(Severity.Desirable, Build(win10).Single(x => x.Key == "x99-cstates").Severity);
        Assert.DoesNotContain("x99-cstates", Keys(ThisPc() with { Cpu = new CpuInfo { Name = "Intel(R) Xeon(R) CPU E5-2680 v2" } }));
    }

    [Fact]
    public void OldRadeon_Windows11_WindowedOptimization()
    {
        HardwareSnapshot s = ThisPc() with { Gpus = new[] { new GpuInfo { Name = "Radeon RX 580 Series", Vendor = GpuVendor.Amd, DriverVersion = "31.0.1", DriverDate = Now.AddDays(-30) } } };
        Assert.Contains("old-radeon-windowed", Keys(s));
        Assert.DoesNotContain("old-radeon-windowed", Keys(s with { WindowedGameOptimization = false }));
        Assert.DoesNotContain("old-radeon-windowed", Keys(s with { Os = new OsInfo { Build = 19045 } }));
        Assert.DoesNotContain("old-radeon-windowed", Keys(ThisPc()));
    }

    [Fact]
    public void Gpu_DriverMissingOrOld()
    {
        HardwareSnapshot none = ThisPc() with { Gpus = new[] { new GpuInfo { Name = "Базовый видеоадаптер (Майкрософт)", HasDriverProblem = true } } };
        Assert.Equal(Severity.Important, Build(none).Single(r => r.Key == "gpu-no-driver").Severity);

        HardwareSnapshot old = ThisPc() with { Gpus = new[] { ThisPc().Gpus[0] with { DriverDate = Now.AddDays(-500) } } };
        Assert.Contains("gpu-old-driver", Keys(old));
    }

    [Fact]
    public void Gpu_RebarAndPcie()
    {
        HardwareSnapshot s = ThisPc() with
        {
            Cpu = new CpuInfo { Name = "AMD Ryzen 5 5600X 6-Core Processor" },
            Board = new BoardInfo { Product = "B550M" },
            Gpus = new[]
            {
                new GpuInfo
                {
                    Name = "NVIDIA GeForce RTX 3060", Vendor = GpuVendor.Nvidia, VramBytes = 12 * Gb, DriverVersion = "32.0.15.8278", DriverDate = Now,
                    PcieCurrentWidth = 8, PcieMaxWidth = 16, LargestBarBytes = 256L << 20,
                },
            },
        };
        string[] keys = Keys(s);
        Assert.Contains("gpu-rebar", keys);
        Assert.Contains("gpu-pcie", keys);

        HardwareSnapshot on = s with { Gpus = new[] { s.Gpus[0] with { LargestBarBytes = 16 * Gb, PcieCurrentWidth = 16 } } };
        Assert.DoesNotContain("gpu-rebar", Keys(on));
        Assert.DoesNotContain("gpu-pcie", Keys(on));
    }

    [Fact]
    public void Ram_SingleChannelAndLow()
    {
        HardwareSnapshot s = ThisPc() with { Memory = new[] { ThisPc().Memory[0] } };
        IReadOnlyList<Recommendation> recs = Build(s);
        Assert.Equal(Severity.Important, recs.Single(r => r.Key == "ram-single").Severity);
        Assert.Equal(Severity.Desirable, recs.Single(r => r.Key == "ram-low").Severity);
        Assert.Equal(Severity.Important, recs[0].Severity); // отсортировано по важности
    }

    [Fact]
    public void Monitor_Disk_Network_Hvci()
    {
        HardwareSnapshot s = ThisPc() with
        {
            Monitors = new[] { new MonitorInfo { Name = "Test Display", Width = 1920, Height = 1080, CurrentHz = 60, MaxHz = 165 } },
            Disks = new[] { new DiskInfo { Model = "WDC", Media = DiskMedia.Hdd, IsSystem = true } },
            SystemDriveFreeBytes = 10_000_000_000,
            SystemDriveSizeBytes = 500_000_000_000,
            Networks = new[] { new NetworkInfo { Name = "Realtek", SpeedBps = 100_000_000, IsConnected = true } },
            MemoryIntegrityOn = true,
        };
        IReadOnlyList<Recommendation> recs = Build(s);
        Assert.Contains(recs, r => r.Key == "monitor-hz" && r.Title.Contains("60") && r.Title.Contains("165"));
        Assert.Equal(Severity.Important, recs.Single(r => r.Key == "disk-hdd").Severity);
        Assert.Equal(Severity.Important, recs.Single(r => r.Key == "disk-space").Severity);
        Assert.Contains(recs, r => r.Key == "net-100");
        Assert.Equal(RecommendationAction.OpenCoreIsolation, recs.Single(r => r.Key == "hvci").Action);
        Assert.DoesNotContain(recs, r => r.Key == "ok");

        HardwareSnapshot wifi = ThisPc() with { Networks = new[] { new NetworkInfo { Name = "Intel Wi-Fi 6", IsWireless = true, IsConnected = true, SpeedBps = 866_000_000 } } };
        Assert.Equal(Severity.Info, Build(wifi).Single(r => r.Key == "net-wifi").Severity);
    }

    [Fact]
    public void Cards_ThisPc()
    {
        IReadOnlyList<AnalysisCard> cards = AnalysisCards.Build(ThisPc());
        Assert.Equal(10, cards.Count);
        Assert.Equal("Intel Core i3-9100F", cards[0].Value);
        Assert.Contains("4 ядра · 4 потока", cards[0].Details);
        Assert.Contains("Драйвер 582.78", cards[1].Details);
        Assert.Contains("x16 из x16", cards[1].Details);
        Assert.Contains("Resizable BAR выключен", cards[1].Details);
        Assert.Equal("16 ГБ DDR4", cards[2].Value);
        Assert.Contains("2400 МГц (паспорт 2666)", cards[2].Details);
        Assert.Contains("Двухканальный", cards[2].Details);
        Assert.Equal("SSD · 480 ГБ", cards[3].Value);
        Assert.Contains("165 Гц (максимум)", cards[4].Details);
        Assert.Equal("Кабель · 1 Гбит/с", cards[5].Value);
        Assert.Contains("сборка 26200.9974", cards[6].Details);
        Assert.Equal("MSI H310M PRO-VD PLUS", cards[7].Value);
        Assert.Equal("1 диск", cards[8].Value);
        Assert.Contains("нет данных", cards[9].Details);
    }

    [Theory]
    [InlineData(4, 16, DiskMedia.Ssd, true)]
    [InlineData(8, 8, DiskMedia.Ssd, true)]
    [InlineData(8, 16, DiskMedia.Hdd, true)]
    [InlineData(8, 16, DiskMedia.Ssd, false)]
    [InlineData(0, 0, DiskMedia.Unknown, false)]
    public void DefenderAdviceRequiresActiveProtectionAndKnownHardwareLimit(int threads, int gb, DiskMedia disk, bool expected)
    {
        var s = new HardwareSnapshot
        {
            Cpu = new CpuInfo { Threads = threads }, Memory = [new MemoryModule { CapacityBytes = gb * Gb }],
            Disks = [new DiskInfo { IsSystem = true, Media = disk }], DefenderRealtimeOn = true,
        };
        Assert.Equal(expected, Keys(s).Contains("defender-comparison"));
        Assert.DoesNotContain("defender-comparison", Keys(s with { DefenderRealtimeOn = false }));
        Assert.DoesNotContain("defender-comparison", Keys(s with { DefenderRealtimeOn = null }));
    }

    [Fact]
    public void BitLockerReviewRequiresEncryptedSystemHddOnLimitedDesktop()
    {
        var baseline = ThisPc() with { SystemVolumeEncryption = VolumeEncryptionState.Encrypted };
        Assert.Contains("bitlocker-keep", Keys(baseline));
        var hdd = baseline with { Disks = [new DiskInfo { IsSystem = true, Media = DiskMedia.Hdd }] };
        Assert.Contains("bitlocker-review", Keys(hdd));
        Assert.Contains("bitlocker-keep", Keys(hdd with { IsLaptop = true }));
        Assert.Contains("bitlocker-keep", Keys(hdd with { Cpu = new CpuInfo { Threads = 12 } }));
        foreach (var state in Enum.GetValues<VolumeEncryptionState>().Where(s => s != VolumeEncryptionState.Encrypted))
        {
            Assert.DoesNotContain(Build(hdd with { SystemVolumeEncryption = state }), r => r.Action == RecommendationAction.OpenEncryption);
        }
    }

    [Fact]
    public void Report_ContainsSections()
    {
        HardwareSnapshot s = ThisPc();
        string report = AnalysisCards.Report(s, Build(s), "0.2.0");
        Assert.Contains("ПРОЦЕССОР", report);
        Assert.Contains("РЕКОМЕНДАЦИИ", report);
        Assert.Contains("[ИНФО]", report);
    }

    [Fact]
    public void Store_RoundTrip()
    {
        using var dir = new TempDir();
        var store = new AnalysisStore(dir.File("analysis.json"));
        Assert.Null(store.Load());
        store.Save(ThisPc());
        HardwareSnapshot? loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal("NVIDIA GeForce GTX 1050 Ti", loaded.PrimaryGpu?.Name);
        Assert.Equal(2, loaded.Memory.Count);
        Assert.Equal(26200, loaded.Os.Build);
    }
}
