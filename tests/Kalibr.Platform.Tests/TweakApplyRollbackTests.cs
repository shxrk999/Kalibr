using Kalibr.Core.Analysis;
using Kalibr.Core.Changes;
using Kalibr.Core.Hardware;
using Kalibr.Core.Model;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;
using Kalibr.Core.SystemApi;
using Kalibr.Core.Tweaks;
using Kalibr.Platform.Hardware;
using Kalibr.Platform.Nvidia;
using Kalibr.Platform.Registry;
using Kalibr.Platform.Services;
using Kalibr.Platform.SystemImpl;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>
/// Каждый пункт «Оптимизации» применяется к настоящим данным этого ПК, показывает «Применено» и откатывается
/// к исходному значению. Записи идут в память или во временный раздел HKCU. Рабочие настройки Windows не меняются.
/// </summary>
public sealed class TweakApplyRollbackTests : IDisposable
{
    private static readonly Lazy<HardwareSnapshot> Snapshot = new(() => new HardwareCollector(new WindowsRegistry()).Collect());
    private static readonly Lazy<NvidiaDrs> RealNvidia = new(() => new NvidiaDrs());

    private readonly ITestOutputHelper output;
    private readonly string journalPath = Path.Combine(Path.GetTempPath(), "kalibr-tweaks-" + Guid.NewGuid().ToString("N") + ".json");

    public TweakApplyRollbackTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    public static TheoryData<string> TweakIds()
    {
        var data = new TheoryData<string>();
        foreach (Tweak t in TweakCatalog.All)
        {
            data.Add(t.Id);
        }

        return data;
    }

    public void Dispose()
    {
        foreach (string recovered in Directory.EnumerateFiles(Path.GetDirectoryName(journalPath)!, Path.GetFileName(journalPath) + ".corrupt-*"))
        {
            File.Delete(recovered);
        }
        foreach (string f in new[] { journalPath, journalPath + ".bak", journalPath + ".tmp", journalPath + ".bak.tmp" })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }
    }

    private sealed class Env
    {
        public required OverlayRegistry Registry { get; init; }

        public required OverlayServices Services { get; init; }

        public required OverlayTasks Tasks { get; init; }

        public required OverlayEventLogs Logs { get; init; }

        public required OverlayPower Power { get; init; }

        public required OverlaySpi Spi { get; init; }

        public required OverlayNvidia Nvidia { get; init; }

        public required FakeDisplays Displays { get; init; }

        public required FakeReservedStorage Storage { get; init; }

        public required FakeTaskbar Taskbar { get; init; }

        public required TweakContext Context { get; init; }

        public required TweakRunner Runner { get; init; }

        public required RollbackJournal Journal { get; init; }

        public required IRestorer[] Restorers { get; init; }
    }

    private sealed class TestMemoryCompression : IMemoryCompression
    {
        private bool enabled = true;
        public bool? GetEnabled() => enabled;
        public void SetEnabled(bool value) => enabled = value;
    }

    private sealed class TestScaling : IGpuScaling
    {
        private GpuScalingState current = new(7, 1);
        public GpuScalingState Read() => current;
        public void Set(uint displayId, uint mode) => current = new(displayId, mode);
    }

    private Env Create(HardwareSnapshot? snapshot = null)
    {
        var registry = new OverlayRegistry(new WindowsRegistry());
        var services = new OverlayServices(new WindowsServiceManager());
        var tasks = new OverlayTasks(new WindowsScheduledTasks());
        var logs = new OverlayEventLogs(new WindowsEventLogs());
        var power = new OverlayPower(new WindowsPowerSchemes());
        var spi = new OverlaySpi(new WindowsSystemParameters());
        var nvidia = new OverlayNvidia(RealNvidia.Value);

        // Один монитор искусственно ниже максимума, чтобы проверить смену частоты и её откат.
        var displays = new FakeDisplays(new WindowsDisplayModes().List().Select(d => d with { CurrentHz = Math.Min(d.CurrentHz, 60), MaxHz = Math.Max(d.MaxHz, 75) }));
        var storage = new FakeReservedStorage();
        var taskbar = new FakeTaskbar();
        var compression = new TestMemoryCompression();
        var scaling = new TestScaling();
        var log = new NullLog();
        var journal = new RollbackJournal(journalPath, log);
        IRestorer[] restorers =
        {
            new RegistryRestorer(registry), new Core.Services.ServiceRestorer(services), new TaskRestorer(tasks), new EventLogRestorer(logs),
            new PowerSchemeRestorer(power), new PowerSchemeRestorer(power, restoreActive: false), new PowerValueRestorer(power),
            new SpiRestorer(spi, SpiFlagChange.KindName), new SpiRestorer(spi, SpiAnimationChange.KindName),
            new WallpaperRestorer(spi), new NvidiaRestorer(nvidia), new MonitorRefreshRestorer(displays), new ReservedStorageRestorer(storage), new TaskbarRestorer(taskbar),
            new MemoryCompressionRestorer(compression), new GpuScalingRestorer(scaling),
        };
        var runner = new TweakRunner(journal, new RollbackService(journal, restorers, log), new AppStateStore(null), log);
        var ctx = new TweakContext
        {
            Registry = registry,
            Services = services,
            Tasks = tasks,
            EventLogs = logs,
            Power = power,
            Spi = spi,
            Nvidia = nvidia,
            Displays = displays,
            ReservedStorage = storage,
            Taskbar = taskbar,
            Network = new WindowsNetworkAdapters(),
            Shell = new NoShell(),
            MemoryCompression = compression,
            GpuScaling = scaling,
            Snapshot = snapshot ?? Snapshot.Value,
            WindowsBuild = Snapshot.Value.Os.Build,
            TotalMemoryBytes = Snapshot.Value.TotalMemoryBytes,
            SystemDriveFreeBytes = Snapshot.Value.SystemDriveFreeBytes,
        };

        return new Env
        {
            Registry = registry, Services = services, Tasks = tasks, Logs = logs, Power = power, Spi = spi, Nvidia = nvidia,
            Displays = displays, Storage = storage, Taskbar = taskbar, Context = ctx, Runner = runner, Journal = journal, Restorers = restorers,
        };
    }

    [Theory]
    [MemberData(nameof(TweakIds))]
    public void ApplyShowsApplied_RollbackRestoresOriginal(string id)
    {
        Env env = Create();
        Tweak tweak = TweakCatalog.Find(id)!;
        TweakState before = env.Runner.Evaluate(tweak, env.Context);
        output.WriteLine($"{tweak.Title}: до — {Labels.Of(before.Status)} {before.Reason}");
        if (before.Status == TweakStatus.Unsupported)
        {
            return;
        }

        TweakResult result = env.Runner.Apply(tweak, env.Context, CancellationToken.None);
        foreach (ChangeResult r in result.Changes.Where(r => r.Outcome is ChangeOutcome.Failed))
        {
            output.WriteLine($"  ОШИБКА {r.Change.Title}: {r.Message}");
        }

        Assert.DoesNotContain(result.Changes, r => r.Outcome == ChangeOutcome.Failed);
        int applied = result.Changes.Count(r => r.Outcome == ChangeOutcome.Applied);
        output.WriteLine($"  применено изменений: {applied}, уже было: {result.Changes.Count(r => r.Outcome == ChangeOutcome.AlreadyApplied)}");

        TweakState after = env.Runner.Evaluate(tweak, env.Context);
        Assert.Equal(TweakStatus.Applied, after.Status);

        // Повторное применение не перезаписывает исходные значения в журнале.
        int journalCount = env.Journal.Count;
        env.Runner.Apply(tweak, env.Context, CancellationToken.None);
        Assert.Equal(journalCount, env.Journal.Count);

        RestoreReport report = env.Runner.Restore(tweak, env.Context);
        Assert.True(report.Success, string.Join("; ", report.Failures.Select(f => f.Entry.Title + ": " + f.Message)));
        Assert.Equal(0, env.Journal.Count);
        AssertOriginal(env);
        if (applied > 0)
        {
            Assert.Equal(before.Status, env.Runner.Evaluate(tweak, env.Context).Status);
        }
    }

    [Fact]
    public void EveryAvailableTweakCanBeUndoneAfterRestartAndLossOfTheMainJournal()
    {
        int exercised = 0;
        foreach (Tweak tweak in TweakCatalog.All)
        {
            bool balanced = tweak is BalancedPowerPlanTweak;
            var pc = Snapshot.Value with
            {
                IsLaptop = false,
                Cpu = new CpuInfo { Manufacturer = balanced ? "AuthenticAMD" : "GenuineIntel" },
            };
            Env env = Create(pc);
            TweakContext ctx = env.Context;
            if (tweak is UnlockUltimatePowerPlanTweak)
            {
                env.Power.SetActive(PowerGuids.Balanced);
                env.Power.Delete(PowerGuids.Ultimate);
            }
            else if (tweak is PowerPlanTweak or BalancedPowerPlanTweak)
            {
                env.Power.SetActive(balanced ? PowerGuids.HighPerformance : PowerGuids.Balanced);
            }
            var status = env.Runner.Evaluate(tweak, ctx);
            if (status.Status == TweakStatus.Unsupported)
            {
                output.WriteLine($"Недоступно на этом оборудовании — {tweak.Id}, {status.Reason}");
                continue;
            }
            // Даже по уже настроенному пункту нужно проверить реальную запись в тестовый слой.
            if (status.Status == TweakStatus.Applied)
            {
                var candidates = tweak.Changes(ctx).ToList();
                if (candidates.OfType<RegistryValueChange>().FirstOrDefault() is { } reg)
                {
                    var value = reg.Value.Data is int n ? RegValue.Dword(n ^ 1)
                        : RegValue.Str(tweak is WindowedGamesTweak ? "SwapEffectUpgradeEnable=0;" : "1");
                    env.Registry.SetValue(reg.KeyPath, reg.Name, value);
                }
                else if (candidates.OfType<NvidiaSettingChange>().FirstOrDefault() is { } nv)
                {
                    env.Nvidia.Set(nv.SettingId, env.Nvidia.Get(nv.SettingId)!.Value ^ 1);
                }
            }
            Assert.Equal(TweakStatus.NotApplied, env.Runner.Evaluate(tweak, ctx).Status);
            // Снимок до первого изменения. Несколько параметров могут создать один общий раздел реестра.
            var baseline = tweak.Changes(ctx).Where(c => c.IsAvailable()).Select(c => c.Capture()).ToList();
            var result = env.Runner.Apply(tweak, ctx, CancellationToken.None);
            Assert.True(result.Ok, tweak.Id);
            var writes = result.Changes.Where(c => c.Outcome == ChangeOutcome.Applied).ToList();
            Assert.NotEmpty(writes);
            Assert.Equal(TweakStatus.Applied, env.Runner.Evaluate(tweak, ctx).Status);
            var originals = env.Journal.ForOwner(tweak.Id);
            Assert.NotEmpty(originals);
            File.WriteAllText(journalPath, "{");
            var log = new NullLog();
            var reopened = new RollbackJournal(journalPath, log);
            var restore = new RollbackService(reopened, env.Restorers, log);
            var runner = new TweakRunner(reopened, restore, new AppStateStore(null), log);
            var report = runner.Restore(tweak, ctx, originals);
            Assert.True(report.Success, tweak.Id);
            Assert.Equal(0, reopened.Count);
            foreach (var write in writes)
            {
                var before = baseline.First(e => e.Matches(write.Change.Kind, write.Change.Target));
                var after = write.Change.Capture();
                Assert.Equal(before.Data.OrderBy(p => p.Key), after.Data.OrderBy(p => p.Key));
            }
            Assert.Equal(TweakStatus.NotApplied, runner.Evaluate(tweak, ctx).Status);
            output.WriteLine($"Проверен откат {tweak.Id} — записей {report.Restored}");
            exercised++;
        }
        Assert.True(exercised > 0);
        output.WriteLine($"Проверено {exercised} из {TweakCatalog.All.Count}");
    }

    [Fact]
    public void AmdSelectsBalancedWithoutCreatingASchemeAndRestoresPreviousPlan()
    {
        var amd = Snapshot.Value with { Cpu = new CpuInfo { Manufacturer = "AuthenticAMD", Name = "AMD Ryzen 9 7950X3D" }, IsLaptop = false };
        Env env = Create(amd);
        var balanced = new BalancedPowerPlanTweak();
        env.Power.SetActive(PowerGuids.HighPerformance);
        Assert.True(balanced.IsRecommended(env.Context));
        Assert.Equal(TweakStatus.Unsupported, env.Runner.Evaluate(new PowerPlanTweak(), env.Context).Status);
        Assert.True(env.Runner.Apply(balanced, env.Context, default).Ok);
        Assert.Equal(PowerGuids.Balanced, env.Power.GetActive());
        Assert.Empty(env.Power.Created);
        Assert.True(env.Runner.Restore(balanced, env.Context).Success);
        Assert.Equal(PowerGuids.HighPerformance, env.Power.GetActive());
    }

    [Fact]
    public void IntelLaptopDoesNotPreselectUltimate()
    {
        var laptop = Snapshot.Value with { Cpu = new CpuInfo { Manufacturer = "GenuineIntel" }, IsLaptop = true };
        Env env = Create(laptop);
        Assert.False(new PowerPlanTweak().IsRecommended(env.Context));
        Assert.False(new BalancedPowerPlanTweak().IsRecommended(env.Context));
    }

    [Fact]
    public void MissingUltimateIsSharedAcrossUnlockAndIntelAndRolledBackByLastOwner()
    {
        Env env = Create();
        Guid scheme = PowerGuids.Ultimate;
        env.Power.SetActive(PowerGuids.Balanced);
        env.Power.Delete(scheme);
        var unlock = new UnlockUltimatePowerPlanTweak();
        var intel = new PowerPlanTweak();
        Assert.True(env.Runner.Apply(unlock, env.Context, default).Ok);
        Assert.Equal(PowerGuids.Balanced, env.Power.GetActive());
        Assert.Equal(scheme, Assert.Single(env.Power.Created));
        foreach (bool ac in new[] { true, false })
        {
            env.Power.Write(scheme, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, ac, 1);
            env.Power.Write(scheme, PowerGuids.SubUsb, PowerGuids.UsbLinkPower, ac, 2);
        }
        Assert.True(env.Runner.Apply(intel, env.Context, default).Ok);
        Assert.Equal(scheme, env.Power.GetActive());
        Assert.True(env.Runner.Restore(unlock, env.Context).Success);
        Assert.True(env.Power.Exists(scheme));
        foreach (bool ac in new[] { true, false })
        {
            Assert.Equal(0u, env.Power.Read(scheme, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, ac));
            Assert.Equal(0u, env.Power.Read(scheme, PowerGuids.SubUsb, PowerGuids.UsbLinkPower, ac));
        }
        Assert.True(env.Runner.Restore(intel, env.Context).Success);
        Assert.Equal(PowerGuids.Balanced, env.Power.GetActive());
        Assert.False(env.Power.Exists(scheme));
    }

    [Fact]
    public void PowerValueReadbackRetainsUndoUntilWindowsConfirmsRestoration()
    {
        Env env = Create();
        Guid scheme = env.Power.GetActive();
        env.Power.Write(scheme, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, true, 1);
        var change = new PowerValueChange(env.Power, scheme, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, true, 0, "USB");
        var log = new NullLog();
        var executor = new ChangeExecutor(ExecutionMode.Live, env.Journal, log);
        var rollback = new RollbackService(env.Journal, env.Restorers, log);
        env.Power.IgnoreValueWrites = true;
        Assert.Equal(ChangeOutcome.Failed, executor.Execute(change, "usb").Outcome);
        Assert.Empty(env.Journal.Snapshot());
        env.Power.IgnoreValueWrites = false;
        Assert.Equal(ChangeOutcome.Applied, executor.Execute(change, "usb").Outcome);
        env.Power.IgnoreValueWrites = true;
        Assert.False(rollback.RestoreOwner("usb").Success);
        Assert.Single(env.Journal.Snapshot());
        env.Power.IgnoreValueWrites = false;
        Assert.True(rollback.RestoreOwner("usb").Success);
        Assert.Equal(1u, env.Power.Read(scheme, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, true));
        Assert.Empty(env.Journal.Snapshot());
    }

    [Fact]
    public void MissingUltimateTemplateStopsBeforeUsbAndKeepsActiveScheme()
    {
        Env env = Create();
        env.Power.SetActive(PowerGuids.Balanced);
        env.Power.Delete(PowerGuids.Ultimate);
        env.Power.CanRestoreDefault = false;
        var result = env.Runner.Apply(new PowerPlanTweak(), env.Context, default);
        Assert.Equal(ChangeOutcome.Failed, Assert.Single(result.Changes).Outcome);
        Assert.Equal(PowerGuids.Balanced, env.Power.GetActive());
        Assert.Empty(env.Power.Created);
        Assert.Empty(env.Registry.Overrides);
        Assert.Equal(0, env.Journal.Count);
    }

    [Fact]
    public void ApplyEverything_RollbackAll_RestoresEverything()
    {
        Env env = Create();
        var applied = new List<Tweak>();
        foreach (Tweak tweak in TweakCatalog.All)
        {
            if (env.Runner.Evaluate(tweak, env.Context).Status == TweakStatus.Unsupported)
            {
                continue;
            }

            TweakResult result = env.Runner.Apply(tweak, env.Context, CancellationToken.None);
            Assert.DoesNotContain(result.Changes, r => r.Outcome == ChangeOutcome.Failed);
            applied.Add(tweak);
        }

        foreach (Tweak tweak in applied)
        {
            Assert.Equal(TweakStatus.Applied, env.Runner.Evaluate(tweak, env.Context).Status);
        }

        output.WriteLine($"Изменено значений реестра: {env.Registry.Overrides.Count}, записей в журнале: {env.Journal.Count}");
        RestoreReport report = env.Runner.RestoreAll(applied, env.Context);
        Assert.True(report.Success, string.Join("; ", report.Failures.Select(f => f.Entry.Title + ": " + f.Message)));
        Assert.Equal(0, env.Journal.Count);
        AssertOriginal(env);
    }

    private static void AssertOriginal(Env env)
    {
        foreach ((string id, RegValue? now) in env.Registry.Overrides)
        {
            (string key, string name) = RegPath.ParseValueTarget(id);
            RegValue? original = env.Registry.RealValue(key, name);
            Assert.True(original == null ? now == null : original.ValueEquals(now), $"{id}: было {original}, стало {now}");
        }

        Assert.Empty(env.Registry.CreatedKeys);
        foreach ((string name, Core.Services.ServiceState? initial) in env.Services.Initial)
        {
            Assert.Equal(initial, env.Services.Get(name));
        }

        foreach ((string key, bool? initial, bool? now) in env.Tasks.Flags.Diff().Concat(env.Logs.Flags.Diff()))
        {
            Assert.True(initial == now, $"{key}: было {initial}, стало {now}");
        }

        foreach ((uint key, bool? initial, bool? now) in env.Spi.Flags.Diff())
        {
            Assert.True(initial == now, $"SPI 0x{key:X}: было {initial}, стало {now}");
        }

        Assert.Equal(env.Spi.InitialWallpaper, env.Spi.GetWallpaper());
        Assert.Equal(env.Power.InitialActive, env.Power.GetActive());
        Assert.Empty(env.Power.Created);
        foreach ((uint id, NvSetting? initial) in env.Nvidia.Initial)
        {
            Assert.Equal(initial, env.Nvidia.Now(id));
        }

        Assert.Equal(env.Displays.Initial, env.Displays.List());
        Assert.True(env.Context.MemoryCompression!.GetEnabled());
        Assert.Equal(new GpuScalingState(7, 1), env.Context.GpuScaling!.Read());
        Assert.True(env.Storage.Enabled);
        Assert.Equal(3, env.Taskbar.Pinned().Count);
    }

    [Fact]
    public void CatalogRegistryWritesRoundTripInIsolatedWindowsKeys()
    {
        Env env = Create();
        using var sandbox = new RedirectedRegistry();
        var log = new NullLog();
        var executor = new ChangeExecutor(ExecutionMode.Live, env.Journal, log);
        int total = 0;
        foreach (Tweak tweak in TweakCatalog.All)
        {
            var changes = tweak.Changes(env.Context).OfType<RegistryValueChange>()
                .DistinctBy(r => r.Target, StringComparer.OrdinalIgnoreCase)
                .Select(r => new RegistryValueChange(sandbox, r.KeyPath, r.Name, r.Value, r.Title)).ToList();
            if (changes.Count == 0) continue;

            foreach (RegistryValueChange change in changes)
            {
                // Только временный раздел HKCU. Для уже применённых параметров проверяем создание с нуля.
                var existing = env.Registry.GetValue(change.KeyPath, change.Name);
                if (existing != null && !change.Value.ValueEquals(existing))
                {
                    sandbox.SetValue(change.KeyPath, change.Name, existing);
                }
                else
                {
                    sandbox.DeleteValue(change.KeyPath, change.Name);
                }
            }
            var original = changes.Select(c => c.Capture()).ToArray();
            var result = executor.ExecuteAll(changes, tweak.Id);
            Assert.All(result, r => Assert.Equal(ChangeOutcome.Applied, r.Outcome));
            Assert.All(changes, c => Assert.True(c.IsApplied(), c.Title));
            var reopened = new RollbackJournal(journalPath, log);
            var restored = new RollbackService(reopened, [new RegistryRestorer(sandbox)], log).RestoreOwner(tweak.Id);
            Assert.True(restored.Success, tweak.Id);
            Assert.Equal(changes.Count, restored.Restored);
            Assert.Empty(reopened.Snapshot());
            for (int i = 0; i < changes.Count; i++)
            {
                Assert.Equal(original[i].Data.OrderBy(p => p.Key), changes[i].Capture().Data.OrderBy(p => p.Key));
            }
            output.WriteLine($"{tweak.Id} — {restored.Restored}");
            total += restored.Restored;
        }
        Assert.True(total > 0);
        output.WriteLine($"Проверено значений реестра — {total}");
    }

    [Fact]
    public void NoCatalogChange_IsBlockedBySafetyRules()
    {
        Env env = Create();
        foreach (Tweak tweak in TweakCatalog.All)
        {
            foreach (IChange change in tweak.Changes(env.Context))
            {
                Kalibr.Core.Safety.SafetyGuard.Ensure(change);
                Assert.DoesNotContain("NOC_GLOBAL_SETTING_TOASTS_ENABLED", change.Target, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"\webcam", change.Target, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"\microphone", change.Target, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Win32PrioritySeparation", change.Target, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
