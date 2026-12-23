using System.Text.Encodings.Web;
using System.Text.Json;
using Kalibr.Core.Analysis;
using Kalibr.Core.Hardware;
using Kalibr.Platform.Hardware;
using Kalibr.Platform.Registry;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Сбор данных на этом ПК (только чтение).</summary>
public class HardwareCollectorTests
{
    private readonly ITestOutputHelper output;

    public HardwareCollectorTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    public void Collect_ThisPc()
    {
        HardwareSnapshot s = new HardwareCollector(new WindowsRegistry()).Collect();
        output.WriteLine(JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        foreach (AnalysisCard card in AnalysisCards.Build(s))
        {
            output.WriteLine($"[{card.Title}] {card.Value} | {card.Details.Replace('\n', ' ')}");
        }

        foreach (Recommendation r in RecommendationEngine.Build(s, DateTime.Now))
        {
            output.WriteLine($"<{r.Severity}> {r.Title}");
        }

        Assert.All(s.Warnings, warning => Assert.True(
            (s.SystemVolumeEncryption == null && warning.StartsWith("Шифрование диска Windows:", StringComparison.Ordinal)) ||
            (s.DefenderRealtimeOn == null && warning.StartsWith("Защита Defender в реальном времени:", StringComparison.Ordinal)), warning));
        Assert.False(string.IsNullOrEmpty(s.Cpu.Name));
        Assert.True(s.Cpu.Threads > 0);
        Assert.NotEmpty(s.Gpus);
        Assert.True(s.TotalMemoryBytes > 0);
        Assert.NotEmpty(s.Monitors);
        Assert.NotNull(s.SystemDisk);
        Assert.True(s.Os.Build > 0);
    }

    [Theory]
    [InlineData(@"\\?\DISPLAY#TST0001#5&1234abcd&1&UID1000#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DISPLAY\TST0001\5&1234abcd&1&UID1000")]
    [Trait("Category", "Portable")]
    public void MonitorInterfaceName(string iface, string expected)
    {
        Assert.Equal(expected, HardwareCollector.InterfaceToInstance(iface));
    }
}
