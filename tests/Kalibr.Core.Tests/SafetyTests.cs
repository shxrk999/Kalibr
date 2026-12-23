using Kalibr.Core.Registry;
using Kalibr.Core.Safety;
using Kalibr.Core.Tweaks;

namespace Kalibr.Core.Tests;

public class SafetyTests
{
    [Theory]
    [InlineData(@"HKLM\SYSTEM\ControlSet001\Services\Spooler", "Start")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\BluetoothUserService_abc123\Parameters", "Test")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e979-e325-11ce-bfc1-08002be10318}\0001", "Test")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\Demo", "Test")]
    [InlineData(@"HKCU\Printers\Connections", "Test")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware")]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring")]
    [InlineData(@"HKLM\SYSTEM\ControlSet001\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled")]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", "Value")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone", "Value")]
    [InlineData(@"HKU\S-1-5-21-1-2-3-1001\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{abc}", "TcpAckFrequency")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Enum\PCI\VEN_10DE\x\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties", "MSISupported")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\game.exe\PerfOptions", "CpuPriorityClass")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\app.exe\PerfOptions", "IoPriority")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\app.exe\PerfOptions", "PagePriority")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio", "Priority")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category")]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen")]
    public void ForbiddenRegistry_IsDetected(string key, string name)
    {
        Assert.True(SafetyGuard.IsForbiddenRegistry(key, name));
    }

    [Fact]
    public void GameModeRequiresExplicitSelection()
    {
        Assert.False(Assert.IsType<GameModeTweak>(TweakCatalog.Find("game-mode")).IsRecommended(null!));
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value")]
    [InlineData(@"HKCU\System\GameConfigStore", "GameDVR_Enabled")]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed")]
    public void AllowedRegistry_IsNotBlocked(string key, string name)
    {
        Assert.False(SafetyGuard.IsForbiddenRegistry(key, name));
    }

    [Theory]
    [InlineData("Bluetooth", true)]
    [InlineData("printer", true)]
    [InlineData("Image", true)]
    [InlineData("Net", false)]
    [InlineData(null, false)]
    public void DeviceClasses(string? cls, bool expected)
    {
        Assert.Equal(expected, ProtectedItems.IsProtectedDeviceClass(cls));
    }

    [Theory]
    [InlineData("{E0CBF06C-CD8B-4647-BB8A-263B43F0F974}")]
    [InlineData("4d36e979-e325-11ce-bfc1-08002be10318")]
    [InlineData("{1ed2bbf9-11f0-4084-b21f-ad83a8e6dcdc}")]
    [InlineData("{6bdd1fc6-810f-11d0-bec7-08002be2092f}")]
    [InlineData("{c30ecea0-11ef-4ef9-b02e-6af81e6e65c0}")]
    [InlineData("{49ce6ac8-6f86-11d2-b1e5-0080c72e74a2}")]
    public void ProtectedDeviceUsesClassGuidEvenWhenTextIsMissingOrWrong(string classId)
    {
        const string key = @"HKLM\SYSTEM\CurrentControlSet\Enum\USB\Demo\01";
        var registry = new FakeRegistry();
        registry.SetValue(key, "ClassGUID", RegValue.Str(classId));
        Assert.True(DevicePowerTweak.IsProtected(registry, key));
        registry.SetValue(key, "Class", RegValue.Str("USB"));
        Assert.True(DevicePowerTweak.IsProtected(registry, key));
    }

    [Fact]
    public void UnknownHardwareIsSkippedAndAllProtectedServicesWinOverDeviceClass()
    {
        const string key = @"HKLM\SYSTEM\CurrentControlSet\Enum\USB\Demo\01";
        var registry = new FakeRegistry();
        Assert.True(DevicePowerTweak.IsProtected(registry, key));
        registry.SetValue(key, "Class", RegValue.Str("USB"));
        Assert.False(DevicePowerTweak.IsProtected(registry, key));
        foreach (string service in ProtectedItems.BluetoothAndPrintServices)
        {
            registry.SetValue(key, "Service", RegValue.Str(service));
            Assert.True(DevicePowerTweak.IsProtected(registry, key), service);
        }
    }

    [Theory]
    [InlineData("BluetoothUserService_1a2b3", "BluetoothUserService")]
    [InlineData("WpnUserService_7c41e", "WpnUserService")]
    [InlineData("DiagTrack", "DiagTrack")]
    [InlineData("diagnosticshub.standardcollector.service", "diagnosticshub.standardcollector.service")]
    public void BaseServiceName(string name, string expected)
    {
        Assert.Equal(expected, ProtectedItems.BaseServiceName(name));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore", true)]
    [InlineData("Microsoft.Paint", true)]
    [InlineData("Microsoft.MSPaint", false)] // Paint 3D удаляется
    [InlineData("Microsoft.XboxApp", false)]  // старый Xbox Console Companion удаляется
    [InlineData("Microsoft.GamingApp", true)]
    public void NeverRemoveApps(string package, bool expected)
    {
        Assert.Equal(expected, ProtectedItems.IsNeverRemoveApp(package));
    }

    [Fact]
    public void Combine_EmptyBase_ReturnsNull()
    {
        Assert.Null(SafePath.Combine(string.Empty, "Temp"));
        Assert.Null(SafePath.Combine(null, "Temp"));
        Assert.Null(SafePath.Combine("relative", "Temp"));
    }

    [Fact]
    public void Combine_EscapingBase_ReturnsNull()
    {
        Assert.Equal(@"C:\Temp", SafePath.Combine(@"C:\", "Temp"));
        Assert.False(SafePath.IsSafeToClean(SafePath.Combine(@"C:\"), out _));
        Assert.Null(SafePath.Combine(@"C:\Users\a\AppData\Local", @"..\..\.."));
        Assert.Equal(@"C:\Users\a\AppData\Local\Temp", SafePath.Combine(@"C:\Users\a\AppData\Local\", "Temp"));
    }

    [Theory]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:", false)]
    [InlineData(@"\Temp", false)]
    [InlineData(@"D:\", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"C:\Windows\", false)]
    [InlineData(@"C:\Users", false)]
    [InlineData(@"C:\Windows\Temp", true)]
    [InlineData(@"C:\Windows\SoftwareDistribution\Download", true)]
    public void IsSafeToClean(string path, bool expected)
    {
        string[] forbidden = { @"C:\Windows", @"C:\Users", @"C:\Program Files" };
        Assert.Equal(expected, SafePath.IsSafeToClean(path, forbidden, out _));
    }

    [Fact]
    public void RegPath_NormalizesHives()
    {
        Assert.Equal(@"HKLM\SOFTWARE\X", RegPath.Normalize(@"HKEY_LOCAL_MACHINE\\SOFTWARE\X\"));
        Assert.Equal(@"HKCU\a", RegPath.Normalize("hkcu/a"));
        Assert.Throws<ArgumentException>(() => RegPath.Normalize(@"HKXX\a"));
    }
}
