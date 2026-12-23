using Kalibr.Core.Autoruns;
using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Platform.Autoruns;
using Kalibr.Platform.Registry;
using Kalibr.Platform.Services;
using Kalibr.Platform.SystemImpl;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Автозагрузка этого ПК: сбор (только чтение) и отключение/включение каждой записи в памяти.</summary>
public sealed class AutorunTests : IDisposable
{
    private readonly ITestOutputHelper output;
    private readonly string journalPath = Path.Combine(Path.GetTempPath(), "kalibr-autoruns-" + Guid.NewGuid().ToString("N") + ".json");

    public AutorunTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    public void Dispose()
    {
        foreach (string f in new[] { journalPath, journalPath + ".bak", journalPath + ".tmp" })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }
    }

    [Fact]
    public void Scan_ThisPc_HidesProtectedAndHintsServices()
    {
        var warnings = new List<string>();
        IReadOnlyList<AutorunEntry> entries = new AutorunScanner(new WindowsRegistry(), new WindowsServiceManager()).Scan(Array.Empty<string>(), warnings);
        foreach (AutorunEntry e in entries)
        {
            output.WriteLine($"[{e.TypeText}] {(e.IsEnabled ? "вкл" : "откл")} {(e.IsMicrosoft ? "MS " : string.Empty)}{e.Name} | {e.Command} | {e.Hint}");
        }

        Assert.Empty(warnings);
        Assert.DoesNotContain(entries, e => e.ValueName == "SecurityHealth");
        Assert.DoesNotContain(entries, e => e.Key is "WinDefend" or "MDCoreSvc");
        Assert.All(entries.Where(e => e.Kind == AutorunKind.Service && e.Key.Equals("CoworkVMService", StringComparison.OrdinalIgnoreCase)), e => Assert.NotNull(e.Hint));
    }

    [Fact]
    public void EveryEntry_DisableThenEnable_RestoresOriginal()
    {
        var registry = new OverlayRegistry(new WindowsRegistry());
        var services = new OverlayServices(new WindowsServiceManager());
        var tasks = new OverlayTasks(new WindowsScheduledTasks());
        var log = new NullLog();
        var journal = new RollbackJournal(journalPath, log);
        var rollback = new RollbackService(journal, new IRestorer[] { new RegistryRestorer(registry), new Core.Services.ServiceRestorer(services), new TaskRestorer(tasks) }, log);
        var service = new AutorunService(journal, rollback, log, registry, tasks, services);
        IReadOnlyList<AutorunEntry> entries = new AutorunScanner(registry, services).Scan(Array.Empty<string>());
        Assert.NotEmpty(entries);

        foreach (AutorunEntry e in entries)
        {
            bool original = e.IsEnabled;
            AutorunToggleResult first = service.Toggle(e, !original);
            Assert.True(first.Ok, $"{e.Name}: {first.Message}");
            Assert.All(AutorunChanges.For(e, !original, registry, tasks, services), c => Assert.True(c.IsApplied(), $"{e.Name}: {c.Title}"));

            AutorunToggleResult back = service.Toggle(e with { IsEnabled = !original }, original);
            Assert.True(back.Ok, $"{e.Name}: {back.Message}");
            output.WriteLine($"{e.Name}: {first.Message} → {back.Message}");
        }

        Assert.Equal(0, journal.Count);
        foreach ((string id, RegValue? now) in registry.Overrides)
        {
            (string key, string name) = RegPath.ParseValueTarget(id);
            RegValue? real = registry.RealValue(key, name);
            Assert.True(real == null ? now == null : real.ValueEquals(now), $"{id}: было {real}, стало {now}");
        }

        foreach ((string name, Core.Services.ServiceState? initial) in services.Initial)
        {
            Assert.Equal(initial?.Start, services.Get(name)?.Start);
        }

        foreach ((string key, bool? initial, bool? now) in tasks.Flags.Diff())
        {
            Assert.True(initial == now, key);
        }
    }

    [Theory]
    [InlineData(EdgeStartupTarget.Service)]
    [InlineData(EdgeStartupTarget.LogonTask)]
    public void EdgeTaskDefinitionIsValidWithoutRegistration(EdgeStartupTarget target)
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        scheduler.Connect();
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        dynamic definition = WindowsEdgeStartupPolicy.CreateDefinition(scheduler, target, identity.Name);
        Assert.Equal(1, (int)definition.Actions.Count);
        Assert.Equal("PT5M", (string)definition.Triggers[1].Repetition.Interval);
        Assert.False((bool)definition.Settings.Hidden);
        Assert.Equal(WindowsEdgeStartupPolicy.Arguments(target), (string)definition.Actions[1].Arguments);
        Assert.DoesNotContain("Kalibr.exe", (string)definition.XmlText, StringComparison.OrdinalIgnoreCase);
        const int validateOnly = 1;
        scheduler.GetFolder(@"\").RegisterTaskDefinition("Kalibr-Check-" + Guid.NewGuid().ToString("N"),
            definition, validateOnly, identity.Name, null, 2, null);
    }

    [Fact]
    public void DisableRegistryEntry_WritesTaskManagerFormat()
    {
        var registry = new OverlayRegistry(new WindowsRegistry());
        const string approved = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        var change = new StartupApprovedChange(registry, approved, "Kalibr.Test", false, "Проверка", () => new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc));
        change.Apply();
        byte[] value = (byte[])registry.GetValue(approved, "Kalibr.Test")!.Data;
        Assert.Equal(12, value.Length);
        Assert.Equal(0x03, value[0]);
        Assert.Equal(new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc(), BitConverter.ToInt64(value, 4));
        Assert.False(AutorunRules.IsApprovedEnabled(value));
    }
}
