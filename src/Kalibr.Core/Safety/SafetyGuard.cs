using System.Text.RegularExpressions;
using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;

namespace Kalibr.Core.Safety;

/// <summary>
/// Последний рубеж: даже если в описании настройки ошибка, изменения в запрещённых местах не выполняются.
/// </summary>
public static partial class SafetyGuard
{
    private static readonly RegistryRule[] RegistryRules =
    {
        new(@"HKLM\SYSTEM\CurrentControlSet\Control\Print"),
        new(@"HKCU\Printers"),
        // UAC
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", "ConsentPromptBehaviorAdmin", "ConsentPromptBehaviorUser", "PromptOnSecureDesktop", "FilterAdministratorToken", "EnableInstallerDetection", "EnableVirtualization"),

        // Защитник Windows
        new(@"HKLM\SOFTWARE\Microsoft\Windows Defender"),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows Defender"),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows Defender Security Center"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows Defender Security Center"),

        // SmartScreen
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen", "ShellSmartScreenLevel"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation", "PreventOverride"),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Edge", "SmartScreenEnabled", "SmartScreenPuaEnabled"),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\MicrosoftEdge\PhishingFilter"),

        // «Целостность памяти» и VBS
        new(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard"),

        // Шифрование
        new(@"HKLM\SOFTWARE\Policies\Microsoft\FVE"),
        new(@"HKLM\SYSTEM\CurrentControlSet\Control\BitLocker"),

        // Центр обновления: сами обновления не выключаются
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", "AUOptions", "UseWUServer"),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DisableWindowsUpdateAccess", "SetDisableUXWUAccess", "DoNotConnectToWindowsUpdateInternetLocations", "WUServer", "WUStatusServer"),

        // Камера, микрофон, Bluetooth, радио, файлы и запись экрана остаются доступными приложениям
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\bluetooth"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\bluetooth"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\bluetoothSync"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\bluetoothSync"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\radios"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\radios"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\broadFileSystemAccess"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\broadFileSystemAccess"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\documentsLibrary"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\documentsLibrary"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\picturesLibrary"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\picturesLibrary"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\videosLibrary"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\videosLibrary"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\graphicsCaptureProgrammatic"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\graphicsCaptureProgrammatic"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\graphicsCaptureWithoutBorder"),
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\graphicsCaptureWithoutBorder"),

        // На Windows 11 значение 0 включает «Не беспокоить»
        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED"),

        // Защищённые параметры планировщика и TCP
        new(@"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation"),
        new(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", "Priority", "GPU Priority", "Scheduling Category"),
        new(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", "TcpAckFrequency", "TCPNoDelay", "TcpDelAckTicks"),
        new(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "TcpAckFrequency", "TCPNoDelay", "TcpDelAckTicks"),
    };

    /// <summary>Запрещённые фрагменты пути независимо от корня: MSI-режим, приоритет процессов игр.</summary>
    private static readonly (string Fragment, string? Name)[] ForbiddenFragments =
    {
        (@"\Interrupt Management\MessageSignaledInterruptProperties", "MSISupported"),
        (@"\Image File Execution Options\", null),
    };

    /// <summary>Бросает SafetyViolationException, если изменение запрещено правилами программы.</summary>
    public static void Ensure(IChange change)
    {
        if (change.Kind.Equals(RegistryValueChange.KindName, StringComparison.OrdinalIgnoreCase))
        {
            (string keyPath, string name) = RegPath.ParseValueTarget(change.Target);
            if (IsForbiddenRegistry(keyPath, name))
            {
                throw new SafetyViolationException($"Параметр {keyPath}\\{name} программа не меняет");
            }
        }
        else if (change.Kind.Equals(ServiceDisableChange.KindName, StringComparison.OrdinalIgnoreCase))
        {
            if (ProtectedItems.IsProtectedService(change.Target))
            {
                throw new SafetyViolationException($"Службу {change.Target} программа не меняет");
            }
        }
    }

    public static bool IsForbiddenRegistry(string keyPath, string name)
    {
        string key = CanonicalKey(keyPath);
        const string services = @"HKLM\SYSTEM\CurrentControlSet\Services\";
        const string classes = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\";
        if (key.StartsWith(services, StringComparison.OrdinalIgnoreCase) &&
            ProtectedItems.IsProtectedService(key[services.Length..].Split('\\', 2)[0]))
        {
            return true;
        }
        if (key.StartsWith(classes, StringComparison.OrdinalIgnoreCase) &&
            ProtectedItems.IsProtectedDeviceClass(key[classes.Length..].Split('\\', 2)[0]))
        {
            return true;
        }
        foreach (RegistryRule rule in RegistryRules)
        {
            if (rule.Matches(key, name))
            {
                return true;
            }
        }

        foreach ((string fragment, string? valueName) in ForbiddenFragments)
        {
            if (key.Contains(fragment, StringComparison.OrdinalIgnoreCase) &&
                (valueName == null || valueName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>ControlSet001 и HKU\&lt;SID&gt; приводятся к CurrentControlSet и HKCU.</summary>
    private static string CanonicalKey(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        key = ControlSetRegex().Replace(key, @"HKLM\SYSTEM\CurrentControlSet");
        key = UserHiveRegex().Replace(key, "HKCU");
        return key;
    }

    [GeneratedRegex(@"^HKLM\\SYSTEM\\ControlSet\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex ControlSetRegex();

    [GeneratedRegex(@"^HKU\\S-1-5-21-[\d-]+(?!_Classes)(?=\\|$)", RegexOptions.IgnoreCase)]
    private static partial Regex UserHiveRegex();

    private sealed class RegistryRule
    {
        private readonly string prefix;
        private readonly HashSet<string>? names;

        public RegistryRule(string prefix, params string[] names)
        {
            this.prefix = RegPath.Normalize(prefix);
            this.names = names.Length == 0 ? null : new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        public bool Matches(string key, string name)
        {
            bool underPrefix = key.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                               key.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase);
            return underPrefix && (names == null || names.Contains(name));
        }
    }
}
