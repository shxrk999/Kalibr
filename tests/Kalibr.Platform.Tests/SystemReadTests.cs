using Kalibr.Core.Changes;
using Kalibr.Core.SystemApi;
using Kalibr.Core.Tweaks;
using Kalibr.Platform.Nvidia;
using Kalibr.Platform.SystemImpl;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Чтение настоящих системных параметров этого ПК (ничего не меняет).</summary>
public class SystemReadTests
{
    private readonly ITestOutputHelper output;

    public SystemReadTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    public void Nvidia_ReadsSettingsAndNames()
    {
        var drs = new NvidiaDrs();
        output.WriteLine($"NVAPI доступен: {drs.IsAvailable}");
        if (!drs.IsAvailable)
        {
            return;
        }

        foreach (uint id in new[] { NvidiaTweak.PreferredPstate, NvidiaTweak.CudaForceP2, NvidiaTweak.PrerenderLimit })
        {
            NvSetting? s = drs.Get(id);
            output.WriteLine($"0x{id:X8} «{drs.GetName(id)}» = {s?.Value.ToString() ?? "не задано"} (по умолчанию: {s?.IsDefault})");
        }

        Assert.Equal("Power management mode", drs.GetName(NvidiaTweak.PreferredPstate));
    }

    [Fact]
    public void Power_ReadsActiveSchemeAndValues()
    {
        var power = new WindowsPowerSchemes();
        Guid active = power.GetActive();
        output.WriteLine($"Активная схема: {active}");
        Assert.True(power.Exists(active));
        Assert.True(power.Exists(PowerGuids.Ultimate) || power.Exists(PowerGuids.HighPerformance));
        Assert.False(power.Exists(Guid.NewGuid()));
        output.WriteLine($"VIDEOIDLE AC = {power.Read(active, PowerGuids.SubVideo, PowerGuids.VideoIdle, true)}");
        output.WriteLine($"USB SS AC = {power.Read(active, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, true)}");
        output.WriteLine($"ASPM AC = {power.Read(active, PowerGuids.SubPciExpress, PowerGuids.Aspm, true)}");
        Assert.NotNull(power.Read(active, PowerGuids.SubSleep, PowerGuids.StandbyIdle, true));
    }

    [Fact]
    public void Spi_ReadsFlags()
    {
        var spi = new WindowsSystemParameters();
        foreach ((string name, uint get) in new[]
        {
            ("UIEffects", SpiCodes.GetUiEffects), ("ClientAreaAnimation", SpiCodes.GetClientAreaAnimation), ("DropShadow", SpiCodes.GetDropShadow),
            ("FontSmoothing", SpiCodes.GetFontSmoothing), ("MenuAnimation", SpiCodes.GetMenuAnimation), ("DragFullWindows", SpiCodes.GetDragFullWindows),
            ("CursorShadow", SpiCodes.GetCursorShadow), ("ListBoxSmoothScrolling", SpiCodes.GetListBoxSmoothScrolling),
        })
        {
            output.WriteLine($"{name} = {spi.GetFlag(get)}");
        }

        output.WriteLine($"MinMaxAnimation = {spi.GetMinMaxAnimation()}");
        output.WriteLine($"Wallpaper = «{spi.GetWallpaper()}»");
    }

    [Fact]
    public void TasksAndLogs_Read()
    {
        var tasks = new WindowsScheduledTasks();
        foreach (string t in BackgroundTweak.Tasks)
        {
            output.WriteLine($"{t}: {tasks.GetEnabled(t)?.ToString() ?? "нет"}");
        }

        Assert.Null(tasks.GetEnabled(@"\Microsoft\Windows\Kalibr\NoSuchTask"));
        var logs = new WindowsEventLogs();
        foreach (string l in BackgroundTweak.EventLogs)
        {
            output.WriteLine($"{l}: {logs.GetEnabled(l)?.ToString() ?? "нет"}");
        }

        Assert.Null(logs.GetEnabled("Kalibr-No-Such-Log/Operational"));
    }
}
