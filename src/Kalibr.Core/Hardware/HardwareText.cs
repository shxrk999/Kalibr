using System.Globalization;
using System.Text.RegularExpressions;

namespace Kalibr.Core.Hardware;

/// <summary>Разбор и понятная запись версий, имён и размеров.</summary>
public static partial class HardwareText
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>
    /// Версия драйвера NVIDIA из версии Windows: 32.0.15.8278 → 582.78
    /// (последние пять цифр третьей и четвёртой частей).
    /// </summary>
    public static string? NvidiaDriverVersion(string? windowsVersion)
    {
        if (string.IsNullOrWhiteSpace(windowsVersion))
        {
            return null;
        }

        string[] parts = windowsVersion.Trim().Split('.');
        if (parts.Length != 4 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        string digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5)
        {
            return null;
        }

        string last = digits[^5..];
        return $"{int.Parse(last[..3], CultureInfo.InvariantCulture)}.{last[3..]}";
    }

    /// <summary>Сравнение версий NVIDIA (582.28 &lt; 582.78). null — не удалось разобрать.</summary>
    public static int? CompareNvidiaVersions(string a, string b)
    {
        if (!decimal.TryParse(a, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal x) ||
            !decimal.TryParse(b, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal y))
        {
            return null;
        }

        return x.CompareTo(y);
    }

    /// <summary>Модель платы без «(MS-7C13)» и лишних пробелов.</summary>
    public static string CleanBoardProduct(string? product)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return string.Empty;
        }

        return Spaces().Replace(MsiCode().Replace(product, string.Empty), " ").Trim();
    }

    /// <summary>Короткое имя производителя: «Micro-Star International Co., Ltd.» → «MSI».</summary>
    public static string ShortVendor(string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(manufacturer))
        {
            return string.Empty;
        }

        string m = manufacturer.Trim();
        (string Needle, string Short)[] known =
        {
            ("Micro-Star", "MSI"), ("ASUSTeK", "ASUS"), ("ASUS", "ASUS"), ("Gigabyte", "Gigabyte"), ("ASRock", "ASRock"),
            ("Hewlett-Packard", "HP"), ("HP", "HP"), ("Dell", "Dell"), ("LENOVO", "Lenovo"), ("Acer", "Acer"),
            ("BIOSTAR", "Biostar"), ("EVGA", "EVGA"), ("NZXT", "NZXT"), ("Intel", "Intel"), ("HUANANZHI", "Huananzhi"),
        };
        foreach ((string needle, string shortName) in known)
        {
            if (m.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
            {
                return shortName;
            }
        }

        return CompanySuffix().Replace(m, string.Empty).Trim().TrimEnd(',', '.').Trim();
    }

    /// <summary>«Intel(R) Core(TM) i3-9100F CPU @ 3.60GHz» → «Intel Core i3-9100F».</summary>
    public static string CleanCpuName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string s = name.Replace("(R)", string.Empty, StringComparison.OrdinalIgnoreCase)
                       .Replace("(TM)", string.Empty, StringComparison.OrdinalIgnoreCase);
        s = CpuClock().Replace(s, string.Empty);
        s = CpuWord().Replace(s, " ");
        s = CoreCount().Replace(s, " ");
        return Spaces().Replace(s, " ").Trim();
    }

    /// <summary>Объём в двоичных единицах (ОЗУ, видеопамять): 8589934592 → «8 ГБ».</summary>
    public static string BinarySize(long bytes)
    {
        double gb = bytes / 1024d / 1024 / 1024;
        if (gb >= 1)
        {
            return gb >= 10 || Math.Abs(gb - Math.Round(gb)) < 0.05
                ? $"{Math.Round(gb).ToString("0", Ru)} ГБ"
                : $"{gb.ToString("0.#", Ru)} ГБ";
        }

        return $"{(bytes / 1024d / 1024).ToString("0", Ru)} МБ";
    }

    /// <summary>Объём диска в десятичных единицах, как у производителей: 480103981056 → «480 ГБ».</summary>
    public static string DecimalSize(long bytes)
    {
        double gb = bytes / 1e9;
        if (gb >= 1000)
        {
            return $"{(gb / 1000).ToString("0.#", Ru)} ТБ";
        }

        return $"{gb.ToString("0", Ru)} ГБ";
    }

    /// <summary>Размер файлов: «< 1 МБ», «350 МБ», «2,4 ГБ».</summary>
    public static string FileSize(long bytes)
    {
        double mb = bytes / 1024d / 1024;
        if (mb < 1)
        {
            return bytes == 0 ? "0 МБ" : "< 1 МБ";
        }

        return mb < 1024 ? $"{mb.ToString("0", Ru)} МБ" : $"{(mb / 1024).ToString("0.#", Ru)} ГБ";
    }

    public static string NetworkSpeed(long bps)
    {
        if (bps >= 1_000_000_000)
        {
            return $"{(bps / 1e9).ToString("0.#", Ru)} Гбит/с";
        }

        return $"{(bps / 1e6).ToString("0", Ru)} Мбит/с";
    }

    public static string Plural(int n, string one, string few, string many)
    {
        int mod100 = Math.Abs(n) % 100;
        int mod10 = mod100 % 10;
        if (mod100 is >= 11 and <= 14)
        {
            return many;
        }

        return mod10 switch
        {
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };
    }

    public static string Date(DateTime? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "дата неизвестна";

    [GeneratedRegex(@"\s*\(MS-[0-9A-Z]+\)", RegexOptions.IgnoreCase)]
    private static partial Regex MsiCode();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(Co\.?,?\s*Ltd\.?|Inc\.?|Corporation|Corp\.?|Technology|International)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CompanySuffix();

    [GeneratedRegex(@"\s*@\s*[\d.]+\s*GHz", RegexOptions.IgnoreCase)]
    private static partial Regex CpuClock();

    [GeneratedRegex(@"\s(CPU|Processor)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CpuWord();

    [GeneratedRegex(@"\b\d+-Core\b", RegexOptions.IgnoreCase)]
    private static partial Regex CoreCount();
}
