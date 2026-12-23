using Kalibr.Core.Changes;
using Kalibr.Core.Drivers;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Tests;

public sealed class DriverInstallationPolicyTests : IDisposable
{
    private const string Updates = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string Exclude = "ExcludeWUDriversInQualityUpdate";
    private const string Search = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DriverSearching";
    private const string Order = "SearchOrderConfig";
    private readonly TempDir dir = new();
    private readonly FakeRegistry registry = new();
    private readonly FakeLog log = new();
    private RollbackJournal Journal => new(dir.File("rollback.json"), log);

    public void Dispose() => dir.Dispose();

    private DriverInstallationPolicy Open() =>
        new(Journal, new RollbackService(Journal, [new RegistryRestorer(registry)], log), log, registry);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureOfEitherPolicyImmediatelyRestoresTheOther(bool first)
    {
        registry.SetValue(Updates, Exclude, RegValue.Dword(0));
        registry.DeniedKeys.Add(first ? Updates : Search);
        Assert.Throws<InvalidOperationException>(Open().Block);
        Assert.Equal(0, registry.GetValue(Updates, Exclude)?.Data);
        Assert.Null(registry.GetValue(Search, Order));
        Assert.False(Open().CanRestore);
        Assert.Empty(Journal.Snapshot());
    }

    [Fact]
    public void ExistingSystemRestrictionsAreNeverClaimedOrRemoved()
    {
        registry.SetValue(Updates, Exclude, RegValue.Dword(1));
        registry.SetValue(Search, Order, RegValue.Dword(0));
        Open().Block();
        Assert.False(Open().CanRestore);
        Assert.Equal(0, Open().Restore().Restored);
        Assert.Equal(2, registry.Writes);
    }

    [Fact]
    public void IncompleteRestoreRemainsAvailableAcrossRestarts()
    {
        registry.SetValue(Search, Order, RegValue.Dword(2));
        Open().Block();
        Open().Block();
        Assert.Equal(2, Journal.Count);
        registry.DeniedKeys.Add(Search);
        Assert.False(Open().Restore().Success);
        Assert.Null(registry.GetValue(Updates, Exclude));
        Assert.True(Open().CanRestore);
        Assert.Equal(1, Journal.Count);
        Assert.Throws<InvalidOperationException>(Open().Block);
        registry.DeniedKeys.Clear();
        Assert.True(Open().Restore().Success);
        Assert.Equal(2, registry.GetValue(Search, Order)?.Data);
        Assert.False(Open().CanRestore);
    }

    [Fact]
    public void RefusedAutomaticRollbackCanBeRetriedAfterReopening()
    {
        registry.DeniedKeys.Add(Search);
        var noRestorers = new RollbackService(Journal, [], log);
        var policy = new DriverInstallationPolicy(Journal, noRestorers, log, registry);
        Assert.Throws<InvalidOperationException>(policy.Block);
        Assert.True(Open().CanRestore);
        Assert.Equal(1, registry.GetValue(Updates, Exclude)?.Data);
        Assert.Equal(1, Open().Restore().Restored);
        Assert.Null(registry.GetValue(Updates, Exclude));
        Assert.False(Open().CanRestore);
    }

    [Fact]
    public void UnrelatedTargetWithSameOwnerCannotBeRestoredFromTheDriverPage()
    {
        var executor = new ChangeExecutor(ExecutionMode.Live, Journal, log);
        executor.Execute(new RegistryValueChange(registry, @"HKCU\Software\Test", "Other", RegValue.Dword(1), "Другое"), "ddu-block");
        Assert.Throws<InvalidDataException>(() => Open().Restore());
        Assert.Equal(1, registry.GetValue(@"HKCU\Software\Test", "Other")?.Data);
        Assert.Equal(1, Journal.Count);
    }

    [Fact]
    public void LegacyInterruptedBlockRestoresOnlyOwnedValues()
    {
        registry.SetValue(Search, Order, RegValue.Dword(2));
        var executor = new ChangeExecutor(ExecutionMode.Live, Journal, log);
        executor.Execute(new RegistryValueChange(registry, Updates, Exclude, RegValue.Dword(1), "Драйверы"), "ddu-block");
        executor.Execute(new RegistryValueChange(registry, @"HKCU\Software\Test", "Other", RegValue.Dword(1), "Другое"), "other");
        Assert.True(Open().CanRestore);
        Assert.Throws<InvalidOperationException>(Open().Block);
        Assert.Equal(1, Open().Restore().Restored);
        Assert.Null(registry.GetValue(Updates, Exclude));
        Assert.Equal(2, registry.GetValue(Search, Order)?.Data);
        Assert.Single(Journal.ForOwner("other"));
    }
}
