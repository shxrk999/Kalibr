using Kalibr.Core.Stability;
using Kalibr.Platform.Stability;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Проверка стабильности на этом ПК: только чтение журнала и состояния дисков.</summary>
public class StabilityPlatformTests
{
    private readonly ITestOutputHelper output;

    public StabilityPlatformTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    public void Reads_system_log_for_14_days()
    {
        List<StabilityEvent> events = StabilityReader.ReadEvents(StabilityAnalyzer.Days);
        output.WriteLine($"событий: {events.Count}");
        foreach (var g in events.GroupBy(e => $"{e.Provider} {e.Id}"))
        {
            output.WriteLine($"  {g.Key}: {g.Count()}");
        }

        Assert.All(events, e => Assert.True(e.Time >= DateTime.Now.AddDays(-StabilityAnalyzer.Days).AddMinutes(-1)));
        Assert.All(events, e => Assert.Contains(StabilityAnalyzer.Providers, p => p.Equals(e.Provider, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Reads_disk_health()
    {
        IReadOnlyList<DiskHealth> disks = StabilityReader.ReadDisks();
        foreach (DiskHealth d in disks)
        {
            output.WriteLine(d.ToString());
        }

        Assert.NotEmpty(disks);
        Assert.Contains(disks, d => d.Number == 0 && d.SizeBytes > 0);
    }

    [Fact]
    public void Full_check_on_this_pc()
    {
        StabilityReport r = StabilityReader.Check();
        output.WriteLine(StabilityText.Format(r));
        Assert.Empty(r.Warnings);
        Assert.NotEmpty(r.Groups);
        Assert.NotEmpty(r.Disks);
    }
}
