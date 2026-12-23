namespace Kalibr.Core.Drivers;

/// <summary>Версии из Astro Crew Stuff. Модели сверены со списками поддерживаемых продуктов NVIDIA.</summary>
public static class NvidiaDriverCatalog
{
    private static readonly string[] Desktop = Models("RTX ",
        "5090 D V2,5090 D,5090,5080,5070 TI,5070,5060 TI,5060,5050," +
        "4090 D,4090,4080 SUPER,4080,4070 TI SUPER,4070 TI,4070 SUPER,4070,4060 TI,4060," +
        "3090 TI,3090,3080 TI,3080,3070 TI,3070,3060 TI,3060,3050," +
        "2080 TI,2080 SUPER,2080,2070 SUPER,2070,2060 SUPER,2060")
        .Concat(Models("GTX ", "1660 SUPER,1650 SUPER,1660 TI,1660,1650,1630"))
        .Append("TITAN RTX").ToArray();

    private static readonly string[] Notebook = Models("RTX ",
        "5090,5080,5070 TI,5070,5060,5050,4090,4080,4070,4060,4050,3080 TI,3080,3070 TI,3070,3060,3050 TI,3050")
        .Select(model => model + " LAPTOP GPU")
        .Concat(Models("RTX ", "2080 SUPER,2080,2070 SUPER,2070,2060,2050"))
        .Concat(Models("GTX ", "1660 TI,1650 TI,1650")).ToArray();

    private static readonly string[] LegacyDesktop = Models("GTX ",
        "1080 TI,1080,1070 TI,1070,1060,1050 TI,1050,980 TI,980,970,960,950,750 TI,750,745,TITAN X")
        .Concat(Models("GT ", "1030,1010"))
        .Concat(new[] { "TITAN V", "TITAN XP", "TITAN X (PASCAL)" }).ToArray();

    private static readonly string[] LegacyNotebook = Models("", "MX570,MX550,MX450,MX350,MX330,MX250,MX230,MX150,MX130,MX110,945M,940MX,930MX,920MX,940M,930M,845M,840M,830M")
        .Concat(Models("GTX ", "1080,1070,1060,1050 TI,1050,980,980M,970M,965M,960M,950M,860M,850M")).ToArray();

    public static IEnumerable<NvRelease> Candidates(string gpuName, bool laptop)
    {
        string model = NvidiaLookup.Normalize(gpuName);
        if ((laptop ? Notebook : Desktop).Contains(model, StringComparer.Ordinal))
        {
            // NVIDIA Game Ready, страницы 280103/280104, 267857 и 257584/257497.
            yield return Release("617.42", "06.10.2026", gpuName, laptop);
            yield return Release("596.36", "28.04.2026", gpuName, laptop);
        }
        else if (!(laptop ? LegacyNotebook : LegacyDesktop).Contains(model, StringComparer.Ordinal))
        {
            yield break;
        }

        yield return Release("581.80", "04.11.2025", gpuName, laptop);
    }

    public static DriverCheck Compare(NvRelease release, string? installedVersion)
    {
        string available = $"Из списка Astro Crew подходит версия {release.Version}";
        if (!Version.TryParse(installedVersion, out Version? installed))
        {
            return new DriverCheck(DriverCheckOutcome.UpdateAvailable, release, available);
        }

        int comparison = Version.Parse(release.Version).CompareTo(installed);
        return comparison switch
        {
            0 => new DriverCheck(DriverCheckOutcome.UpToDate, release, $"Уже установлена версия {release.Version} из списка Astro Crew"),
            < 0 => new DriverCheck(DriverCheckOutcome.DowngradeAvailable, release, $"{available}. Установлена более новая версия {installedVersion}"),
            _ => new DriverCheck(DriverCheckOutcome.UpdateAvailable, release, available),
        };
    }

    private static string[] Models(string prefix, string suffixes) =>
        suffixes.Split(',').Select(suffix => "GEFORCE " + prefix + suffix).ToArray();

    private static NvRelease Release(string version, string date, string gpuName, bool laptop)
    {
        string package = laptop ? "notebook" : "desktop";
        string url = $"https://us.download.nvidia.com/Windows/{version}/{version}-{package}-win10-win11-64bit-international-dch-whql.exe";
        return new NvRelease(version, "GeForce Game Ready (список Astro Crew)", url, date, new[] { gpuName });
    }
}
