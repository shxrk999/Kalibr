using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;

namespace Kalibr.Core.Tests;

public class ChangeExecutorTests
{
    private const string Key = @"HKCU\Software\Test\Sub";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SilentRegistryRefusalKeepsUndoUntilVerified(bool existed)
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("registry.json"), log);
        var registry = new FakeRegistry();
        if (existed) registry.SetValue(Key, "x", RegValue.Dword(2));
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        var change = new RegistryValueChange(registry, Key, "x", RegValue.Dword(3), "Проверка");
        var rollback = new RollbackService(journal, [new RegistryRestorer(registry)], log);
        registry.IgnoreWrites = true;
        Assert.Equal(ChangeOutcome.Failed, executor.Execute(change, "test").Outcome);
        Assert.Empty(journal.Snapshot());
        registry.IgnoreWrites = false;
        Assert.Equal(ChangeOutcome.Applied, executor.Execute(change, "test").Outcome);
        registry.IgnoreWrites = true;
        Assert.False(rollback.RestoreAll().Success);
        Assert.Single(journal.Snapshot());
        registry.IgnoreWrites = false;
        Assert.True(rollback.RestoreAll().Success);
        Assert.Empty(journal.Snapshot());
        Assert.Equal(existed ? (int?)2 : null, registry.GetValue(Key, "x")?.Data);
    }

    [Fact]
    public void BlockedJournal_PreventsWritesOnEveryAttempt_ThenRecovers()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        var change = new RegistryValueChange(reg, Key, "X", RegValue.Dword(7), "Проверка");
        string blocked = journal.FilePath + ".tmp";
        Directory.CreateDirectory(blocked);
        Assert.Equal(ChangeOutcome.Failed, executor.Execute(change, "t").Outcome);
        Assert.Equal(ChangeOutcome.Failed, executor.Execute(change, "t").Outcome);
        Assert.Equal(0, reg.Writes);
        Assert.Empty(journal.Snapshot());
        Directory.Delete(blocked);
        Assert.Equal(ChangeOutcome.Applied, executor.Execute(change, "t").Outcome);
        Assert.Single(new RollbackJournal(journal.FilePath, log).Snapshot());
    }

    [Fact]
    public void DeniedWrite_DoesNotLeaveAnExtraOwnerOrLoseExistingOriginal()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        var change = new RegistryValueChange(reg, Key, "X", RegValue.Dword(7), "Проверка");
        Assert.Equal(ChangeOutcome.Applied, executor.Execute(change, "first").Outcome);
        reg.SetValue(Key, "X", RegValue.Dword(8));
        reg.DeniedKeys.Add(Key);
        Assert.Equal(ChangeOutcome.Skipped, executor.Execute(change, "second").Outcome);
        Assert.Equal(new[] { "first" }, Assert.Single(journal.Snapshot()).Owners);
        Assert.Equal(ChangeOutcome.Skipped, executor.Execute(change, "first").Outcome);
        Assert.Single(journal.ForOwner("first"));
    }

    [Fact]
    public void Live_AppliesAndRestoresExistingValue()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        reg.SetValue(Key, "Value", RegValue.Dword(5));
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);

        ChangeResult result = executor.Execute(new RegistryValueChange(reg, Key, "Value", RegValue.Dword(0), "Проверка"), "t");

        Assert.Equal(ChangeOutcome.Applied, result.Outcome);
        Assert.Equal(0, (int)reg.GetValue(Key, "Value")!.Data);

        new RollbackService(journal, new IRestorer[] { new RegistryRestorer(reg) }, log).RestoreOwner("t");
        Assert.Equal(5, (int)reg.GetValue(Key, "Value")!.Data);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void Live_RestoringAbsentValue_RemovesValueAndCreatedKeys()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        reg.AddKey(@"HKCU\Software");
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);

        executor.Execute(new RegistryValueChange(reg, @"HKCU\Software\New\Deep", "V", RegValue.Str("x"), "Проверка"), "t");
        Assert.True(reg.KeyExists(@"HKCU\Software\New\Deep"));

        new RollbackService(journal, new IRestorer[] { new RegistryRestorer(reg) }, log).RestoreAll();

        Assert.Null(reg.GetValue(@"HKCU\Software\New\Deep", "V"));
        Assert.False(reg.KeyExists(@"HKCU\Software\New\Deep"));
        Assert.False(reg.KeyExists(@"HKCU\Software\New"));
        Assert.True(reg.KeyExists(@"HKCU\Software"));
    }

    [Fact]
    public void Preview_ChangesNothing()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        reg.SetValue(Key, "Value", RegValue.Dword(1));
        int writesBefore = reg.Writes;
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Preview, journal, log);

        ChangeResult result = executor.Execute(new RegistryValueChange(reg, Key, "Value", RegValue.Dword(0), "Проверка"), "t");

        Assert.Equal(ChangeOutcome.Planned, result.Outcome);
        Assert.Equal("1 (0x1)", result.Current);
        Assert.Equal("0 (0x0)", result.Target);
        Assert.Equal(writesBefore, reg.Writes);
        Assert.Equal(0, journal.Count);
        Assert.False(File.Exists(dir.File("r.json")));
    }

    [Fact]
    public void AlreadyApplied_IsNotJournaled()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        reg.SetValue(Key, "Value", RegValue.Dword(0));
        var journal = new RollbackJournal(dir.File("r.json"), log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Live, journal, log)
            .Execute(new RegistryValueChange(reg, Key, "Value", RegValue.Dword(0), "Проверка"), "t");

        Assert.Equal(ChangeOutcome.AlreadyApplied, result.Outcome);
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void DeniedKey_IsSkippedLoggedAndNotJournaled_OthersContinue()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        reg.DeniedKeys.Add(@"HKLM\SOFTWARE\Microsoft\Windows Search\Gather\Windows\SystemIndex");
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);

        var results = executor.ExecuteAll(
            new IChange[]
            {
                new RegistryValueChange(reg, @"HKLM\SOFTWARE\Microsoft\Windows Search\Gather\Windows\SystemIndex", "RespectPowerModes", RegValue.Dword(0), "Индексатор"),
                new RegistryValueChange(reg, Key, "Other", RegValue.Dword(1), "Другое"),
            },
            "t");

        Assert.Equal(ChangeOutcome.Skipped, results[0].Outcome);
        Assert.Equal(ChangeOutcome.Applied, results[1].Outcome);
        Assert.All(results, r => Assert.True(r.IsOk));
        Assert.Single(journal.Snapshot());
        Assert.Contains(log.Actions, a => a.Contains("Индексатор", StringComparison.Ordinal));
    }

    [Fact]
    public void ProtectedRegistryValue_IsBlocked()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var reg = new FakeRegistry();
        var journal = new RollbackJournal(dir.File("r.json"), log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Live, journal, log).Execute(
            new RegistryValueChange(reg, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED", RegValue.Dword(0), "Уведомления"),
            "t");

        Assert.Equal(ChangeOutcome.Failed, result.Outcome);
        Assert.Equal(0, reg.Writes);
    }

    [Fact]
    public void Service_DisableAndRestore()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var services = new FakeServices();
        services.States["DiagTrack"] = new ServiceState("DiagTrack", "Телеметрия", ServiceStart.Automatic, true, true);
        var journal = new RollbackJournal(dir.File("r.json"), log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Live, journal, log)
            .Execute(new ServiceDisableChange(services, "DiagTrack", "Телеметрия"), "t");

        Assert.Equal(ChangeOutcome.Applied, result.Outcome);
        Assert.Equal(ServiceStart.Disabled, services.States["DiagTrack"].Start);
        Assert.False(services.States["DiagTrack"].Running);

        new RollbackService(journal, new IRestorer[] { new ServiceRestorer(services) }, log).RestoreAll();

        Assert.Equal(new ServiceState("DiagTrack", "Телеметрия", ServiceStart.Automatic, true, true), services.States["DiagTrack"]);
    }

    [Fact]
    public void MissingService_IsSkipped()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("r.json"), log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Live, journal, log)
            .Execute(new ServiceDisableChange(new FakeServices(), "NoSuch", "Нет такой"), "t");

        Assert.Equal(ChangeOutcome.Skipped, result.Outcome);
    }

    [Theory]
    [InlineData("Spooler")]
    [InlineData("bthserv")]
    [InlineData("BluetoothUserService_4f2a1")]
    [InlineData("WinDefend")]
    [InlineData("wuauserv")]
    public void ProtectedService_IsNeverTouched(string name)
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var services = new FakeServices();
        services.States[name] = new ServiceState(name, name, ServiceStart.Automatic, false, true);
        var journal = new RollbackJournal(dir.File("r.json"), log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Live, journal, log)
            .Execute(new ServiceDisableChange(services, name, name), "t");

        Assert.Equal(ChangeOutcome.Failed, result.Outcome);
        Assert.Equal(ServiceStart.Automatic, services.States[name].Start);
    }
}
