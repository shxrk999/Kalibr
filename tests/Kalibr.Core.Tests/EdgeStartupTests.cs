using Kalibr.Core.Autoruns;
using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tests;

public sealed class EdgeStartupTests : IDisposable
{
    private readonly TempDir dir = new();
    private readonly FakeServices services = new();
    private readonly FakeLog log = new();
    private readonly Tasks tasks = new();
    private readonly LegacyTasks legacy = new();
    private readonly RollbackJournal journal;
    private readonly RollbackService rollback;
    private readonly AutorunService service;
    private static readonly AutorunEntry Update = new()
    {
        Id = "svc:edgeupdate", Kind = AutorunKind.Service, Key = "edgeupdate", Name = "Edge Update", IsEnabled = true,
    };

    private static AutorunEntry TaskEntry(string key) => new()
    {
        Id = "task:" + key, Kind = AutorunKind.Task, Name = "Edge Update", Key = key,
        Command = @"""C:\Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe"" /c", IsEnabled = true,
    };

    public EdgeStartupTests()
    {
        services.States["edgeupdate"] = new("edgeupdate", "Edge Update", ServiceStart.Automatic, true, false);
        journal = new(dir.File("rollback.json"), log);
        rollback = new(journal, [new ServiceRestorer(services), new TaskRestorer(tasks), new LegacyEdgeTaskRestorer(legacy)], log);
        service = new(journal, rollback, log, new FakeRegistry(), tasks, services, legacy);
    }

    public void Dispose() => dir.Dispose();

    [Theory]
    [InlineData("edgeupdate", ServiceStart.Automatic, true, true)]
    [InlineData("edgeupdatem", ServiceStart.Manual, false, false)]
    [InlineData("EDGEUPDATE", ServiceStart.Manual, false, true)]
    public void DisableStopsAndRestorePreservesOriginalState(string name, ServiceStart start, bool delayed, bool running)
    {
        var entry = Update with { Key = name, Id = "svc:" + name };
        var original = new ServiceState(name, "Edge Update", start, delayed, running);
        services.States[name] = original;
        Assert.True(service.Toggle(entry, false).Ok);
        Assert.Equal(ServiceStart.Disabled, services.Get(name)!.Start);
        Assert.False(services.Get(name)!.Running);
        Assert.Equal(1, journal.Count);
        Assert.False(service.HasLegacyTasks());
        Assert.Empty(tasks.Enabled);
        var row = Assert.Single(service.WithSavedState([entry with { IsEnabled = false }]));
        Assert.True(row.CanRestore);
        Assert.True(service.Toggle(row, true).Ok);
        Assert.Equal(original, services.Get(name));
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void ReapplyPreservesFirstStartTypeAndDelay()
    {
        Assert.True(service.Toggle(Update, false).Ok);
        services.SetStart("edgeupdate", ServiceStart.Automatic, false);
        Assert.True(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Disabled, services.Get("edgeupdate")!.Start);
        Assert.Equal(1, journal.Count);
        Assert.True(rollback.RestoreAll().Success);
        Assert.True(services.Get("edgeupdate")!.DelayedAutoStart);
    }

    [Fact]
    public void UpgradeRemovesOnlyOldChecksAndPreservesOriginalSettings()
    {
        var previous = new ServiceStartTypeChange(services, Update.Key, ServiceStart.Manual, false, Update.Name);
        Assert.True(new ChangeExecutor(ExecutionMode.Live, journal, log).Execute(previous, Update.Owner).IsOk);
        journal.Record(new RollbackEntry { Kind = "edge-startup", Target = "Service" }, Update.Owner);
        legacy.Active.UnionWith([EdgeStartupTarget.Service, EdgeStartupTarget.LogonTask]);
        tasks.Enabled[EdgeStartup.CoreTask] = false;
        Assert.True(service.HasLegacyTasks());
        Assert.Equal(2, legacy.Active.Count);
        service.RemoveLegacyTasks();
        Assert.Empty(legacy.Active);
        Assert.False(service.HasLegacyTasks());
        Assert.False(tasks.Enabled[EdgeStartup.CoreTask]);
        Assert.Equal(ServiceStart.Manual, services.Get(Update.Key)!.Start);
        Assert.Equal(1, journal.Count);
        Assert.True(Assert.Single(service.WithSavedState([Update])).CanRestore);
        Assert.True(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Disabled, services.Get(Update.Key)!.Start);
        Assert.True(service.Toggle(Update with { IsEnabled = false }, true).Ok);
        Assert.True(services.Get(Update.Key)!.DelayedAutoStart);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void FailedRemovalKeepsBothRollbackRecords()
    {
        Assert.True(service.Toggle(Update, false).Ok);
        journal.Record(new RollbackEntry { Kind = "edge-startup", Target = "Service" }, Update.Owner);
        legacy.Active.Add(EdgeStartupTarget.Service);
        legacy.Deny = true;
        Assert.Throws<InvalidOperationException>(service.RemoveLegacyTasks);
        Assert.False(rollback.RestoreAll().Success);
        Assert.Equal(2, journal.Count);
        Assert.Equal(ServiceStart.Disabled, services.Get(Update.Key)!.Start);
        legacy.Deny = false;
        Assert.True(rollback.RestoreAll().Success);
        Assert.Empty(legacy.Active);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void UntouchedDisabledServiceIsNotRestoredOrForcedToAutomatic()
    {
        services.SetStart(Update.Key, ServiceStart.Disabled, false);
        var off = Update with { IsEnabled = false };
        Assert.False(Assert.Single(service.WithSavedState([off])).CanRestore);
        Assert.True(service.Toggle(off, false).Ok);
        Assert.Equal(0, journal.Count);
        Assert.True(service.Toggle(off, true).Ok);
        Assert.Equal(ServiceStart.Manual, services.Get(Update.Key)!.Start);
        Assert.False(Assert.Single(service.WithSavedState([Update])).CanRestore);
        Assert.True(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Disabled, services.Get(Update.Key)!.Start);
    }

    [Fact]
    public void PendingStopIsNotReportedAsSuccess()
    {
        services.States[Update.Key] = services.States[Update.Key] with { PausedOrPending = true };
        Assert.False(service.Toggle(Update, false).Ok);
        Assert.Equal(1, journal.Count);
        services.States[Update.Key] = services.States[Update.Key] with { PausedOrPending = false };
        Assert.True(rollback.RestoreAll().Success);
        Assert.True(services.Get(Update.Key)!.DelayedAutoStart);
        Assert.False(services.Get(Update.Key)!.Running);
    }

    [Fact]
    public void AccessDeniedIsReported()
    {
        services.Denied.Add(Update.Key);
        Assert.False(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Automatic, services.Get(Update.Key)!.Start);
        Assert.Empty(legacy.Active);
    }

    [Fact]
    public void UpdateCanRecreateLogonTaskWithAnotherGuid()
    {
        var first = TaskEntry(EdgeStartup.CoreTask + Guid.NewGuid().ToString("B"));
        var second = TaskEntry(EdgeStartup.CoreTask + Guid.NewGuid().ToString("B"));
        tasks.Enabled[first.Key] = true;
        Assert.True(service.Toggle(first, false).Ok);
        tasks.Enabled[first.Key] = true;
        Assert.True(service.Toggle(first, false).Ok);
        Assert.False(tasks.Enabled[first.Key]);
        tasks.Enabled.Remove(first.Key);
        tasks.Enabled[second.Key] = false;
        var row = Assert.Single(service.WithSavedState([second with { IsEnabled = false }]));
        Assert.True(row.CanRestore);
        Assert.True(service.Toggle(row, true).Ok);
        Assert.True(tasks.Enabled[second.Key]);
        Assert.Empty(legacy.Active);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void RestoreAllRestoresRenamedTaskAndLeavesPeriodicTaskAlone()
    {
        var old = TaskEntry(EdgeStartup.CoreTask);
        tasks.Enabled[old.Key] = true;
        Assert.True(service.Toggle(old, false).Ok);
        tasks.Enabled.Clear();
        string replacement = EdgeStartup.CoreTask + Guid.NewGuid().ToString("B");
        tasks.Enabled[replacement] = false;
        tasks.Enabled[@"\MicrosoftEdgeUpdateTaskMachineUA"] = false;
        Assert.True(rollback.RestoreAll().Success);
        Assert.True(tasks.Enabled[replacement]);
        Assert.False(tasks.Enabled[@"\MicrosoftEdgeUpdateTaskMachineUA"]);
        Assert.Empty(legacy.Active);
    }

    [Fact]
    public void UnrelatedEntriesAreExcluded()
    {
        Assert.Null(EdgeStartup.Target(Update with { Key = "edgeupdate-copy" }));
        Assert.Null(EdgeStartup.Target(TaskEntry(@"\MicrosoftEdgeUpdateTaskMachineUA")));
        Assert.Null(EdgeStartup.Target(TaskEntry(EdgeStartup.CoreTask + "-copy")));
        Assert.Null(EdgeStartup.Target(TaskEntry(EdgeStartup.CoreTask) with { Command = "unknown.exe" }));
        Assert.False(service.HasLegacyTasks());
    }

    [Fact]
    public void ImmediateReenableByAnotherProgramIsNotReportedAsSuccess()
    {
        var entry = TaskEntry(EdgeStartup.CoreTask);
        tasks.Enabled[entry.Key] = true;
        tasks.IgnoreWrites = true;
        Assert.False(service.Toggle(entry, false).Ok);
        Assert.Empty(legacy.Active);
        Assert.Equal(1, journal.Count);
    }

    private sealed class Tasks : IScheduledTasks, IEdgeTaskLookup
    {
        public Dictionary<string, bool> Enabled { get; } = new();
        public string? FindCurrentLogonTask() => Enabled.Keys.SingleOrDefault(EdgeStartup.IsCoreTask);
        public bool IgnoreWrites { get; set; }
        public bool? GetEnabled(string path) => Enabled.TryGetValue(path, out bool enabled) ? enabled : null;
        public void SetEnabled(string path, bool enabled)
        {
            if (!IgnoreWrites) Enabled[path] = enabled;
        }
    }

    private sealed class LegacyTasks : ILegacyEdgeTasks
    {
        public HashSet<EdgeStartupTarget> Active { get; } = new();
        public bool Deny { get; set; }
        public bool Exists(EdgeStartupTarget target) => Active.Contains(target);
        public void Remove(EdgeStartupTarget target)
        {
            if (Deny) throw new UnauthorizedAccessException();
            Active.Remove(target);
        }
    }
}
