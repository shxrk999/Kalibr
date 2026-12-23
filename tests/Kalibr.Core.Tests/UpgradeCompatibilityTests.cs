using Kalibr.Core.Analysis;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;

namespace Kalibr.Core.Tests;

// Образцы из Калибра 0.9.0 на .NET 8. Не генерируем их текущим сериализатором.
public sealed class UpgradeCompatibilityTests
{
    [Fact]
    public void Settings_RetainSelectionsGpuAndUnknownFieldsAfterFirstSave()
    {
        using var dir = new TempDir();
        string file = dir.File("settings.json");
        File.WriteAllText(file, """
            {
              "AppliedTweaks": ["mouse"], "SkippedTargets": {"mouse": ["skip-1"]},
              "LastBuild": "26100.1234", "Example": "Данные",
              "Gpu": {"PowerLimitW": 120.5, "CoreOffset": 15, "MemoryOffset": 0,
                      "Extended": false, "FanManual": false, "FanPercent": 60, "ApplyAtLogon": false}
            }
            """);
        var store = new AppStateStore(file);
        Assert.Null(store.RecoveryMessage);
        store.Update(s => s.LastBuild = "26100.5678");

        AppState loaded = new AppStateStore(file).Current;
        Assert.Equal("26100.5678", loaded.LastBuild);
        Assert.Equal("mouse", Assert.Single(loaded.AppliedTweaks));
        Assert.Contains("skip-1", loaded.SkippedFor("mouse"));
        Assert.Equal("Данные", loaded.AdditionalSettings!["Example"].GetString());
        Assert.NotNull(loaded.Gpu);
        Assert.Equal(120.5, loaded.Gpu.PowerLimitW);
        Assert.Equal(15, loaded.Gpu.CoreOffset);
        Assert.False(loaded.Gpu.ApplyAtLogon);
        Assert.False(loaded.Gpu.FanManual);
    }

    [Fact]
    public void Rollback_RetainsOriginalValuesAndTimeWhenAddingOwner()
    {
        using var dir = new TempDir();
        string file = dir.File("rollback.json");
        File.WriteAllText(file, """
            {"Version": 1, "Entries": [
              {"Kind":"registry", "Target":"Fixture", "Title":"Проверка", "Owners":["mouse"],
               "Data":{"original":"0","absent":null}, "CreatedUtc":"2026-01-01T00:00:00Z"}
            ]}
            """);
        var journal = new RollbackJournal(file, new FakeLog());
        journal.AddOwner("registry", "Fixture", "additional");
        RollbackEntry entry = Assert.Single(new RollbackJournal(file, new FakeLog()).ForOwner("mouse"));
        Assert.Contains("additional", entry.Owners);
        Assert.Equal("0", entry.Data["original"]);
        Assert.Null(entry.Data["absent"]);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry.CreatedUtc);
    }

    [Fact]
    public void Analysis_ReadsNumericVendorAndMonitor()
    {
        using var dir = new TempDir();
        string file = dir.File("analysis.json");
        File.WriteAllText(file, """
            {"TakenAt":"2026-01-01T00:00:00Z", "Cpu":{"Name":"Example CPU","Threads":12},
             "Gpus":[{"Name":"Example GPU","Vendor":1}], "Monitors":[{"Name":"Test Display","MaxHz":165}]}
            """);
        var store = new AnalysisStore(file);
        var snapshot = store.Load();
        Assert.NotNull(snapshot);
        Assert.Equal(12, snapshot.Cpu.Threads);
        Assert.Equal(GpuVendor.Nvidia, snapshot.PrimaryGpu?.Vendor);
        Assert.Equal(165, Assert.Single(snapshot.Monitors).MaxHz);
    }

    [Fact]
    public void Removal_RecognizesOnlyPreviouslyConfirmedComponents()
    {
        const string previousId = "2A5B91AB3B8C4B6C7C5A213362D198F7D469D58758E752FE0817A52447CDAD6F";
        var device = new RemovalItem(RemovalKind.Device, "Test-GPU", "Тестовый адаптер");
        var package = new RemovalItem(RemovalKind.DriverPackage, "oem77.inf", "Display 1.0");
        var plan = new RemovalPlan(GpuVendor.Nvidia, [device, package], []);
        Assert.True(plan.CanResumeFor(GpuVendor.Nvidia, previousId));
        var changed = plan with { Items = [device, package with { Title = "Display 2.0" }] };
        Assert.False(changed.CanResumeFor(GpuVendor.Nvidia, previousId));
    }
}
