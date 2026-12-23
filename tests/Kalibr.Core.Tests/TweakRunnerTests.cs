using Kalibr.Core.Changes;
using Kalibr.Core.Model;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;
using Kalibr.Core.Tweaks;

namespace Kalibr.Core.Tests;

public class TweakRunnerTests
{
    private const string Protected = @"HKLM\SOFTWARE\Microsoft\Windows Search\Gather\Windows\SystemIndex";

    private sealed class TwoValueTweak : Tweak
    {
        public override string Id => "two";

        public override string Title => "Два параметра";

        public override string Description => string.Empty;

        public override IEnumerable<IChange> Changes(TweakContext ctx)
        {
            yield return Reg(ctx, Protected, "RespectPowerModes", 0, "Закрытый параметр");
            yield return Reg(ctx, @"HKCU\Software\Test", "Open", 1, "Открытый параметр");
        }
    }

    private static TweakContext Context(IRegistry registry) => new()
    {
        Registry = registry,
        Services = new FakeServices(),
        Tasks = null!,
        EventLogs = null!,
        Power = null!,
        Spi = null!,
        Nvidia = null!,
        Displays = null!,
        ReservedStorage = null!,
        Taskbar = null!,
        Network = null!,
        Shell = null!,
    };

    [Fact]
    public void UsbPowerPlanSkipsProtectedPeripheralInstancesAndKeepsTheMouse()
    {
        var registry = new FakeRegistry();
        const string bus = @"HKLM\SYSTEM\CurrentControlSet\Enum\USB\Demo";
        const string setting = "SelectiveSuspendEnabled";
        foreach (string instance in new[] { "Print", "Scan", "Radio", "Mouse", "Unknown" })
        {
            string key = bus + "\\" + instance;
            registry.SetValue(key + @"\Device Parameters", setting, RegValue.Dword(1));
            registry.SetValue(key + @"\Device Parameters\WDF", setting, RegValue.Dword(1));
        }
        registry.SetValue(bus + @"\Print", "ClassGUID", RegValue.Str("{4d36e979-e325-11ce-bfc1-08002be10318}"));
        registry.SetValue(bus + @"\Scan", "Class", RegValue.Str("Image"));
        registry.SetValue(bus + @"\Radio", "Service", RegValue.Str("BTHUSB"));
        registry.SetValue(bus + @"\Mouse", "Class", RegValue.Str("HIDClass"));
        var parameters = new DevicePowerTweak().Changes(Context(registry)).OfType<RegistryValueChange>()
            .Where(change => change.Name == setting).ToList();
        Assert.Equal(2, parameters.Count);
        Assert.All(parameters, p => Assert.StartsWith(bus + @"\Mouse\", p.KeyPath));
    }

    [Fact]
    public void EvaluationDoesNotReportSuccessWhenAllReadsAreDenied()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var runner = new TweakRunner(journal, new RollbackService(journal, [], log), new AppStateStore(null), log);
        var registry = new FakeRegistry { ReadFailure = new UnauthorizedAccessException() };
        var tweak = new TwoValueTweak();
        TweakState state = runner.Evaluate(tweak, Context(registry));
        Assert.Equal(TweakStatus.Unverified, state.Status);
        Assert.Contains("доступ", state.Reason);
        registry.ReadFailure = null;
        Assert.Equal(TweakStatus.NotApplied, runner.Evaluate(tweak, Context(registry)).Status);
        Assert.Equal(0, registry.Writes);
    }

    [Fact]
    public void EvaluationIsolatesReadErrorsButRespectsCancellation()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var runner = new TweakRunner(journal, new RollbackService(journal, [], log), new AppStateStore(null), log);
        var registry = new FakeRegistry { ReadFailure = new IOException("Сбой чтения") };
        var tweak = new TwoValueTweak();
        TweakState state = runner.Evaluate(tweak, Context(registry));
        Assert.Equal(TweakStatus.Unverified, state.Status);
        Assert.Equal("Сбой чтения", state.Reason);
        Assert.Contains(tweak.Title, Assert.Single(log.Errors));
        registry.ReadFailure = new OperationCanceledException();
        Assert.Throws<OperationCanceledException>(() => runner.Evaluate(tweak, Context(registry)));
    }

    [Fact]
    public void FailedApply_IsNotSavedAsAppliedOrAnnouncedAsSuccessful()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var state = new AppStateStore(dir.File("settings.json"));
        var runner = new TweakRunner(journal, new RollbackService(journal, [], log), state, log);
        Directory.CreateDirectory(journal.FilePath + ".tmp");
        var result = runner.Apply(new TwoValueTweak(), Context(new FakeRegistry()), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Empty(state.Current.AppliedTweaks);
        Assert.DoesNotContain(log.Actions, a => a.StartsWith("Применено", StringComparison.Ordinal));
        Assert.NotEmpty(log.Errors);
    }

    [Fact]
    public void ProtectedValue_DoesNotPreventApplied_AndIsRemembered()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var registry = new FakeRegistry();
        registry.DeniedKeys.Add(Protected);
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var state = new AppStateStore(dir.File("settings.json"));
        var runner = new TweakRunner(journal, new RollbackService(journal, new IRestorer[] { new RegistryRestorer(registry) }, log), state, log);
        var tweak = new TwoValueTweak();
        TweakContext ctx = Context(registry);

        Assert.Equal(TweakStatus.NotApplied, runner.Evaluate(tweak, ctx).Status);
        TweakResult result = runner.Apply(tweak, ctx, CancellationToken.None);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(TweakStatus.Applied, runner.Evaluate(tweak, ctx).Status);
        Assert.Contains("two", state.Current.AppliedTweaks);
        Assert.Contains(log.Actions, a => a.StartsWith("Пропущено", StringComparison.Ordinal));

        // Состояние переживает перезапуск программы.
        var reloaded = new AppStateStore(dir.File("settings.json"));
        Assert.Single(reloaded.Current.SkippedFor("two"));

        runner.Restore(tweak, ctx);
        Assert.Empty(state.Current.AppliedTweaks);
        Assert.Null(registry.GetValue(@"HKCU\Software\Test", "Open"));
    }

    [Fact]
    public void Catalog_ContainsPowerOptionsAndUniqueTweakIds()
    {
        string[] ids = TweakCatalog.All.Select(t => t.Id).ToArray();
        Assert.Equal(new[] { "power-plan-unlock", "power-plan", "power-balanced", "power-settings-visible" }, ids.Take(4));
        Assert.Equal("windows-settings", ids[^1]);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(TweakCatalog.All, t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
    }

    [Fact]
    public void WindowsSettings_IsNotPreChecked_AndAccentIsPurple()
    {
        Assert.False(new WindowsSettingsTweak().IsRecommended(Context(new FakeRegistry())));
        Assert.Equal(new byte[] { 0x9A, 0x00, 0x89 }, WindowsSettingsTweak.AccentPalette[12..15]);
    }
}
