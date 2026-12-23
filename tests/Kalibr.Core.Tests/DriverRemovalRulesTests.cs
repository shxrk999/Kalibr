using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Safety;

namespace Kalibr.Core.Tests;

public class DriverRemovalRulesTests
{
    [Fact]
    public void RefusePartialEmptyOrDifferentPlanAfterRestart()
    {
        var plan = new RemovalPlan(GpuVendor.Nvidia, [new RemovalItem(RemovalKind.Device, "display", "GPU")], []);
        Assert.True(plan.CanExecuteFor(GpuVendor.Nvidia));
        Assert.False(plan.CanExecuteFor(GpuVendor.Amd));
        Assert.False((plan with { Items = [] }).CanExecuteFor(plan.Vendor));
        Assert.False((plan with { Warnings = ["Список пакетов недоступен"] }).CanExecuteFor(plan.Vendor));
    }

    /// <summary>Фрагмент «pnputil /enum-drivers /format xml» с этого ПК (Windows 11 26200).</summary>
    private const string Xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <PnpUtil Version="10.0.26200" Command="/enum-drivers /format xml">
            <Driver DriverName="oem7.inf"><OriginalName>coffeelakesystem.inf</OriginalName><ProviderName>INTEL</ProviderName><ClassName>System</ClassName><DriverVersion>07/18/1968 10.1.14.4</DriverVersion></Driver>
            <Driver DriverName="oem9.inf"><OriginalName>dal.inf</OriginalName><ProviderName>Intel</ProviderName><ClassName>SoftwareComponent</ClassName><DriverVersion>07/11/2023 1.44.2023.710</DriverVersion></Driver>
            <Driver DriverName="oem11.inf"><OriginalName>mewmiprov.inf</OriginalName><ProviderName>Intel</ProviderName><ClassName>SoftwareComponent</ClassName><DriverVersion>02/21/2024 2408.5.4.0</DriverVersion></Driver>
            <Driver DriverName="oem4.inf"><OriginalName>nv_dispi.inf</OriginalName><ProviderName>NVIDIA</ProviderName><ClassName>Display</ClassName><DriverVersion>06/25/2026 32.0.15.8278</DriverVersion></Driver>
            <Driver DriverName="oem0.inf"><OriginalName>prnms009.inf</OriginalName><ProviderName>Microsoft</ProviderName><ClassName>Printer</ClassName><DriverVersion>06/21/2006 10.0.26100.4484</DriverVersion></Driver>
            <Driver DriverName="oem16.inf"><OriginalName>rt640x64.inf</OriginalName><ProviderName>Realtek</ProviderName><ClassName>Net</ClassName><DriverVersion>10/03/2025 10.79.50.1003</DriverVersion></Driver>
        </PnpUtil>
        """;

    private static IReadOnlyList<DriverPackage> Packages => DriverRemovalRules.ParsePnputilXml(Xml);

    [Fact]
    public void Parse_ReadsAttributeNames()
    {
        Assert.Equal(6, Packages.Count);
        Assert.Contains(Packages, p => p.PublishedName == "oem4.inf" && p.OriginalName == "nv_dispi.inf" && p.ClassName == "Display");
    }

    [Fact]
    public void IncompleteOrUnexpectedPackageListsAreNeverSilentlyAccepted()
    {
        Assert.Throws<InvalidOperationException>(() => DriverRemovalRules.ParsePnputilXml("<Other />"));
        foreach (string invalid in new[] { "oem.inf", "oem0.inf", "oem4.inf extra", "oem4", "" })
        {
            Assert.Throws<InvalidOperationException>(() => DriverRemovalRules.ParsePnputilXml(Xml.Replace("oem4.inf", invalid)));
        }
        Assert.Throws<InvalidOperationException>(() => DriverRemovalRules.ParsePnputilXml(Xml.Replace("<ClassName>Display</ClassName>", "")));
        Assert.Throws<ArgumentOutOfRangeException>(() => GpuVendorProfile.For((GpuVendor)9999));
    }

    [Theory]
    [InlineData(GpuVendor.Nvidia, "10DE", "NVIDIA")]
    [InlineData(GpuVendor.Amd, "1002", "AMD")]
    [InlineData(GpuVendor.Intel, "8086", "Intel")]
    public void VendorMatchAloneCannotSelectOtherDevices(GpuVendor vendor, string code, string maker)
    {
        var profile = GpuVendorProfile.For(vendor);
        var gpu = new PnpDevice($@"PCI\VEN_{code}&DEV_1234", "GPU", "Display", maker);
        Assert.True(profile.IsDevice(gpu));
        Assert.True(profile.IsDevice(new PnpDevice($@"HDAUDIO\FUNC_01&VEN_{code}&DEV_1234", "HDMI", "Media", maker)));
        Assert.False(profile.IsDevice(gpu with { Service = "usbprint" }));
        Assert.False(profile.IsDevice(gpu with { ClassGuid = "{E0CBF06C-CD8B-4647-BB8A-263B43F0F974}" }));
        foreach (string cls in new[] { "USB", "System", "Net", "Bluetooth", "Image", "PrintQueue", "Printer", "SCSIAdapter", "" })
        {
            Assert.False(profile.IsDevice(gpu with { ClassName = cls }), cls);
            Assert.False(profile.IsPackage(new DriverPackage("oem5.inf", "nv_dispi.inf", maker, cls, "1")), cls);
        }
    }

    [Fact]
    public void Nvidia_OnlyNvidiaPackage()
    {
        Assert.Equal(new[] { "oem4.inf" }, Packages.Where(GpuVendorProfile.Nvidia.IsPackage).Select(p => p.PublishedName));
    }

    [Theory]
    [InlineData(GpuVendor.Nvidia, "nv_dispi.inf")]
    [InlineData(GpuVendor.Amd, "u0400000.inf")]
    [InlineData(GpuVendor.Intel, "iigd_dch.inf")]
    public void ProtectedPeripheralWinsEvenWhenGraphicsPackageMatches(GpuVendor vendor, string inf)
    {
        var profile = GpuVendorProfile.For(vendor);
        var package = new DriverPackage("oem42.inf", inf, profile.Company, "Display", "1.0");
        var device = new PnpDevice($@"PCI\{profile.VenId}&DEV_1234", "GPU", "Display", profile.Company);
        string file = $@"C:\Test\FileRepository\{inf}_amd64_12\sample.sys";
        Assert.True(profile.IsPackage(package));
        Assert.True(profile.IsDevice(device));
        Assert.True(profile.IsService(new ServiceImage("TestDisplay", file, profile.Company), [package]));

        foreach (string cls in ProtectedItems.DeviceClasses)
        {
            Assert.False(profile.IsDevice(device with { ClassName = cls }), cls);
            Assert.False(profile.IsPackage(package with { ClassName = cls }), cls);
        }

        foreach (string service in ProtectedItems.BluetoothAndPrintServices
                     .Append("BluetoothUserService_001AF").Append("PrintWorkflowUserSvc_12ef"))
        {
            Assert.False(profile.IsDevice(device with { Service = service }), service);
            Assert.False(profile.IsService(new ServiceImage(service, file, profile.Company), [package]), service);
            var plan = new RemovalPlan(vendor, [new(RemovalKind.Service, service, service)], []);
            Assert.False(plan.CanExecuteFor(vendor), service);
        }
    }

    [Fact]
    public void Intel_DoesNotTakeChipsetOrManagementEngine()
    {
        Assert.DoesNotContain(Packages, GpuVendorProfile.Intel.IsPackage);
        var graphics = new DriverPackage("oem20.inf", "iigd_dch.inf", "Intel Corporation", "Display", "x");
        var audio = new DriverPackage("oem21.inf", "intcdaud.inf", "Intel Corporation", "MEDIA", "x");
        var gcc = new DriverPackage("oem22.inf", "igcc_dch.inf", "Intel Corporation", "SoftwareComponent", "x");
        Assert.True(GpuVendorProfile.Intel.IsPackage(graphics));
        Assert.True(GpuVendorProfile.Intel.IsPackage(audio));
        Assert.True(GpuVendorProfile.Intel.IsPackage(gcc));
    }

    [Fact]
    public void Amd_DisplayAndComponentsButNotChipset()
    {
        Assert.True(GpuVendorProfile.Amd.IsPackage(new DriverPackage("oem30.inf", "u0400000.inf", "Advanced Micro Devices, Inc.", "Display", "x")));
        Assert.True(GpuVendorProfile.Amd.IsPackage(new DriverPackage("oem31.inf", "atihdwt6.inf", "Advanced Micro Devices", "MEDIA", "x")));
        Assert.False(GpuVendorProfile.Amd.IsPackage(new DriverPackage("oem32.inf", "amdfendr.inf", "AMD", "System", "x")), "Класс System не трогаем");
        Assert.False(GpuVendorProfile.Amd.IsPackage(new DriverPackage("oem33.inf", "amdgpio2.inf", "Advanced Micro Devices, Inc", "System", "x")));
        Assert.False(GpuVendorProfile.Amd.IsPackage(new DriverPackage("oem34.inf", "amdpsp.inf", "Advanced Micro Devices", "SecurityDevices", "x")));
    }

    [Fact]
    public void Services_ByPackageFolderOrNvidiaCompany()
    {
        DriverPackage nv = Packages.Single(p => p.OriginalName == "nv_dispi.inf");
        var container = new ServiceImage("NVDisplay.ContainerLocalSystem", @"C:\WINDOWS\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_58519edca6172ba9\Display.NvContainer\NVDisplay.Container.exe -s", string.Empty);
        var realtek = new ServiceImage("rt640x64", @"C:\WINDOWS\System32\DriverStore\FileRepository\rt640x64.inf_amd64_1\rt640x64.sys", "Realtek");
        var spooler = new ServiceImage("Spooler", @"C:\WINDOWS\System32\spoolsv.exe", "NVIDIA Corporation");
        Assert.True(GpuVendorProfile.Nvidia.IsService(container, new[] { nv }));
        Assert.False(GpuVendorProfile.Nvidia.IsService(realtek, new[] { nv }));
        Assert.False(GpuVendorProfile.Nvidia.IsService(spooler, new[] { nv }), "Печать не трогаем");
    }

    [Fact]
    public void Devices()
    {
        Assert.True(GpuVendorProfile.Nvidia.IsDevice(new PnpDevice(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_0083", "HDMI", "MEDIA", "Microsoft")));
        Assert.False(GpuVendorProfile.Intel.IsDevice(new PnpDevice(@"PCI\VEN_8086&DEV_A2A3", "SMBUS", "System", "INTEL")));
        Assert.True(GpuVendorProfile.Intel.IsDevice(new PnpDevice(@"PCI\VEN_8086&DEV_3E92", "Intel(R) UHD Graphics 630", "Display", "Intel Corporation")));
        Assert.False(GpuVendorProfile.Amd.IsDevice(new PnpDevice(@"PCI\VEN_1022&DEV_1480", "AMD Root Complex", "System", "AMD")));
        Assert.False(GpuVendorProfile.Nvidia.IsDevice(new PnpDevice(@"USB\VID_10DE&PID_0001", "Bluetooth", "Bluetooth", "NVIDIA")), "Bluetooth не трогаем");
    }

    [Fact]
    public void NvidiaDisplayCleanupPreservesSharedFoldersAndOtherNvidiaProducts()
    {
        var gpu = GpuVendorProfile.Nvidia;
        const string publisher = "NVIDIA Corporation";
        Assert.All(gpu.Folders.Concat(gpu.ShaderCaches).Concat(gpu.RegistryKeys), path =>
            Assert.DoesNotContain(Path.GetFileName(path), new[] { "NVIDIA", "NVIDIA Corporation", "Installer2", "Global" }, StringComparer.OrdinalIgnoreCase));
        Assert.True(gpu.IsUninstallEntry(publisher, "NVIDIA Графический драйвер 582.78"));
        Assert.True(gpu.IsUninstallEntry(publisher, "NVIDIA Graphics Driver 582.78"));
        foreach (string product in new[] { "NVIDIA CUDA Toolkit", "NVIDIA Broadcast", "NVIDIA Install Application", "NVIDIA PhysX" })
        {
            Assert.False(gpu.IsUninstallEntry(publisher, product));
        }
        Assert.False(gpu.IsService(new ServiceImage("NvOther", @"C:\Demo\other.exe", publisher), Packages));
        Assert.False(gpu.IsSystemFile(new SystemFileInfo(@"C:\Windows\System32\nvother.dll", publisher, false)));
    }

    [Fact]
    public void SystemFiles_CompanyAndWindowsProtection()
    {
        Assert.True(GpuVendorProfile.Nvidia.IsSystemFile(new SystemFileInfo(@"C:\Windows\System32\nvapi64.dll", "NVIDIA Corporation", false)));
        Assert.False(GpuVendorProfile.Nvidia.IsSystemFile(new SystemFileInfo(@"C:\Windows\System32\nvapi64.dll", "NVIDIA Corporation", true)), "Под защитой Windows");
        Assert.False(GpuVendorProfile.Nvidia.IsSystemFile(new SystemFileInfo(@"C:\Windows\System32\ntdll.dll", "Microsoft Corporation", false)));
        Assert.False(GpuVendorProfile.Nvidia.IsSystemFile(new SystemFileInfo(@"C:\Windows\System32\nvfake.dll", "Someone Else", false)));
    }

    [Fact]
    public void Folders_EmptyVariableIsRefused()
    {
        Assert.Null(DriverRemovalRules.ResolveFolder(@"{PF}\NVIDIA Corporation", _ => string.Empty));
        Assert.Null(DriverRemovalRules.ResolveFolder(@"{PF}\..\..", _ => @"C:\Program Files"));
        Assert.Equal(@"C:\Program Files\NVIDIA Corporation", DriverRemovalRules.ResolveFolder(@"{PF}\NVIDIA Corporation", _ => @"C:\Program Files"));
    }

    [Fact]
    public void SafeModeArguments_RoundTrip()
    {
        Assert.Equal("--ddu-safe nvidia --block-wu", DriverRemovalRules.SafeModeArguments(GpuVendor.Nvidia, true));
        Assert.Equal(GpuVendor.Amd, DriverRemovalRules.ParseVendor("amd"));
        Assert.Null(DriverRemovalRules.ParseVendor("other"));
    }
}
