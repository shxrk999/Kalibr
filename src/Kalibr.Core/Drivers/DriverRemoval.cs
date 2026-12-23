using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kalibr.Core.Hardware;
using Kalibr.Core.Safety;

namespace Kalibr.Core.Drivers;

public enum RemovalKind
{
    Service,
    Device,
    DriverPackage,
    SystemFile,
    Folder,
    RegistryKey,
    ShaderCache,
}

/// <summary>Что будет удалено.</summary>
public sealed record RemovalItem(RemovalKind Kind, string Target, string Title);

public sealed record RemovalPlan(GpuVendor Vendor, IReadOnlyList<RemovalItem> Items, IReadOnlyList<string> Warnings)
{
    public bool CanExecuteFor(GpuVendor confirmed) =>
        Vendor == confirmed && Vendor is GpuVendor.Nvidia or GpuVendor.Amd or GpuVendor.Intel &&
        Warnings.Count == 0 && Items.Count > 0 &&
        Items.All(i => !string.IsNullOrWhiteSpace(i.Target) && Enum.IsDefined(i.Kind) &&
            (i.Kind != RemovalKind.Service || !ProtectedItems.IsProtectedService(i.Target)));

    /// <summary>Порядок обнаружения может меняться. Состав и версии пакетов должны совпадать.</summary>
    public string ConfirmationId()
    {
        var sorted = Items.OrderBy(i => i.Kind).ThenBy(i => i.Target, StringComparer.Ordinal).ThenBy(i => i.Title, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Vendor, Items = sorted })));
    }

    public bool CanResumeFor(GpuVendor confirmed, string? confirmationId) =>
        CanExecuteFor(confirmed) && ConfirmationId() == confirmationId;

    public IEnumerable<RemovalItem> Of(RemovalKind kind) => Items.Where(i => i.Kind == kind);

    public static string KindTitle(RemovalKind kind) => kind switch
    {
        RemovalKind.Service => "Службы",
        RemovalKind.Device => "Устройства",
        RemovalKind.DriverPackage => "Пакеты драйверов в хранилище",
        RemovalKind.SystemFile => "Файлы драйвера в System32 и SysWOW64",
        RemovalKind.Folder => "Папки программ",
        RemovalKind.RegistryKey => "Разделы реестра",
        _ => "Кэш шейдеров",
    };
}

/// <summary>Пакет драйвера в хранилище (pnputil /enum-drivers /format xml).</summary>
public sealed record DriverPackage(string PublishedName, string OriginalName, string Provider, string ClassName, string Version);

/// <summary>Устройство (Win32_PnPEntity).</summary>
public sealed record PnpDevice(string InstanceId, string Name, string ClassName, string Manufacturer,
    string? ClassGuid = null, string? Service = null);

/// <summary>Служба: имя, путь к файлу, компания из свойств файла.</summary>
public sealed record ServiceImage(string Name, string ImagePath, string Company);

/// <summary>Файл в System32/SysWOW64: путь, компания, защищён ли защитой ресурсов Windows.</summary>
public sealed record SystemFileInfo(string Path, string Company, bool WindowsProtected);

/// <summary>Правила удаления драйвера видеокарты для производителя.</summary>
public sealed partial class GpuVendorProfile
{
    private GpuVendorProfile(GpuVendor vendor, string title, string venId, string company, Regex provider, Func<DriverPackage, bool> package, Func<PnpDevice, bool> device,
        Regex systemFile, string[] folders, string[] caches, string[] registryKeys, Regex uninstall)
    {
        Vendor = vendor;
        Title = title;
        VenId = venId;
        Company = company;
        ProviderRegex = provider;
        PackageRule = package;
        DeviceRule = device;
        SystemFileRegex = systemFile;
        Folders = folders;
        ShaderCaches = caches;
        RegistryKeys = registryKeys;
        UninstallRegex = uninstall;
    }

    public GpuVendor Vendor { get; }

    public string Title { get; }

    public string VenId { get; }

    /// <summary>Компания в свойствах файлов (CompanyName).</summary>
    public string Company { get; }

    private Regex ProviderRegex { get; }

    private Func<DriverPackage, bool> PackageRule { get; }

    private Func<PnpDevice, bool> DeviceRule { get; }

    private Regex SystemFileRegex { get; }

    /// <summary>Папки с подстановками {PF}, {PF86}, {PD}, {LAD}, {LALOW}, {AD}.</summary>
    public IReadOnlyList<string> Folders { get; }

    public IReadOnlyList<string> ShaderCaches { get; }

    public IReadOnlyList<string> RegistryKeys { get; }

    /// <summary>«Программы и компоненты»: издатель и название.</summary>
    private Regex UninstallRegex { get; }

    public static GpuVendorProfile Nvidia { get; } = new(
        GpuVendor.Nvidia, "NVIDIA", "VEN_10DE", "NVIDIA Corporation", NvidiaProvider(),
        p => p.ClassName.Equals("Display", StringComparison.OrdinalIgnoreCase) || NvidiaPackageName().IsMatch(p.OriginalName),
        d => IsDisplayOrAudio(d, "VEN_10DE") || (d.ClassName.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) && NvidiaProvider().IsMatch(d.Manufacturer)),
        NvidiaFile(),
        // Общие каталоги и Installer2 также используются другими продуктами NVIDIA.
        new[] { @"{PF}\NVIDIA Corporation\Display.NvContainer", @"{PF86}\NVIDIA Corporation\Display.NvContainer",
            @"{PD}\NVIDIA Corporation\Drs", @"{PD}\NVIDIA Corporation\NvProfileUpdaterPlugin" },
        new[] { @"{LAD}\NVIDIA\DXCache", @"{LAD}\NVIDIA\GLCache", @"{LALOW}\NVIDIA\DXCache",
            @"{LALOW}\NVIDIA\PerDriverVersion", @"{PD}\NVIDIA Corporation\NV_Cache" },
        new[] { @"HKLM\SOFTWARE\NVIDIA Corporation\NVDisplay.Container", @"HKLM\SOFTWARE\NVIDIA Corporation\Global\DrsPath",
            @"HKLM\SOFTWARE\NVIDIA Corporation\Global\NVTweak", @"HKCU\Software\NVIDIA Corporation\Global\NVTweak" },
        NvidiaUninstall());

    public static GpuVendorProfile Amd { get; } = new(
        GpuVendor.Amd, "AMD", "VEN_1002", "Advanced Micro Devices", AmdProvider(),
        p => p.ClassName.Equals("Display", StringComparison.OrdinalIgnoreCase) || AmdPackageName().IsMatch(p.OriginalName),
        d => IsDisplayOrAudio(d, "VEN_1002") ||
             (d.ClassName.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) && AmdProvider().IsMatch(d.Manufacturer) && AmdComponentName().IsMatch(d.Name)),
        AmdFile(),
        new[] { @"{PF}\ATI Technologies", @"{PF86}\ATI Technologies", @"{PF}\AMD\CNext", @"{PF}\AMD\CIM", @"{PF86}\AMD\CNext", @"{PD}\ATI", @"{PD}\AMD\CN", @"{LAD}\ATI", @"{AD}\ATI" },
        new[] { @"{LAD}\AMD\DxCache", @"{LAD}\AMD\DxcCache", @"{LAD}\AMD\GLCache", @"{LAD}\AMD\VkCache" },
        new[] { @"HKLM\SOFTWARE\ATI Technologies", @"HKLM\SOFTWARE\AMD\CN", @"HKLM\SOFTWARE\AMD\DVR", @"HKCU\Software\ATI", @"HKCU\Software\AMD\CN", @"HKCU\Software\AMD\DVR" },
        AmdUninstall());

    public static GpuVendorProfile Intel { get; } = new(
        GpuVendor.Intel, "Intel", "VEN_8086", "Intel Corporation", IntelProvider(),
        p => p.ClassName.Equals("Display", StringComparison.OrdinalIgnoreCase) || IntelPackageName().IsMatch(p.OriginalName),
        d => IsDisplayOrAudio(d, "VEN_8086") ||
             (d.ClassName.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) && IntelProvider().IsMatch(d.Manufacturer) && IntelGraphicsName().IsMatch(d.Name)),
        IntelFile(),
        Array.Empty<string>(),
        new[] { @"{LAD}\Intel\ShaderCache", @"{LALOW}\Intel\ShaderCache" },
        new[] { @"HKLM\SOFTWARE\Intel\Display", @"HKCU\Software\Intel\Display" },
        IntelUninstall());

    public static GpuVendorProfile For(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Amd => Amd,
        GpuVendor.Intel => Intel,
        GpuVendor.Nvidia => Nvidia,
        _ => throw new ArgumentOutOfRangeException(nameof(vendor), "Неизвестный производитель видеокарты."),
    };

    private static bool IsDisplayOrAudio(PnpDevice device, string vendor)
    {
        string id = device.InstanceId;
        if (device.ClassName.Equals("Display", StringComparison.OrdinalIgnoreCase))
        {
            return id.StartsWith(@"PCI\" + vendor + "&", StringComparison.OrdinalIgnoreCase);
        }

        return device.ClassName.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) &&
            id.StartsWith(@"HDAUDIO\FUNC_01&" + vendor + "&", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Пакеты драйверов видеокарты этого производителя (чипсет, сеть и прочее не затрагиваются).</summary>
    public bool IsPackage(DriverPackage p) =>
        ProviderRegex.IsMatch(p.Provider) && GraphicsPackageClasses.Contains(p.ClassName) && PackageRule(p);

    private static readonly HashSet<string> GraphicsPackageClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "MEDIA", "SoftwareComponent", "Extension",
    };

    public bool IsDevice(PnpDevice d) =>
        !string.IsNullOrWhiteSpace(d.InstanceId) && !ProtectedItems.IsProtectedDeviceClass(d.ClassName) &&
        !ProtectedItems.IsProtectedDeviceClass(d.ClassGuid) &&
        (d.Service == null || !ProtectedItems.IsProtectedService(d.Service)) && DeviceRule(d);

    /// <summary>Служба удаляемого пакета или известная служба дисплея NVIDIA.</summary>
    public bool IsService(ServiceImage s, IEnumerable<DriverPackage> packages)
    {
        if (ProtectedItems.IsProtectedService(s.Name))
        {
            return false;
        }

        bool inPackage = packages.Any(p => IsPackage(p) &&
            s.ImagePath.Contains($@"\FileRepository\{p.OriginalName}_", StringComparison.OrdinalIgnoreCase));
        return inPackage || (Vendor == GpuVendor.Nvidia && s.Company.StartsWith(Company, StringComparison.OrdinalIgnoreCase) &&
            (s.Name.Equals("nvlddmkm", StringComparison.OrdinalIgnoreCase) ||
             s.Name.Equals("NVDisplay.ContainerLocalSystem", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Файл в System32: имя как у файлов драйвера видеокарты, компания производителя, не под защитой Windows.</summary>
    public bool IsSystemFile(SystemFileInfo f) =>
        !f.WindowsProtected && f.Company.StartsWith(Company, StringComparison.OrdinalIgnoreCase) && SystemFileRegex.IsMatch(Path.GetFileName(f.Path));

    public bool IsUninstallEntry(string publisher, string displayName) => ProviderRegex.IsMatch(publisher) && UninstallRegex.IsMatch(displayName);

    [GeneratedRegex(@"^NVIDIA\b", RegexOptions.IgnoreCase)]
    private static partial Regex NvidiaProvider();

    [GeneratedRegex(@"^(nv_disp|nvhda|nvvad)", RegexOptions.IgnoreCase)]
    private static partial Regex NvidiaPackageName();

    [GeneratedRegex(@"^nv(api|cpl|cuda|cudadebugger|cuvid|encodeapi|fbc|ifr|ml|ofapi)(32|64)?\.dll$", RegexOptions.IgnoreCase)]
    private static partial Regex NvidiaFile();

    [GeneratedRegex(@"^NVIDIA\s+(Graphics Driver|Графический драйвер|HD Audio Driver|Аудиодрайвер HD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NvidiaUninstall();

    [GeneratedRegex(@"^(AMD|ATI|Advanced Micro Devices)", RegexOptions.IgnoreCase)]
    private static partial Regex AmdProvider();

    [GeneratedRegex(@"^(u\d|c\d|atihdw|amdfendr|amdafd)", RegexOptions.IgnoreCase)]
    private static partial Regex AmdPackageName();

    [GeneratedRegex(@"Radeon|Crash Defender|External Events|AMD Display|AMD Interface", RegexOptions.IgnoreCase)]
    private static partial Regex AmdComponentName();

    [GeneratedRegex(@"^(ati[a-z0-9]*|amdxc[a-z0-9]*|amdvlk[a-z0-9]*|amdocl[a-z0-9]*|amdenc[a-z0-9]*|amdgfx[a-z0-9]*|amdmf[a-z0-9]*|amdihk[a-z0-9]*)\.(dll|exe)$", RegexOptions.IgnoreCase)]
    private static partial Regex AmdFile();

    [GeneratedRegex(@"Radeon|AMD Software|Catalyst|AMD Settings|AMD Display|AMD Install Manager", RegexOptions.IgnoreCase)]
    private static partial Regex AmdUninstall();

    [GeneratedRegex(@"^Intel", RegexOptions.IgnoreCase)]
    private static partial Regex IntelProvider();

    [GeneratedRegex(@"^(iigd|igdlh|igcc|igfx|intcdaud|cui_|gfx)", RegexOptions.IgnoreCase)]
    private static partial Regex IntelPackageName();

    [GeneratedRegex(@"Graphics|Display Audio", RegexOptions.IgnoreCase)]
    private static partial Regex IntelGraphicsName();

    [GeneratedRegex(@"^(ig[a-z0-9]*|igfx[a-z0-9]*)\.(dll|exe)$", RegexOptions.IgnoreCase)]
    private static partial Regex IntelFile();

    [GeneratedRegex(@"Graphics", RegexOptions.IgnoreCase)]
    private static partial Regex IntelUninstall();
}

public static class DriverRemovalRules
{
    /// <summary>Пакеты из вывода «pnputil /enum-drivers /format xml».</summary>
    public static IReadOnlyList<DriverPackage> ParsePnputilXml(string xml)
    {
        XDocument doc = XDocument.Parse(xml);
        if (doc.Root?.Name != "PnpUtil" || doc.Root.Elements().Any(e => e.Name != "Driver"))
        {
            throw new InvalidOperationException("Неизвестный формат списка пакетов Windows.");
        }
        // Имя пакета в Windows 11 записано атрибутом: <Driver DriverName="oem4.inf">.
        var packages = doc.Root.Elements("Driver")
            .Select(d => new DriverPackage(
                (string?)d.Attribute("DriverName") ?? (string?)d.Element("DriverName") ?? string.Empty,
                (string?)d.Element("OriginalName") ?? string.Empty,
                (string?)d.Element("ProviderName") ?? string.Empty,
                (string?)d.Element("ClassName") ?? string.Empty,
                (string?)d.Element("DriverVersion") ?? string.Empty))
            .ToArray();
        if (packages.Any(p => !Regex.IsMatch(p.PublishedName, @"\Aoem[0-9]+\.inf\z", RegexOptions.IgnoreCase) ||
            string.IsNullOrWhiteSpace(p.OriginalName) || string.IsNullOrWhiteSpace(p.Provider) ||
            string.IsNullOrWhiteSpace(p.ClassName) || string.IsNullOrWhiteSpace(p.Version)) ||
            packages.Select(p => p.PublishedName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != packages.Length)
        {
            throw new InvalidOperationException("Не удалось однозначно определить все пакеты драйверов.");
        }
        return packages;
    }

    /// <summary>Подстановка папок; небезопасные (корень диска, системные папки) отбрасываются.</summary>
    public static string? ResolveFolder(string pattern, Func<string, string?> folder)
    {
        int close = pattern.IndexOf('}');
        if (!pattern.StartsWith('{') || close < 0)
        {
            return null;
        }

        string? baseDir = folder(pattern[1..close]);
        string? path = SafePath.Combine(baseDir, pattern[(close + 1)..].TrimStart('\\'));
        return path != null && SafePath.IsSafeToClean(path, out _) ? path : null;
    }

    /// <summary>Аргументы для запуска в безопасном режиме: «--ddu-safe nvidia --block-wu».</summary>
    public static string SafeModeArguments(GpuVendor vendor, bool blockWindowsUpdate) =>
        $"--ddu-safe {vendor.ToString().ToLowerInvariant()}" + (blockWindowsUpdate ? " --block-wu" : string.Empty);

    public static GpuVendor? ParseVendor(string? text) => text?.ToLowerInvariant() switch
    {
        "nvidia" => GpuVendor.Nvidia,
        "amd" => GpuVendor.Amd,
        "intel" => GpuVendor.Intel,
        _ => null,
    };
}
