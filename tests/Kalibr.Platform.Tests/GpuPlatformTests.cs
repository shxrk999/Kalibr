using Kalibr.Core.Gpu;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;
using Kalibr.Platform.Gpu;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Видеокарта на этом ПК: только чтение датчиков и пределов, без записи.</summary>
public class GpuPlatformTests
{
    private readonly ITestOutputHelper output;

    public GpuPlatformTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    public void Detects_main_gpu()
    {
        GpuDescriptor? gpu = GpuDetector.Detect();
        Assert.NotNull(gpu);
        output.WriteLine($"{gpu!.Name} [{gpu.Vendor}] {gpu.PnpDeviceId} ноутбук: {gpu.IsLaptop}");
    }

    [Fact]
    public void Nvidia_sensors_and_limits_are_read()
    {
        GpuDescriptor? gpu = GpuDetector.Detect();
        if (gpu?.Vendor != GpuVendor.Nvidia)
        {
            return;
        }

        var nvidia = new NvidiaGpu();
        Assert.True(nvidia.IsAvailable);
        output.WriteLine("NVML: " + nvidia.Name);

        GpuSample s = nvidia.Read();
        output.WriteLine($"t={s.TemperatureC} °C, нагрузка={s.LoadPercent} %, ядро={s.CoreMHz}, память={s.MemoryMHz}, мощность={s.PowerW}, вентилятор={s.FanPercent} %, видеопамять={s.VramUsedMb:0}/{s.VramTotalMb:0} МБ");
        Assert.InRange(s.TemperatureC ?? -1, 1, 110);
        Assert.NotNull(s.CoreMHz);
        Assert.NotNull(s.VramTotalMb);

        GpuControlInfo info = nvidia.ReadInfo();
        output.WriteLine($"мощность: {info.Power}; фиксирован: {info.Power?.IsFixed}");
        output.WriteLine($"NVML смещения: ядро {info.NvmlCore} ({info.NvmlCoreOffset}), память {info.NvmlMemory} ({info.NvmlMemoryOffset})");
        output.WriteLine($"Pstates20: {info.Pstates}; запись: {info.CanWritePstates}");
        output.WriteLine($"вентиляторы: {info.Fans}; штатная память: {info.StockMemoryMHz}");
        Assert.Null(nvidia.ManualFanPercent);

        if (info.Pstates is PstateClocks p)
        {
            Assert.True(p.Core.Contains(p.CoreOffset));
            Assert.True(p.Memory == null || p.Memory.Contains(p.MemoryOffset));
        }

        GpuOcValues rec = GpuRules.Recommended(GpuCatalog.Classify(gpu.Name), gpu.IsLaptop, info, new GpuOcValues());
        output.WriteLine($"рекомендовано: {rec}");
        Assert.Empty(GpuRules.Validate(rec, info));
    }

    [Fact]
    public void Windows_counters_read_the_same_adapter()
    {
        GpuDescriptor? gpu = GpuDetector.Detect();
        if (gpu == null)
        {
            return;
        }

        using WindowsGpuCounters? counters = WindowsGpuCounters.Open(gpu.PnpDeviceId);
        Assert.NotNull(counters);
        Thread.Sleep(1100);
        GpuSample s = counters!.Read();
        output.WriteLine($"счётчики Windows: нагрузка={s.LoadPercent:0.0} %, видеопамять={s.VramUsedMb:0}/{s.VramTotalMb:0} МБ");
        Assert.InRange(s.LoadPercent ?? -1, 0, 100);
        Assert.True(s.VramUsedMb > 0);
        Assert.True(s.VramTotalMb > 0);
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void FanFailureAttemptsToResetEveryFanAndKeepsTrackUntilRecovery()
    {
        var fans = new FanControl();
        var reset = new List<uint>();
        static void Set(uint i)
        {
            if (i == 1) throw new InvalidOperationException("Не отвечает второй вентилятор");
        }
        Assert.Throws<InvalidOperationException>(() => fans.SetManual(3, 60, Set, reset.Add));
        Assert.Equal(new uint[] { 0, 1, 2 }, reset);
        Assert.Null(fans.ManualPercent);
        reset.Clear();
        Assert.Throws<InvalidOperationException>(() => fans.SetManual(3, 60, Set, i => { reset.Add(i); Set(i); }));
        Assert.Equal(new uint[] { 0, 1, 2 }, reset);
        Assert.Equal(60, fans.ManualPercent);
        fans.Reset(3, reset.Add);
        Assert.Null(fans.ManualPercent);
    }

    [Fact]
    public void Gpu_logon_task_is_not_created_by_reading()
    {
        var tasks = new Kalibr.Platform.SystemImpl.WindowsScheduledTasks();
        bool existed = tasks.Exists(GpuService.TaskPath);
        var log = new NullLog();
        var journal = new RollbackJournal(Path.Combine(Path.GetTempPath(), $"kalibr-read-{Guid.NewGuid():N}.json"), log);
        var service = new GpuService(new NvidiaGpu(), tasks, journal, new RollbackService(journal, Array.Empty<IRestorer>(), log),
            log, new AppStateStore(null), "Kalibr.exe", string.Empty);

        Assert.Equal(existed, service.LogonTaskExists);
        Assert.Equal(existed ? LogonTaskStatus.Different : LogonTaskStatus.Missing, service.LogonStatus);
        Assert.Equal(existed, tasks.Exists(GpuService.TaskPath));
        Assert.Empty(journal.Snapshot());
    }
}
