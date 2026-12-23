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
    private readonly Policy policy = new();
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
        rollback = new(journal, [new ServiceRestorer(services), new TaskRestorer(tasks), new EdgePolicyRestorer(policy)], log);
        service = new(journal, rollback, log, new FakeRegistry(), tasks, services, policy);
    }

    public void Dispose() => dir.Dispose();

    [Fact]
    public void ReapplyPreservesFirstStartTypeAndDelay()
    {
        Assert.True(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Manual, services.Get("edgeupdate")!.Start);
        services.SetStart("edgeupdate", ServiceStart.Automatic, false);
        Assert.True(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Manual, services.Get("edgeupdate")!.Start);
        Assert.Equal(2, journal.Count);
        Assert.True(service.Toggle(Update with { IsEnabled = false }, true).Ok);
        Assert.Empty(policy.Active);
        Assert.Equal(ServiceStart.Automatic, services.Get("edgeupdate")!.Start);
        Assert.True(services.Get("edgeupdate")!.DelayedAutoStart);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void UpgradeDoesNotInstallAnythingUntilConfirmed()
    {
        var old = new AutorunService(journal, rollback, log, new FakeRegistry(), tasks, services);
        Assert.True(old.Toggle(Update, false).Ok);
        var row = Assert.Single(service.WithSavedState([Update with { IsEnabled = false }], []));
        Assert.True(row.CanPin);
        Assert.Empty(policy.Active);
        Assert.True(service.Toggle(row, false).Ok);
        Assert.Contains(EdgeStartupTarget.Service, policy.Active);
        Assert.True(rollback.RestoreAll().Success);
        Assert.Empty(policy.Active);
        Assert.True(services.Get("edgeupdate")!.DelayedAutoStart);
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
        var row = Assert.Single(service.WithSavedState([second with { IsEnabled = false }], []));
        Assert.True(row.KeepDisabled);
        Assert.True(service.Toggle(row, true).Ok);
        Assert.True(tasks.Enabled[second.Key]);
        Assert.Empty(policy.Active);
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
        Assert.Empty(policy.Active);
    }

    [Fact]
    public void MissingTaskStillAllowsRemovingTheRule()
    {
        var entry = TaskEntry(EdgeStartup.CoreTask);
        tasks.Enabled[entry.Key] = true;
        Assert.True(service.Toggle(entry, false).Ok);
        tasks.Enabled.Clear();
        var row = Assert.Single(service.WithSavedState([], []));
        Assert.True(row.Missing);
        Assert.True(service.Toggle(row, true).Ok);
        Assert.Empty(tasks.Enabled);
        Assert.Empty(policy.Active);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void FailedRemovalKeepsBothRollbackRecords()
    {
        Assert.True(service.Toggle(Update, false).Ok);
        policy.Deny = true;
        Assert.False(rollback.RestoreAll().Success);
        Assert.Equal(2, journal.Count);
        Assert.Equal(ServiceStart.Manual, services.Get("edgeupdate")!.Start);
        policy.Deny = false;
        Assert.True(rollback.RestoreAll().Success);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void FailedRegistrationCanBeRetried()
    {
        policy.Deny = true;
        Assert.False(service.Toggle(Update, false).Ok);
        Assert.Equal(1, journal.Count);
        policy.Deny = false;
        var row = Assert.Single(service.WithSavedState([Update with { IsEnabled = false }], []));
        Assert.True(row.CanPin);
        Assert.True(service.Toggle(row, false).Ok);
        Assert.True(service.Toggle(Update, true).Ok);
        Assert.Empty(policy.Active);
    }

    [Fact]
    public void LeaveUnrelatedEntriesAndExistingRulesAlone()
    {
        Assert.Null(EdgeStartup.Target(Update with { Key = "edgeupdatem" }));
        Assert.Null(EdgeStartup.Target(TaskEntry(@"\MicrosoftEdgeUpdateTaskMachineUA")));
        Assert.Null(EdgeStartup.Target(TaskEntry(EdgeStartup.CoreTask + "-copy")));
        Assert.Null(EdgeStartup.Target(TaskEntry(EdgeStartup.CoreTask) with { Command = "unknown.exe" }));
        policy.Active.Add(EdgeStartupTarget.Service);
        Assert.False(service.Toggle(Update, false).Ok);
        Assert.Equal(ServiceStart.Automatic, services.Get("edgeupdate")!.Start);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void ImmediateReenableByAnotherProgramIsNotReportedAsSuccess()
    {
        var entry = TaskEntry(EdgeStartup.CoreTask);
        tasks.Enabled[entry.Key] = true;
        tasks.IgnoreWrites = true;
        Assert.False(service.Toggle(entry, false).Ok);
        Assert.Empty(policy.Active);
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

    private sealed class Policy : IEdgeStartupPolicy
    {
        public HashSet<EdgeStartupTarget> Active { get; } = new();
        public bool Deny { get; set; }
        public bool Exists(EdgeStartupTarget target) => Active.Contains(target);
        public void Register(EdgeStartupTarget target)
        {
            if (Deny) throw new UnauthorizedAccessException();
            Assert.True(Active.Add(target));
        }
        public void Remove(EdgeStartupTarget target)
        {
            if (Deny) throw new UnauthorizedAccessException();
            Active.Remove(target);
        }
    }
}
