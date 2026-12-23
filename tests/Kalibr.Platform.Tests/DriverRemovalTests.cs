using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Safety;
using Kalibr.Platform.Drivers;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>План удаления драйвера на этом ПК — только «Показать, что будет удалено», без изменений.</summary>
public class DriverRemovalTests
{
    private readonly ITestOutputHelper output;

    public DriverRemovalTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void WindowsUpdateRejectsProtectedOrUnidentifiedDrivers()
    {
        Assert.True(WuDriver.IsAllowed("Display"));
        foreach (string? cls in ProtectedItems.DeviceClasses.Cast<string?>().Concat([null, "", " ", "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}"]))
        {
            Assert.False(WuDriver.IsAllowed(cls), cls);
        }
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void SafeModeRequiresTheConfirmedProgramVendorAndBootMode()
    {
        const string exe = @"C:\Testing\Kalibr.exe";
        const string command = "\"C:\\Testing\\Kalibr.exe\" --ddu-safe nvidia";
        Assert.True(SafeModeRunner.CanResume(true, true, command, exe, GpuVendor.Nvidia));
        Assert.False(SafeModeRunner.CanResume(false, true, command, exe, GpuVendor.Nvidia));
        Assert.False(SafeModeRunner.CanResume(true, false, command, exe, GpuVendor.Nvidia));
        Assert.False(SafeModeRunner.CanResume(true, true, null, exe, GpuVendor.Nvidia));
        Assert.False(SafeModeRunner.CanResume(true, true, command, exe, GpuVendor.Amd));
        Assert.False(SafeModeRunner.CanResume(true, true, command, @"D:\Kalibr.exe", GpuVendor.Nvidia));
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void RegistryBackupRequiresSuccessfulExportAndNonEmptyFile()
    {
        string file = Path.GetTempFileName();
        try
        {
            Assert.False(DriverRemover.HasRegistryBackup(0, file));
            File.WriteAllText(file, "Windows Registry Editor Version 5.00");
            Assert.False(DriverRemover.HasRegistryBackup(1, file));
            Assert.True(DriverRemover.HasRegistryBackup(0, file));
        }
        finally
        {
            File.Delete(file);
        }
        Assert.False(DriverRemover.HasRegistryBackup(0, file));
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void DeferredCleanup_ReportsFailuresAndSchedulesChildrenBeforeParents()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("Kalibr-schedule-");
        try
        {
            string child = temp.CreateSubdirectory("sub").FullName;
            string file = Path.Combine(child, "test.txt");
            File.WriteAllText(file, "test");
            var calls = new List<string>();
            Assert.Equal((false, 0), DriverRemover.ScheduleRemaining(temp.FullName, false, _ => false, default));
            Assert.Equal((false, 1), DriverRemover.ScheduleRemaining(temp.FullName, false, p => p == file, default));
            Assert.Equal((true, 3), DriverRemover.ScheduleRemaining(temp.FullName, false, p => { calls.Add(p); return true; }, default));
            Assert.Equal(new[] { file, child, temp.FullName }, calls);
            Assert.Equal((true, 2), DriverRemover.ScheduleRemaining(temp.FullName, true, _ => true, default));
            Assert.True(File.Exists(file));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private RemovalPlan Scan(GpuVendor vendor)
    {
        RemovalPlan plan = DriverRemovalScanner.Scan(vendor);
        output.WriteLine($"=== {vendor}: {plan.Items.Count} элементов; предупреждения: {string.Join("; ", plan.Warnings)}");
        foreach (RemovalItem i in plan.Items)
        {
            output.WriteLine($"[{RemovalPlan.KindTitle(i.Kind)}] {i.Title}");
        }

        return plan;
    }

    private static void AssertNothingForeign(RemovalPlan plan)
    {
        Assert.Empty(plan.Warnings);
        foreach (RemovalItem i in plan.Items)
        {
            string text = i.Target + " " + i.Title;
            Assert.DoesNotContain("Realtek", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rt640x64", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("wintun", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("prnms", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bluetooth", text, StringComparison.OrdinalIgnoreCase);
            if (i.Kind is RemovalKind.Folder or RemovalKind.ShaderCache or RemovalKind.SystemFile)
            {
                Assert.True(SafePath.IsSafeToClean(i.Target, out string reason), i.Target + " " + reason);
            }

            if (i.Kind == RemovalKind.Service)
            {
                Assert.False(ProtectedItems.IsProtectedService(i.Target), i.Target);
            }
        }
    }

    [Fact]
    public void Nvidia_ThisPc()
    {
        RemovalPlan plan = Scan(GpuVendor.Nvidia);
        AssertNothingForeign(plan);
        Assert.Contains(plan.Of(RemovalKind.DriverPackage), i => i.Title.StartsWith("nv_dispi.inf", StringComparison.OrdinalIgnoreCase));
        Assert.All(plan.Of(RemovalKind.DriverPackage), i => Assert.StartsWith("nv", i.Title, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Of(RemovalKind.Device), i => i.Target.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Of(RemovalKind.Service), i => i.Target == "NVDisplay.ContainerLocalSystem");
        Assert.Contains(plan.Of(RemovalKind.Service), i => i.Target == "nvlddmkm");
        Assert.DoesNotContain(plan.Of(RemovalKind.Device), i => i.Target.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Intel_ThisPc_DoesNotTouchChipsetOrManagementEngine()
    {
        RemovalPlan plan = Scan(GpuVendor.Intel);
        AssertNothingForeign(plan);
        foreach (string chipset in new[] { "coffeelakesystem", "kabylakepch", "skylakesystem", "heci", "iccwdt", "dal.inf", "iclsclient", "mewmiprov" })
        {
            Assert.DoesNotContain(plan.Items, i => i.Title.Contains(chipset, StringComparison.OrdinalIgnoreCase));
        }

        Assert.DoesNotContain(plan.Of(RemovalKind.Device), i => i.Title.Contains("Chipset", StringComparison.OrdinalIgnoreCase) || i.Title.Contains("Management Engine", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Amd_ThisPc_Empty()
    {
        RemovalPlan plan = Scan(GpuVendor.Amd);
        AssertNothingForeign(plan);
        Assert.Empty(plan.Of(RemovalKind.DriverPackage));
        Assert.Empty(plan.Of(RemovalKind.Device));
    }
}
