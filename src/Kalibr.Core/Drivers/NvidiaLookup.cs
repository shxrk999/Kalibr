using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kalibr.Core.Hardware;

namespace Kalibr.Core.Drivers;

public sealed record NvProduct(string Name, int Psid, int Pfid, string SeriesName);

public sealed record NvRelease(string Version, string Name, string Url, string Date, IReadOnlyList<string> Products);

public enum DriverCheckOutcome
{
    UpToDate,
    UpdateAvailable,
    NotFound,
    DowngradeAvailable,
}

public sealed record DriverCheck(DriverCheckOutcome Outcome, NvRelease? Release, string Message);

/// <summary>
/// Подбор драйвера NVIDIA через сервис nvidia.com (AjaxDriverService DriverManualLookup, справочник lookupValueSearch).
/// Драйвер предлагается, только если модель есть в списке поддерживаемых этим драйвером.
/// </summary>
public static partial class NvidiaLookup
{
    public const string LookupValues = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx";
    public const string LookupBase =
        "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        "?func=DriverManualLookup&osID=57&languageCode=1033&beta=0&dltype=-1&dch=1&qnf=0&sort1=0&numberOfResults=1";

    /// <summary>Известные выпуски «GeForce Security Update» для Maxwell, Pascal и Volta (us.download.nvidia.com).</summary>
    public static readonly string[] KnownSecurityReleases = { "582.28" };

    public static string SecurityReleaseUrl(string version) =>
        $"https://us.download.nvidia.com/Windows/{version}/{version}-desktop-win10-win11-64bit-international-dch-whql.exe";

    /// <summary>GTX 10, GTX 900 и Volta: Game Ready для них больше нет — опрашиваются все варианты параметров.</summary>
    public static bool IsLegacy(GpuFamily family) => family is GpuFamily.NvidiaGtx10 or GpuFamily.NvidiaGtx900 or GpuFamily.NvidiaVolta;

    /// <summary>«NVIDIA GeForce GTX 1050 Ti» → «GEFORCE GTX 1050 TI».</summary>
    public static string Normalize(string name)
    {
        string n = Spaces().Replace(name.Trim(), " ");
        if (n.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase))
        {
            n = n[7..];
        }

        return n.ToUpperInvariant();
    }

    /// <summary>Продукты из справочника (TypeID=3) и серии (TypeID=2).</summary>
    public static IReadOnlyList<NvProduct> ParseProducts(string productsXml, string seriesXml)
    {
        var series = XDocument.Parse(seriesXml).Descendants("LookupValue")
            .ToDictionary(v => (string?)v.Element("Value") ?? string.Empty, v => (string?)v.Element("Name") ?? string.Empty);
        return XDocument.Parse(productsXml).Descendants("LookupValue")
            .Select(v => new
            {
                Name = (string?)v.Element("Name") ?? string.Empty,
                Parent = (string?)v.Attribute("ParentID") ?? string.Empty,
                Value = (string?)v.Element("Value") ?? string.Empty,
            })
            .Where(v => int.TryParse(v.Parent, out _) && int.TryParse(v.Value, out _))
            .Select(v => new NvProduct(v.Name, int.Parse(v.Parent, CultureInfo.InvariantCulture), int.Parse(v.Value, CultureInfo.InvariantCulture), series.GetValueOrDefault(v.Parent, string.Empty)))
            .ToArray();
    }

    /// <summary>Продукт по имени видеокарты; для ноутбука — из серии «Notebooks», для настольного ПК — не из неё.</summary>
    public static NvProduct? FindProduct(string gpuName, IEnumerable<NvProduct> products, bool laptop)
    {
        string target = Normalize(gpuName);
        var matches = products.Where(p => Normalize(p.Name) == target).ToList();
        return matches.FirstOrDefault(p => IsNotebook(p.SeriesName) == laptop) ?? matches.FirstOrDefault();
    }

    public static IReadOnlyList<string> LookupUrls(NvProduct product, bool legacy)
    {
        string Url(int whql, int crd) => $"{LookupBase}&psid={product.Psid}&pfid={product.Pfid}&isWHQL={whql}&upCRD={crd}";
        return legacy
            ? new[] { Url(1, 0), Url(0, 0), Url(1, 1), Url(0, 1) }
            : new[] { Url(1, 0) };
    }

    /// <summary>Ответ DriverManualLookup → выпуск (строки в ответе закодированы как в URL).</summary>
    public static NvRelease? ParseRelease(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("IDS", out JsonElement ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() == 0 ||
                !ids[0].TryGetProperty("downloadInfo", out JsonElement info))
            {
                return null;
            }

            string Get(string name) => info.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? Uri.UnescapeDataString(e.GetString() ?? string.Empty) : string.Empty;
            var products = new List<string>();
            if (info.TryGetProperty("series", out JsonElement series) && series.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement s in series.EnumerateArray())
                {
                    if (s.TryGetProperty("products", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement p in list.EnumerateArray())
                        {
                            if (p.TryGetProperty("productName", out JsonElement n) && n.GetString() is string name)
                            {
                                products.Add(Uri.UnescapeDataString(name));
                            }
                        }
                    }
                }
            }

            string version = Get("Version");
            string url = Get("DownloadURL");
            return version.Length == 0 || url.Length == 0 ? null : new NvRelease(version, Get("Name"), url, Get("ReleaseDateTime"), products);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool Supports(NvRelease release, string gpuName)
    {
        string target = Normalize(gpuName);
        return release.Products.Any(p => Normalize(p) == target);
    }

    /// <summary>
    /// Самый новый выпуск, который поддерживает эту карту. Для старых карт дополнительно — известные выпуски Security Update
    /// (securityAvailable — какие из них есть на сервере NVIDIA).
    /// </summary>
    public static DriverCheck Choose(IEnumerable<NvRelease> releases, string gpuName, string? installedVersion, bool legacy, IEnumerable<string> securityAvailable)
    {
        NvRelease? best = releases.Where(r => Supports(r, gpuName)).OrderByDescending(r => VersionKey(r.Version)).FirstOrDefault();
        if (legacy)
        {
            foreach (string v in securityAvailable.Where(v => best == null || VersionKey(v) > VersionKey(best.Version)))
            {
                best = new NvRelease(v, "GeForce Security Update Driver", SecurityReleaseUrl(v), string.Empty, best?.Products ?? Array.Empty<string>());
            }
        }

        if (best == null)
        {
            return new DriverCheck(DriverCheckOutcome.NotFound, null, "Сервис NVIDIA не нашёл драйвер, который поддерживает эту видеокарту");
        }

        if (installedVersion != null && VersionKey(installedVersion) >= VersionKey(best.Version))
        {
            return new DriverCheck(DriverCheckOutcome.UpToDate, best, $"Установлена последняя версия {installedVersion}");
        }

        return new DriverCheck(DriverCheckOutcome.UpdateAvailable, best, $"Доступна версия {best.Version} ({best.Name})");
    }

    /// <summary>Ключи установщика: «-s -noreboot» без окон, «-clean» — чистая установка.</summary>
    public static string InstallerArguments(bool clean, bool silent)
    {
        var args = new List<string>();
        if (silent)
        {
            args.Add("-s");
            args.Add("-noreboot");
        }

        if (clean)
        {
            args.Add("-clean");
        }

        return string.Join(' ', args);
    }

    private static decimal VersionKey(string v) => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) ? d : 0;

    private static bool IsNotebook(string series) => series.Contains("Notebook", StringComparison.OrdinalIgnoreCase) || series.Contains("Laptop", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
