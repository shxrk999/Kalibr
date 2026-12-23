namespace Kalibr.Core.Safety;

/// <summary>
/// То, что программа никогда не меняет: Bluetooth, печать, сканеры,
/// защита Windows, обновления, камера и микрофон.
/// </summary>
public static class ProtectedItems
{
    /// <summary>Классы устройств Bluetooth, печати и сканеров (Image).</summary>
    public static readonly IReadOnlySet<string> DeviceClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Bluetooth", "Printer", "PrintQueue", "WSDPrintDevice", "Dot4Print", "Image",
    };

    // В Enum у устройства нередко есть только ClassGUID. Имена классов в интерфейсе могут быть переведены.
    private static readonly HashSet<Guid> ProtectedClassIds =
    [
        new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974"), // Bluetooth
        new("4d36e979-e325-11ce-bfc1-08002be10318"), // Printer
        new("1ed2bbf9-11f0-4084-b21f-ad83a8e6dcdc"), // PrintQueue
        new("c30ecea0-11ef-4ef9-b02e-6af81e6e65c0"), // WSDPrintDevice
        new("49ce6ac8-6f86-11d2-b1e5-0080c72e74a2"), // Dot4Print
        new("6bdd1fc6-810f-11d0-bec7-08002be2092f"), // Image
    ];

    /// <summary>Службы и драйверы Bluetooth и печати.</summary>
    public static readonly IReadOnlySet<string> BluetoothAndPrintServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Драйверы Bluetooth, USB-печать и диспетчер печати
        "BTHUSB", "BthEnum", "BthLEEnum", "BthA2dp", "BthHFEnum", "RFCOMM", "BthMini", "usbprint", "WSDPrint", "Spooler",

        // Остальные службы Bluetooth и печати Windows
        "bthserv", "BTAGService", "BthAvctpSvc", "BthPan", "HidBth", "BluetoothUserService",
        "PrintNotify", "PrintWorkflowUserSvc", "PrintDeviceConfigurationService", "PrintScanBrokerService", "StiSvc",
    };

    /// <summary>Защита, обновления, шифрование, камера, микрофон и радио — не отключаются.</summary>
    public static readonly IReadOnlySet<string> SystemCriticalServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Защитник и безопасность Windows
        "WinDefend", "WdNisSvc", "WdNisDrv", "WdFilter", "WdBoot", "MDCoreSvc", "Sense", "SecurityHealthService", "wscsvc",
        "mpssvc", "BFE", "SgrmBroker",

        // Центр обновления
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "DoSvc", "TrustedInstaller",

        // Шифрование
        "BDESVC",

        // Камера, микрофон и звук, радио
        "FrameServer", "FrameServerMonitor", "Audiosrv", "AudioEndpointBuilder", "RmSvc",
    };

    /// <summary>Встроенные приложения, которые никогда не удаляются.</summary>
    public static readonly IReadOnlySet<string> NeverRemoveApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.WindowsStore",            // Microsoft Store
        "Microsoft.StorePurchaseApp",
        "Microsoft.GamingApp",               // Xbox
        "Microsoft.XboxGamingOverlay",       // Game Bar
        "Microsoft.XboxGameOverlay",
        "Microsoft.XboxIdentityProvider",    // вход в Xbox для игр
        "Microsoft.Xbox.TCUI",
        "Microsoft.XboxSpeechToTextOverlay",
        "Microsoft.GamingServices",          // Gaming Services
        "Microsoft.YourPhone",               // Связь с телефоном
        "Microsoft.Windows.Photos",          // Фотографии
        "Microsoft.WindowsCalculator",       // Калькулятор
        "Microsoft.WindowsNotepad",          // Блокнот
        "Microsoft.Paint",                   // Paint (Paint 3D — это Microsoft.MSPaint)
        "Microsoft.DesktopAppInstaller",     // winget
        "Microsoft.VCLibs.140.00",
        "Microsoft.UI.Xaml.2.8",
        "Microsoft.WindowsAppRuntime.1.5",
    };

    public static bool IsProtectedDeviceClass(string? deviceClass) =>
        deviceClass != null && (DeviceClasses.Contains(deviceClass.Trim()) ||
            (Guid.TryParse(deviceClass, out Guid id) && ProtectedClassIds.Contains(id)));

    /// <summary>Учитывает пользовательские службы вида «BluetoothUserService_1a2b3c».</summary>
    public static bool IsProtectedService(string serviceName)
    {
        string name = BaseServiceName(serviceName);
        return BluetoothAndPrintServices.Contains(name) || SystemCriticalServices.Contains(name);
    }

    public static bool IsNeverRemoveApp(string packageName) => NeverRemoveApps.Contains(packageName.Trim());

    /// <summary>Имя пользовательской службы без суффикса сеанса.</summary>
    public static string BaseServiceName(string serviceName)
    {
        string name = serviceName.Trim();
        int i = name.LastIndexOf('_');
        if (i > 0 && i < name.Length - 1 && name[(i + 1)..].All(Uri.IsHexDigit))
        {
            return name[..i];
        }

        return name;
    }
}
