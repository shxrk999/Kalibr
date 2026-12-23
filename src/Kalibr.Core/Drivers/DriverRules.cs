using System.Text.RegularExpressions;

namespace Kalibr.Core.Drivers;

/// <summary>Выбор .inf для сетевой карты из распакованного драйвера.</summary>
public static partial class InfSelector
{
    /// <summary>
    /// .inf, где есть «VEN_xxxx&amp;DEV_yyyy» карты и раздел NTamd64. Предпочтение — папке под текущую Windows (WIN11 или WIN10).
    /// </summary>
    public static string? Select(IEnumerable<(string Path, string Text)> infs, string venDev, bool windows11)
    {
        var candidates = infs
            .Where(i => i.Text.Contains(venDev, StringComparison.OrdinalIgnoreCase) && i.Text.Contains("NTamd64", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Path)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        Regex preferred = windows11 ? Win11() : Win10();
        return candidates
            .OrderByDescending(p => preferred.IsMatch(p))
            .ThenBy(p => p.Count(c => c == '\\' || c == '/'))
            .ThenBy(p => p.Length)
            .First();
    }

    /// <summary>«PCI\VEN_10EC&amp;DEV_8168&amp;SUBSYS_…» → «VEN_10EC&amp;DEV_8168».</summary>
    public static string? VenDev(string? pnpDeviceId)
    {
        Match m = VenDevRegex().Match(pnpDeviceId ?? string.Empty);
        return m.Success ? m.Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"(^|[\\/_\-\s])(WIN11|Win11|W11|Windows ?11)([\\/_\-\s]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Win11();

    [GeneratedRegex(@"(^|[\\/_\-\s])(WIN10|Win10|W10|Windows ?10)([\\/_\-\s]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Win10();

    [GeneratedRegex(@"VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex VenDevRegex();
}

public sealed record VendorSite(string Title, string Url);

/// <summary>Официальные страницы драйверов.</summary>
public static partial class VendorSites
{
    public static readonly VendorSite Nvidia = new("NVIDIA", "https://www.nvidia.com/en-us/drivers/");
    public static readonly VendorSite Amd = new("AMD (автоопределение)", "https://www.amd.com/en/support/download/drivers.html");
    public static readonly VendorSite Intel = new("Intel", "https://www.intel.com/content/www/us/en/support/intel-driver-support-assistant.html");
    public static readonly VendorSite Realtek = new("Realtek", "https://www.realtek.com/Download/List?cate_id=584");
    public static readonly VendorSite IntelEthernet = new("Intel", "https://www.intel.com/content/www/us/en/download/18293/intel-network-adapter-driver-for-windows-10.html");
    public static readonly VendorSite Killer = new("Killer", "https://www.intel.com/content/www/us/en/download/19779/intel-killer-performance-suite.html");

    public static IReadOnlyList<VendorSite> Official { get; } = new[] { Nvidia, Amd, Intel, Realtek };

    /// <summary>Сайт драйвера проводной сетевой карты по коду производителя (VEN).</summary>
    public static VendorSite? ForNic(string? venDev, string? name)
    {
        string v = venDev?.ToUpperInvariant() ?? string.Empty;
        if ((name ?? string.Empty).Contains("Killer", StringComparison.OrdinalIgnoreCase) || v.StartsWith("VEN_1969", StringComparison.Ordinal))
        {
            return Killer;
        }

        if (v.StartsWith("VEN_10EC", StringComparison.Ordinal))
        {
            return Realtek;
        }

        return v.StartsWith("VEN_8086", StringComparison.Ordinal) ? IntelEthernet : null;
    }

    /// <summary>Китайские платы X99 без сайта с драйверами.</summary>
    private static readonly string[] ChineseX99 = { "HUANANZHI", "JINGSHA", "MACHINIST", "ATERMITER", "KLLISRE", "QIYIDA", "ZSUS", "SZMZ", "JGINYUE", "SOYO" };

    private static readonly string[] Placeholders = { "Default string", "To be filled by O.E.M.", "System Product Name", "Not Applicable", "Base Board Product Name" };

    /// <summary>Страница драйверов платы или ноутбука; null в Url — сайта нет (причина в Note).</summary>
    public static BoardSite ForBoard(string manufacturer, string model, bool laptop, string systemManufacturer, string systemModel)
    {
        string vendor = (laptop ? systemManufacturer : manufacturer).Trim();
        string m = (laptop ? systemModel : model).Trim();
        if (ChineseX99.Any(c => vendor.Contains(c, StringComparison.OrdinalIgnoreCase) || m.Contains(c, StringComparison.OrdinalIgnoreCase)))
        {
            return new BoardSite(vendor, null, null, "У этой платы нет официального сайта с драйверами. Используйте поиск драйверов через Windows Update выше.");
        }

        if (string.IsNullOrWhiteSpace(m) || Placeholders.Any(p => m.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            return new BoardSite(vendor, null, null, "Модель платы не указана производителем. Используйте поиск драйверов через Windows Update выше.");
        }

        string q = Uri.EscapeDataString(m);
        string dashed = Dashes().Replace(m.Trim(), "-");
        string v = vendor.ToUpperInvariant();
        if (v.StartsWith("MICRO-STAR", StringComparison.Ordinal) || v.StartsWith("MSI", StringComparison.Ordinal))
        {
            return laptop
                ? new BoardSite("MSI", $"https://www.msi.com/Laptop/{dashed}/support", $"https://www.msi.com/search/{q}", null)
                : new BoardSite("MSI", $"https://www.msi.com/Motherboard/{dashed}/support", $"https://www.msi.com/search/{q}", null);
        }

        if (v.StartsWith("ASUS", StringComparison.Ordinal))
        {
            return new BoardSite("ASUS", $"https://www.asus.com/supportonly/{q}/helpdesk_download/", $"https://www.asus.com/support/search-result/?searchKey={q}", null);
        }

        if (v.StartsWith("GIGABYTE", StringComparison.Ordinal))
        {
            return new BoardSite("Gigabyte", null, $"https://www.gigabyte.com/Search?kw={q}", null);
        }

        if (v.StartsWith("ASROCK", StringComparison.Ordinal))
        {
            return new BoardSite("ASRock", null, $"https://www.asrock.com/support/index.asp?cat=Download&Model={q}", null);
        }

        if (v.StartsWith("LENOVO", StringComparison.Ordinal))
        {
            return new BoardSite("Lenovo", "https://pcsupport.lenovo.com/", null, null);
        }

        if (v.StartsWith("HP", StringComparison.Ordinal) || v.StartsWith("HEWLETT", StringComparison.Ordinal))
        {
            return new BoardSite("HP", "https://support.hp.com/drivers", null, null);
        }

        if (v.StartsWith("DELL", StringComparison.Ordinal))
        {
            return new BoardSite("Dell", "https://www.dell.com/support/home", null, null);
        }

        if (v.StartsWith("ACER", StringComparison.Ordinal))
        {
            return new BoardSite("Acer", "https://www.acer.com/support", null, null);
        }

        return new BoardSite(vendor, null, null, "Официальный сайт этого производителя программе не известен. Используйте поиск драйверов через Windows Update выше.");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Dashes();
}

/// <summary>Страница драйверов платы: модель (Url), поиск по сайту (SearchUrl) или причина, почему сайта нет (Note).</summary>
public sealed record BoardSite(string Vendor, string? Url, string? SearchUrl, string? Note)
{
    /// <summary>Какую страницу открыть: «не найдено» (404) на странице модели — поиск по сайту.</summary>
    public string? Choose(int? modelStatus) => Url == null ? SearchUrl : modelStatus == 404 && SearchUrl != null ? SearchUrl : Url;
}

/// <summary>Строка списка устройств.</summary>
public sealed record DeviceRow(string Name, string Type, string Version, string Date, string Provider, string? Problem);

public static class DeviceRules
{
    /// <summary>Коды диспетчера устройств, которые не показываются: 22 — отключено, 45 — не подключено.</summary>
    public static bool IsSkipped(int errorCode) => errorCode is 22 or 45;

    public static string? Problem(int errorCode) => errorCode switch
    {
        0 => null,
        28 => "нет драйвера",
        _ => $"ошибка (код {errorCode})",
    };

    /// <summary>Даты до 1990 года не показываются (заглушки в драйверах).</summary>
    public static string DateText(DateTime? date) => date is DateTime d && d.Year >= 1990 ? d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>Классы устройств, драйверы которых стоит проверить.</summary>
    public static readonly IReadOnlyDictionary<string, string> Classes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Net"] = "Сеть",
        ["MEDIA"] = "Звук",
        ["System"] = "Чипсет",
        ["Bluetooth"] = "Bluetooth",
        ["SDHost"] = "Кардридер",
        ["HDC"] = "Контроллер дисков",
        ["SCSIAdapter"] = "Контроллер дисков",
        ["USB"] = "USB",
        ["Biometric"] = "Биометрия",
        ["Display"] = "Видеокарта",
    };
}
