using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Platform.Drivers;

namespace Kalibr.Platform.Tests;

// Действия с загрузчиком, перезапуском и машинным реестром выполняются только в памяти.
[Trait("Category", "Portable")]
public sealed class SafeModeRecoveryTests
{
    private const string Exe = @"C:\Тест программы\Kalibr.exe";
    private static readonly RemovalPlan Plan = new(GpuVendor.Nvidia,
        [new(RemovalKind.Device, "display", "GPU"), new(RemovalKind.DriverPackage, "oem4.inf", "nv_dispi.inf (1.0)")], []);
    private const string Command = "\"C:\\Тест программы\\Kalibr.exe\" --ddu-safe nvidia";

    private sealed class Host : ISafeModeHost
    {
        private string? runOnce;
        public string? Pending { get; set; }
        public string? PlanId { get; set; }
        public string? RunOnce
        {
            get => runOnce;
            set
            {
                if (FailRunOnce) throw new UnauthorizedAccessException();
                runOnce = value;
            }
        }
        public bool FailRunOnce { get; set; }
        public bool FailRestart { get; set; }
        public bool TimeoutAfterSet { get; set; }
        public bool IgnoreRestore { get; set; }
        public bool IgnoreEnable { get; set; }
        public BootSetting Boot { get; set; }
        public int Restarts { get; private set; }
        public int Writes { get; private set; }
        public BootSetting ReadBoot() => Boot;

        public void SetMinimal(bool enabled)
        {
            Writes++;
            if (enabled)
            {
                Assert.NotNull(Pending);
                Assert.Equal(Pending, RunOnce);
                Assert.Equal(Plan.ConfirmationId(), PlanId);
                if (!IgnoreEnable) Boot = BootSetting.Minimal;
                if (TimeoutAfterSet) throw new TimeoutException();
            }
            else if (!IgnoreRestore)
            {
                Boot = BootSetting.Normal;
            }
        }

        public void Restart()
        {
            Assert.Equal(BootSetting.Minimal, Boot);
            if (FailRestart) throw new InvalidOperationException("Отказ перезагрузки");
            Restarts++;
        }
    }

    private static void Schedule(Host host, bool block = false) =>
        SafeModeRunner.Schedule(host, Exe, Plan, block, false, default);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResumeRequiresConfirmedPolicyAndCanRunOnlyOnce(bool block)
    {
        var host = new Host();
        Schedule(host, block);
        Assert.Equal(1, host.Restarts);
        Assert.Equal(Command + (block ? " --block-wu" : ""), host.Pending);
        host.RunOnce = null;
        Assert.Throws<InvalidOperationException>(() => SafeModeRunner.PrepareRemoval(host, GpuVendor.Nvidia, !block, true, true, Exe));
        Assert.Equal(BootSetting.Minimal, host.Boot);
        string? confirmed = SafeModeRunner.PrepareRemoval(host, GpuVendor.Nvidia, block, true, true, Exe);
        Assert.True(Plan.CanResumeFor(Plan.Vendor, confirmed));
        Assert.Null(host.PlanId);
        Assert.Null(host.Pending);
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Throws<InvalidOperationException>(() => SafeModeRunner.PrepareRemoval(host, GpuVendor.Nvidia, block, true, true, Exe));
    }

    [Fact]
    public void RestartRefusalRevertsBootAndStartup()
    {
        var host = new Host { FailRestart = true };
        Assert.Throws<InvalidOperationException>(() => Schedule(host));
        Assert.Equal(2, host.Writes);
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Null(host.Pending);
        Assert.Null(host.RunOnce);
    }

    [Fact]
    public void TimeoutAfterBootWriteStillRestoresNormalBoot()
    {
        var host = new Host { TimeoutAfterSet = true };
        Assert.Throws<TimeoutException>(() => Schedule(host));
        Assert.Null(host.Pending);
        Assert.Null(host.RunOnce);
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Equal(0, host.Restarts);
    }

    [Fact]
    public void RefusedRunOnceNeverChangesBoot()
    {
        var host = new Host { FailRunOnce = true };
        Assert.Throws<UnauthorizedAccessException>(() => Schedule(host));
        Assert.Null(host.Pending);
        Assert.Equal(0, host.Writes);
    }

    [Fact]
    public void StartupCleanupErrorDoesNotPreventBootRecovery()
    {
        var host = new Host();
        Schedule(host);
        host.FailRunOnce = true;
        Assert.Throws<UnauthorizedAccessException>(() => SafeModeRunner.Restore(host, Command));
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Equal(Command, host.Pending);
        host.FailRunOnce = false;
        SafeModeRunner.Restore(host, Command);
        Assert.Null(host.Pending);
    }

    [Fact]
    public void UnconfirmedBootSettingNeverRequestsRestart()
    {
        var host = new Host { IgnoreEnable = true };
        Assert.Throws<InvalidOperationException>(() => Schedule(host));
        Assert.Null(host.Pending);
        Assert.Null(host.RunOnce);
        Assert.Equal(0, host.Restarts);
    }

    [Fact]
    public void RestoreFailureLeavesManualRecoveryAndPreventsRemoval()
    {
        var host = new Host { IgnoreRestore = true };
        Schedule(host);
        Assert.Throws<InvalidOperationException>(() => SafeModeRunner.PrepareRemoval(host, GpuVendor.Nvidia, false, true, true, Exe));
        Assert.Equal(Command, host.Pending);
        Assert.Null(host.RunOnce);
        host.IgnoreRestore = false;
        SafeModeRunner.Restore(host, Command);
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Null(host.Pending);
        Assert.Equal(1, host.Restarts);
    }

    [Fact]
    public void ConflictsAndInvalidCommandsDoNotOverwriteBootOrStartup()
    {
        var host = new Host { Boot = BootSetting.Other };
        Assert.Throws<InvalidOperationException>(() => Schedule(host));
        host.Boot = BootSetting.Normal;
        host.RunOnce = "other";
        Assert.Throws<InvalidOperationException>(() => Schedule(host));
        Assert.Equal("other", host.RunOnce);
        host.RunOnce = null;
        foreach (string path in new[] { "Kalibr.exe", @"C:\dotnet.exe", @"C:\" + new string('a', 250) + ".exe" })
        {
            Assert.Throws<InvalidOperationException>(() => SafeModeRunner.Schedule(host, path, Plan, false, false, default));
        }
        Assert.Null(host.Pending);
        Assert.Equal(0, host.Writes);
        Assert.Equal(0, host.Restarts);
    }

    [Fact]
    public void RecheckAfterBootAcceptsOnlyTheOriginalComponentsAndVersions()
    {
        var host = new Host();
        Schedule(host);
        string? id = SafeModeRunner.PrepareRemoval(host, Plan.Vendor, false, true, true, Exe);
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Null(host.PlanId);
        Assert.True((Plan with { Items = Plan.Items.Reverse().ToArray() }).CanResumeFor(Plan.Vendor, id));
        Assert.False((Plan with { Items = [Plan.Items[0]] }).CanResumeFor(Plan.Vendor, id));
        Assert.False((Plan with { Items = [.. Plan.Items, new(RemovalKind.Service, "other", "Other")] }).CanResumeFor(Plan.Vendor, id));
        foreach (var changed in new[] { Plan.Items[1] with { Target = "oem5.inf" }, Plan.Items[1] with { Title = "nv_dispi.inf (2.0)" } })
        {
            Assert.False((Plan with { Items = [Plan.Items[0], changed] }).CanResumeFor(Plan.Vendor, id));
        }
        Assert.False((Plan with { Warnings = ["Ошибка сканирования"] }).CanResumeFor(Plan.Vendor, id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("повреждено")]
    public void MissingOrCorruptConfirmationRestoresBootWithoutRemoval(string? id)
    {
        var host = new Host();
        Schedule(host);
        host.PlanId = id;
        Assert.False(Plan.CanResumeFor(Plan.Vendor, SafeModeRunner.PrepareRemoval(host, Plan.Vendor, false, true, true, Exe)));
        Assert.Equal(BootSetting.Normal, host.Boot);
        Assert.Null(host.Pending);
        Assert.Null(host.PlanId);
        Assert.Null(host.RunOnce);
    }

    [Fact]
    public void ProtectedServiceOrIncompletePlanCannotScheduleBoot()
    {
        var host = new Host();
        foreach (var plan in new[] { Plan with { Warnings = ["Ошибка"] }, Plan with { Items = [new(RemovalKind.Service, "Spooler", "Печать")] } })
        {
            Assert.Throws<InvalidOperationException>(() => SafeModeRunner.Schedule(host, Exe, plan, false, false, default));
        }
        Assert.Equal(0, host.Writes);
        Assert.Equal(0, host.Restarts);
        Assert.Null(host.Pending);
    }

    [Fact]
    public void CancelPreservesUnexpectedCommandAndUnrelatedBootMode()
    {
        var host = new Host { Pending = Command, RunOnce = "other", Boot = BootSetting.Other };
        Assert.Throws<InvalidOperationException>(() => SafeModeRunner.Restore(host, Command));
        Assert.Equal("other", host.RunOnce);
        Assert.Equal(Command, host.Pending);
        Assert.Equal(0, host.Writes);
    }

    [Fact]
    public void ParsesOnlyCurrentBootEntryAndRejectsUnreadableOutput()
    {
        const string entry = "идентификатор          {current}\r\n";
        Assert.Equal(BootSetting.Normal, SafeModeRunner.ParseBoot(entry + "description          Win11"));
        Assert.Equal(BootSetting.Minimal, SafeModeRunner.ParseBoot(entry + "safeboot            Minimal\r\n"));
        Assert.Equal(BootSetting.Other, SafeModeRunner.ParseBoot(entry + "safeboot   Network"));
        Assert.Throws<InvalidOperationException>(() => SafeModeRunner.ParseBoot("Отказано в доступе"));
    }
}
