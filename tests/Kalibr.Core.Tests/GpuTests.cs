using System.Buffers.Binary;
using Kalibr.Core.Gpu;
using Kalibr.Core.Hardware;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;

namespace Kalibr.Core.Tests;

/// <summary>Тестовая GTX 1050 Ti с фиксированным лимитом мощности без поддержки смещений NVML.</summary>
internal sealed class FakeGpu : INvidiaGpuControl
{
    public double PowerW { get; set; } = 75;

    public PowerLimitInfo? PowerInfo { get; set; } = new(52.5, 75, 75, 75);

    public int PstateCore { get; set; } = 100;

    public int PstateMemory { get; set; } = 300;

    public bool HasPstates { get; set; } = true;

    public OffsetRange? NvmlCore { get; set; }

    public int NvmlCoreOffset { get; set; }

    public int NvmlMemoryOffset { get; set; }

    /// <summary>Драйвер «не применяет» смещения (молча оставляет старые).</summary>
    public bool IgnoreWrites { get; set; }

    public bool FailAfterCore { get; set; }

    public bool IsAvailable => true;

    public int? ManualFanPercent { get; private set; }

    public List<string> Calls { get; } = new();

    public GpuControlInfo ReadInfo() => new()
    {
        Power = PowerInfo == null ? null : PowerInfo with { CurrentW = PowerW },
        NvmlCore = NvmlCore,
        NvmlMemory = NvmlCore,
        NvmlCoreOffset = NvmlCoreOffset,
        NvmlMemoryOffset = NvmlMemoryOffset,
        Pstates = HasPstates
            ? new PstateClocks { Core = new OffsetRange(-200, 1200), CoreOffset = PstateCore, Memory = new OffsetRange(-1000, 1000), MemoryOffset = PstateMemory }
            : null,
        CanWritePstates = HasPstates,
        Fans = new FanInfo(1, 30, 100),
        StockMemoryMHz = 3504,
    };

    public void SetPowerLimit(double watts)
    {
        Calls.Add($"power {watts}");
        PowerW = watts;
    }

    public void SetNvmlOffsets(int coreMHz, int memoryMHz)
    {
        Calls.Add($"nvml {coreMHz} {memoryMHz}");
        NvmlCoreOffset = coreMHz;
        if (FailAfterCore)
        {
            throw new UnauthorizedAccessException("Драйвер отклонил изменение памяти");
        }
        NvmlMemoryOffset = memoryMHz;
    }

    public void SetPstateOffsets(int coreMHz, int? memoryMHz)
    {
        Calls.Add($"pstates {coreMHz} {memoryMHz}");
        if (!IgnoreWrites)
        {
            PstateCore = coreMHz;
            PstateMemory = memoryMHz ?? PstateMemory;
        }
    }

    public void SetFans(int percent)
    {
        Calls.Add($"fans {percent}");
        ManualFanPercent = percent;
    }

    public void SetFansAuto()
    {
        Calls.Add("fans auto");
        ManualFanPercent = null;
    }
}

internal sealed class FakeLogonTasks : ILogonTasks
{
    public Dictionary<string, string> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Exists(string path) => Tasks.ContainsKey(path);

    public bool Disabled { get; set; }

    public LogonTaskStatus Check(string path, string executable, string arguments) =>
        !Tasks.TryGetValue(path, out string? command) ? LogonTaskStatus.Missing :
        command != executable + " " + arguments ? LogonTaskStatus.Different :
        Disabled ? LogonTaskStatus.Disabled : LogonTaskStatus.Ready;

    public void RegisterAtLogon(string path, string executable, string arguments, string description) => Tasks[path] = executable + " " + arguments;

    public void Delete(string path) => Tasks.Remove(path);
}

public class GpuRulesTests
{
    [Theory]
    [InlineData(GpuFamily.NvidiaRtx50, 150)]
    [InlineData(GpuFamily.NvidiaRtx40, 100)]
    [InlineData(GpuFamily.NvidiaRtx30, 75)]
    [InlineData(GpuFamily.NvidiaRtx20, 75)]
    [InlineData(GpuFamily.NvidiaGtx16, 75)]
    [InlineData(GpuFamily.NvidiaGtx10, 75)]
    [InlineData(GpuFamily.NvidiaGtx900, 50)]
    [InlineData(GpuFamily.NvidiaOlder, 50)]
    public void Core_offset_by_generation(GpuFamily family, int expected) =>
        Assert.Equal(expected, GpuRules.RecommendedCoreOffset(family));

    [Theory]
    [InlineData(3504, 175)] // GTX 1050 Ti: 5 % = 175,2 → 175
    [InlineData(7001, 350)] // RTX 3060: 350,05 → 350
    [InlineData(1000, 100)] // меньше 100 → 100
    [InlineData(15000, 600)] // больше 600 → 600
    [InlineData(0, 100)]
    public void Memory_offset_is_5_percent_multiple_of_25_within_100_600(int stock, int expected)
    {
        int value = GpuRules.RecommendedMemoryOffset(stock);
        Assert.Equal(expected, value);
        Assert.Equal(0, value % 25);
    }

    [Theory]
    [InlineData(null, TempLevel.Normal)]
    [InlineData(71.9, TempLevel.Normal)]
    [InlineData(72.0, TempLevel.Warm)]
    [InlineData(82.9, TempLevel.Warm)]
    [InlineData(83.0, TempLevel.Hot)]
    public void Temperature_levels_72_and_83(double? t, TempLevel expected) => Assert.Equal(expected, GpuRules.Level(t));

    [Fact]
    public void Manual_fans_return_to_auto_at_85_or_on_sensor_loss()
    {
        Assert.False(GpuRules.MustReturnFansToAuto(true, 84.9));
        Assert.True(GpuRules.MustReturnFansToAuto(true, 85));
        Assert.False(GpuRules.MustReturnFansToAuto(false, 95));
        Assert.True(GpuRules.MustReturnFansToAuto(true, null));
        Assert.True(GpuRules.MustReturnFansToAuto(true, double.NaN));
        Assert.False(GpuRules.MustReturnFansToAuto(false, null));
    }

    [Fact]
    public void Recommended_for_gtx_1050_ti_uses_extended_and_keeps_fixed_power()
    {
        GpuOcValues rec = GpuRules.Recommended(GpuFamily.NvidiaGtx10, false, new FakeGpu().ReadInfo(), new GpuOcValues());
        Assert.True(rec.Extended);
        Assert.Equal(75, rec.CoreOffset);
        Assert.Equal(175, rec.MemoryOffset);
        Assert.Null(rec.PowerLimitW);
    }

    [Fact]
    public void Recommended_on_laptop_is_half_and_power_is_max_on_desktop()
    {
        var gpu = new FakeGpu { PowerInfo = new PowerLimitInfo(100, 220, 170, 170), HasPstates = false, NvmlCore = new OffsetRange(-1000, 1000) };
        GpuOcValues desktop = GpuRules.Recommended(GpuFamily.NvidiaRtx40, false, gpu.ReadInfo(), new GpuOcValues());
        GpuOcValues laptop = GpuRules.Recommended(GpuFamily.NvidiaRtx40, true, gpu.ReadInfo(), new GpuOcValues());
        Assert.False(desktop.Extended);
        Assert.Equal(100, desktop.CoreOffset);
        Assert.Equal(175, desktop.MemoryOffset);
        Assert.Equal(220, desktop.PowerLimitW);
        Assert.Equal(50, laptop.CoreOffset);
        Assert.Equal(75, laptop.MemoryOffset);
        Assert.Equal(195, laptop.PowerLimitW);
    }

    [Fact]
    public void Recommended_is_clamped_to_driver_limits()
    {
        var gpu = new FakeGpu { HasPstates = false, NvmlCore = new OffsetRange(-50, 60) };
        GpuOcValues rec = GpuRules.Recommended(GpuFamily.NvidiaRtx50, false, gpu.ReadInfo(), new GpuOcValues());
        Assert.Equal(60, rec.CoreOffset);
        Assert.Equal(60, rec.MemoryOffset);
    }

    [Fact]
    public void Power_limit_of_1050_ti_is_fixed()
    {
        Assert.True(new PowerLimitInfo(52.5, 75, 75, 75).IsFixed);
        Assert.False(new PowerLimitInfo(100, 220, 170, 170).IsFixed);
    }

    [Fact]
    public void Validate_reports_out_of_range_values()
    {
        GpuControlInfo info = new FakeGpu().ReadInfo();
        Assert.Empty(GpuRules.Validate(new GpuOcValues { Extended = true, CoreOffset = 1200, MemoryOffset = -1000 }, info));
        Assert.Equal(2, GpuRules.Validate(new GpuOcValues { Extended = true, CoreOffset = 1300, MemoryOffset = 2000 }, info).Count);
        Assert.Single(GpuRules.Validate(new GpuOcValues { Extended = false, CoreOffset = 50 }, info)); // без расширенного NVML-смещений нет
        Assert.Single(GpuRules.Validate(new GpuOcValues { FanManual = true, FanPercent = 20 }, info));
    }

    [Fact]
    public void Error_series_is_logged_once()
    {
        var series = new ErrorSeries();
        Assert.True(series.Fail());
        Assert.False(series.Fail());
        Assert.False(series.Fail());
        Assert.True(series.Succeed());
        Assert.False(series.Succeed());
        Assert.True(series.Fail());
    }

    [Fact]
    public void History_keeps_last_values_in_order()
    {
        var h = new SampleHistory(3);
        foreach (double? v in new double?[] { 1, 2, null, 4, 5 })
        {
            h.Add(v);
        }

        Assert.Equal(new double?[] { null, 4, 5 }, h.Values());
    }
}

public class Pstates20Tests
{
    private const int P0 = 20;
    private const int Clock0 = P0 + 8;
    private const int Clock1 = Clock0 + 44;

    /// <summary>Диапазоны смещений GTX 1050 Ti: ядро −200…+1200 (сейчас +100), память −1000…+1000 (сейчас +300).</summary>
    private static byte[] Sample()
    {
        byte[] b = Pstates20.NewReadBuffer();
        Put(b, 8, 1); // numPstates
        Put(b, 12, 2); // numClocks
        Put(b, P0, 0); // P0
        Clock(b, Clock0, Pstates20.DomainGraphics, type: 1, 100_000, -200_000, 1_200_000, baseKhz: 1_999_000);
        Clock(b, Clock1, Pstates20.DomainMemory, type: 0, 300_000, -1_000_000, 1_000_000, baseKhz: 3_804_000);
        return b;
    }

    private static void Clock(byte[] b, int at, int domain, int type, int value, int min, int max, int baseKhz)
    {
        Put(b, at, domain);
        Put(b, at + 4, type);
        Put(b, at + 8, 1); // editable
        Put(b, at + 12, value);
        Put(b, at + 16, min);
        Put(b, at + 20, max);
        Put(b, type == 1 ? at + 28 : at + 24, baseKhz);
    }

    private static void Put(byte[] b, int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);

    [Fact]
    public void Size_and_version_match_nvapi_h()
    {
        Assert.Equal(7316, Pstates20.Size);
        Assert.Equal(0x11C94u, Pstates20.Version1);
    }

    [Fact]
    public void Parses_p0_clocks()
    {
        PstateClocks p = Pstates20.Parse(Sample())!;
        Assert.Equal(new OffsetRange(-200, 1200), p.Core);
        Assert.Equal(100, p.CoreOffset);
        Assert.Equal(1999, p.BaseCoreMHz);
        Assert.Equal(new OffsetRange(-1000, 1000), p.Memory);
        Assert.Equal(300, p.MemoryOffset);
        Assert.Equal(3804, p.BaseMemoryMHz);
    }

    [Fact]
    public void Rejects_unexpected_data()
    {
        byte[] wrongVersion = Sample();
        Put(wrongVersion, 0, 0x21C94);
        Assert.Null(Pstates20.Parse(wrongVersion));

        byte[] tooManyClocks = Sample();
        Put(tooManyClocks, 12, 9);
        Assert.Null(Pstates20.Parse(tooManyClocks));

        byte[] valueOutsideRange = Sample();
        Put(valueOutsideRange, Clock0 + 12, 1_500_000);
        Assert.Null(Pstates20.Parse(valueOutsideRange));

        byte[] insane = Sample();
        Put(insane, Clock0 + 20, 9_000_000);
        Assert.Null(Pstates20.Parse(insane));

        byte[] badType = Sample();
        Put(badType, Clock0 + 4, 7);
        Assert.Null(Pstates20.Parse(badType));

        Assert.Null(Pstates20.Parse(new byte[100]));
    }

    [Fact]
    public void Without_editable_core_there_is_no_extended_overclock()
    {
        byte[] b = Sample();
        Put(b, Clock0 + 8, 0);
        Assert.Null(Pstates20.Parse(b));

        byte[] notP0 = Sample();
        Put(notP0, P0, 8);
        Assert.Null(Pstates20.Parse(notP0));
    }

    [Fact]
    public void Write_buffer_has_one_pstate_and_one_clock_in_khz()
    {
        byte[] b = Pstates20.BuildDelta(Pstates20.DomainMemory, -50);
        Assert.Equal(Pstates20.Size, b.Length);
        Assert.Equal(Pstates20.Version1, BinaryPrimitives.ReadUInt32LittleEndian(b));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(P0)));
        Assert.Equal(Pstates20.DomainMemory, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(Clock0)));
        Assert.Equal(-50_000, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(Clock0 + 12)));
    }
}

public class GpuServiceTests
{
    private sealed class Env : IDisposable
    {
        public Env()
        {
            Journal = new RollbackJournal(Dir.File("rollback.json"), Log);
            State = new AppStateStore(Dir.File("settings.json"));
            Rollback = new RollbackService(Journal, new IRestorer[]
            {
                new GpuPowerRestorer(Gpu), new GpuOffsetRestorer(Gpu), new GpuFanRestorer(Gpu), new LogonTaskRestorer(Tasks),
            }, Log);
            Service = new GpuService(Gpu, Tasks, Journal, Rollback, Log, State, @"C:\Kalibr\Kalibr.exe", GpuService.ApplyArgument);
        }

        public TempDir Dir { get; } = new();

        public FakeLog Log { get; } = new();

        public FakeGpu Gpu { get; } = new();

        public FakeLogonTasks Tasks { get; } = new();

        public RollbackJournal Journal { get; }

        public RollbackService Rollback { get; }

        public AppStateStore State { get; }

        public GpuService Service { get; }

        public void Dispose() => Dir.Dispose();
    }

    [Fact]
    public void Apply_records_originals_and_restore_brings_them_back()
    {
        using var env = new Env();
        var values = new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175, FanManual = true, FanPercent = 55, ApplyAtLogon = true };

        IReadOnlyList<GpuReportLine> report = env.Service.Apply(values, includeFans: true);

        Assert.All(report, l => Assert.True(l.Ok, l.Text));
        Assert.Equal((75, 175), (env.Gpu.PstateCore, env.Gpu.PstateMemory));
        Assert.Equal(55, env.Gpu.ManualFanPercent);
        Assert.Equal(@"C:\Kalibr\Kalibr.exe --apply-gpu", env.Tasks.Tasks[GpuService.TaskPath]);
        Assert.Equal(values, env.State.Current.Gpu);

        RollbackEntry offsets = env.Journal.Find(GpuOffsetChange.KindName, GpuOffsetChange.Pstates)!;
        Assert.Equal("100", offsets.Data["core"]);
        Assert.Equal("300", offsets.Data["memory"]);
        Assert.Null(env.Journal.Find(GpuPowerLimitChange.KindName, "power")); // фиксированный лимит не трогается

        RestoreReport restore = env.Rollback.RestoreOwner(GpuService.Owner);
        Assert.True(restore.Success);
        Assert.Equal((100, 300), (env.Gpu.PstateCore, env.Gpu.PstateMemory));
        Assert.Null(env.Gpu.ManualFanPercent);
        Assert.Empty(env.Tasks.Tasks);
        Assert.Equal(0, env.Journal.Count);
    }

    [Fact]
    public void Second_apply_keeps_first_original()
    {
        using var env = new Env();
        env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175 }, includeFans: false);
        env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 50, MemoryOffset = 100 }, includeFans: false);

        Assert.Equal("100", env.Journal.Find(GpuOffsetChange.KindName, GpuOffsetChange.Pstates)!.Data["core"]);
    }

    [Fact]
    public void PartialOffsetFailure_RetainsTheOriginalAfterReloadAndDoesNotSaveOrSchedule()
    {
        using var env = new Env();
        env.Gpu.NvmlCore = new OffsetRange(-500, 500);
        env.Gpu.NvmlCoreOffset = 10;
        env.Gpu.NvmlMemoryOffset = 40;
        env.Gpu.FailAfterCore = true;
        var saved = new GpuOcValues { CoreOffset = 10, MemoryOffset = 40 };
        env.State.Update(s => s.Gpu = saved);
        var lines = env.Service.Apply(new GpuOcValues { CoreOffset = 80, MemoryOffset = 180, ApplyAtLogon = true }, false);
        Assert.False(Assert.Single(lines).Ok);
        Assert.Equal((80, 40), (env.Gpu.NvmlCoreOffset, env.Gpu.NvmlMemoryOffset));
        Assert.Equal(saved, env.State.Current.Gpu);
        Assert.Empty(env.Tasks.Tasks);

        var reopened = new RollbackJournal(env.Journal.FilePath, env.Log);
        var original = Assert.Single(reopened.Snapshot());
        Assert.Equal("10", original.Data["core"]);
        Assert.Equal("40", original.Data["memory"]);
        env.Gpu.FailAfterCore = false;
        var restore = new RollbackService(reopened, [new GpuOffsetRestorer(env.Gpu)], env.Log);
        Assert.True(restore.RestoreAll().Success);
        Assert.Equal((10, 40), (env.Gpu.NvmlCoreOffset, env.Gpu.NvmlMemoryOffset));
        Assert.Empty(env.Journal.Snapshot());
    }

    [Theory]
    [InlineData(@"C:\Old\Kalibr.exe --apply-gpu", false)]
    [InlineData(@"C:\Kalibr\Kalibr.exe --other", false)]
    [InlineData(@"C:\Kalibr\Kalibr.exe --apply-gpu", true)]
    public void ExistingWrongOrDisabledTask_IsNotTreatedAsReadyAndIsNeverOverwritten(string command, bool disabled)
    {
        using var env = new Env();
        env.Tasks.Tasks[GpuService.TaskPath] = command;
        env.Tasks.Disabled = disabled;
        var values = new GpuOcValues { Extended = true, CoreOffset = 75, ApplyAtLogon = true };
        Assert.Contains(env.Service.Preview(values, false), c => !c.IsOk);
        Assert.False(Assert.Single(env.Service.Apply(values, false)).Ok);
        Assert.Null(env.State.Current.Gpu);
        Assert.Empty(env.Gpu.Calls);
        Assert.Equal(command, env.Tasks.Tasks[GpuService.TaskPath]);
        Assert.Empty(env.Journal.Snapshot());
    }

    [Fact]
    public void ReplacedTask_IsNotDeletedByRollback()
    {
        using var env = new Env();
        env.Service.Apply(new GpuOcValues { Extended = true, ApplyAtLogon = true }, false);
        env.Tasks.Tasks[GpuService.TaskPath] = "changed";
        Assert.False(env.Rollback.RestoreAll().Success);
        Assert.Equal("changed", env.Tasks.Tasks[GpuService.TaskPath]);
        Assert.Equal(LogonTaskChange.KindName, Assert.Single(env.Journal.Snapshot()).Kind);
    }

    [Fact]
    public void LogonHonorsOptOutAndChangedPowerLimits()
    {
        using var env = new Env();
        env.Gpu.PowerInfo = new PowerLimitInfo(100, 180, 140, 140);
        var values = new GpuOcValues { PowerLimitW = 220, Extended = true, CoreOffset = 75 };
        env.State.Update(s => s.Gpu = values);
        Assert.Empty(env.Service.ApplySavedAtLogon());
        Assert.Empty(env.Gpu.Calls);
        env.State.Update(s => s.Gpu = values with { ApplyAtLogon = true });
        Assert.All(env.Service.ApplySavedAtLogon(), l => Assert.True(l.Ok));
        Assert.Equal(180, env.Gpu.PowerW);
    }

    [Fact]
    public void Rollback_DriverIgnoringOffsets_LeavesTheRecordForRetry()
    {
        using var env = new Env();
        env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175 }, false);
        env.Gpu.IgnoreWrites = true;
        Assert.False(env.Rollback.RestoreAll().Success);
        Assert.Equal("100", Assert.Single(env.Journal.Snapshot()).Data["core"]);
        env.Gpu.IgnoreWrites = false;
        Assert.True(env.Rollback.RestoreAll().Success);
        Assert.Equal((100, 300), (env.Gpu.PstateCore, env.Gpu.PstateMemory));
        Assert.Empty(env.Journal.Snapshot());
    }

    [Fact]
    public void Driver_ignoring_value_is_reported()
    {
        using var env = new Env();
        env.Gpu.IgnoreWrites = true;
        IReadOnlyList<GpuReportLine> report = env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175 }, includeFans: false);

        GpuReportLine line = Assert.Single(report);
        Assert.False(line.Ok);
        Assert.Contains("не применил", line.Text);
        Assert.Null(env.State.Current.Gpu);
    }

    [Fact]
    public void Out_of_range_values_are_not_applied()
    {
        using var env = new Env();
        Assert.Throws<ArgumentException>(() => env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 5000 }, includeFans: false));
        Assert.Empty(env.Gpu.Calls);
        Assert.Equal(0, env.Journal.Count);
    }

    [Fact]
    public void Preview_changes_nothing()
    {
        using var env = new Env();
        var results = env.Service.Preview(new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175, FanManual = true, FanPercent = 50, ApplyAtLogon = true }, includeFans: true);

        Assert.Equal(3, results.Count);
        Assert.Empty(env.Gpu.Calls);
        Assert.Empty(env.Tasks.Tasks);
        Assert.Equal(0, env.Journal.Count);
        Assert.Contains(results, r => r.Current == "ядро +100 МГц, память +300 МГц" && r.Target == "ядро +75 МГц, память +175 МГц");
    }

    [Fact]
    public void Reset_sets_driver_defaults_and_removes_logon_task()
    {
        using var env = new Env();
        env.Gpu.PowerInfo = new PowerLimitInfo(100, 220, 170, 170);
        env.Gpu.PowerW = 170;
        env.Service.Apply(new GpuOcValues { PowerLimitW = 220, Extended = true, CoreOffset = 75, MemoryOffset = 175, FanManual = true, FanPercent = 70, ApplyAtLogon = true }, includeFans: true);

        IReadOnlyList<GpuReportLine> report = env.Service.Reset();

        Assert.All(report, l => Assert.True(l.Ok, l.Text));
        Assert.Equal(170, env.Gpu.PowerW);
        Assert.Equal((0, 0), (env.Gpu.PstateCore, env.Gpu.PstateMemory));
        Assert.Null(env.Gpu.ManualFanPercent);
        Assert.Empty(env.Tasks.Tasks);
        Assert.False(env.State.Current.Gpu!.ApplyAtLogon);

        // Исходные значения (до программы) остаются в журнале: «Откатить всё» вернёт +100/+300 и 170 Вт.
        Assert.Equal("100", env.Journal.Find(GpuOffsetChange.KindName, GpuOffsetChange.Pstates)!.Data["core"]);
    }

    [Fact]
    public void Logon_run_applies_saved_clocks_but_not_manual_fans()
    {
        using var env = new Env();
        env.State.Update(s => s.Gpu = new GpuOcValues { Extended = true, CoreOffset = 75, MemoryOffset = 175, FanManual = true, FanPercent = 80, ApplyAtLogon = true });

        env.Service.ApplySavedAtLogon();

        Assert.Equal((75, 175), (env.Gpu.PstateCore, env.Gpu.PstateMemory));
        Assert.Null(env.Gpu.ManualFanPercent);
        Assert.DoesNotContain(env.Gpu.Calls, c => c.StartsWith("fans", StringComparison.Ordinal));
        Assert.Contains(env.Log.Actions, a => a.Contains("при входе", StringComparison.Ordinal));
    }

    [Fact]
    public void Logon_run_without_saved_values_changes_nothing()
    {
        using var env = new Env();
        Assert.Empty(env.Service.ApplySavedAtLogon());
        Assert.Empty(env.Gpu.Calls);
        Assert.Empty(env.Log.Actions);
        Assert.Equal(0, env.Journal.Count);
    }

    [Fact]
    public void Fans_return_to_auto_and_state_is_saved()
    {
        using var env = new Env();
        env.Service.Apply(new GpuOcValues { Extended = true, CoreOffset = 100, MemoryOffset = 300, FanManual = true, FanPercent = 40 }, includeFans: true);

        env.Service.ReturnFansToAuto("температура 85 °C");

        Assert.Null(env.Gpu.ManualFanPercent);
        Assert.False(env.State.Current.Gpu!.FanManual);
        Assert.Contains(env.Log.Actions, a => a.Contains("85 °C", StringComparison.Ordinal));
    }
}
