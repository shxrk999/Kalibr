using System.Globalization;
using System.Text.RegularExpressions;

namespace Kalibr.Core.Hardware;

public enum CpuKind
{
    Other,
    IntelCore,
    IntelCoreUltra,
    IntelXeon,
    IntelPentiumCeleron,
    AmdRyzen,
    AmdOther,
}

/// <summary>Разобранная модель процессора.</summary>
public sealed partial record CpuModel
{
    public CpuKind Kind { get; init; }

    /// <summary>Поколение Intel Core (9 для i3-9100F), серия Ryzen (5 для Ryzen 5 5600X).</summary>
    public int? Generation { get; init; }

    /// <summary>3, 5, 7, 9 для Core i3/i5/i7/i9.</summary>
    public int? Tier { get; init; }

    /// <summary>Семейство Xeon: «E5», «E3», «W»…</summary>
    public string? XeonFamily { get; init; }

    /// <summary>Версия Xeon E5/E3: 1 для моделей без «v», иначе номер после «v».</summary>
    public int? XeonVersion { get; init; }

    public bool IsXeon => Kind == CpuKind.IntelXeon;

    /// <summary>Xeon E5 v3/v4 — платформа X99 / C612.</summary>
    public bool IsX99Xeon => IsXeon && XeonFamily == "E5" && XeonVersion is 3 or 4;

    public static CpuModel Parse(string? name)
    {
        string n = name ?? string.Empty;
        Match m;

        if ((m = XeonE().Match(n)).Success)
        {
            int version = m.Groups["v"].Success ? int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture) : 1;
            return new CpuModel { Kind = CpuKind.IntelXeon, XeonFamily = m.Groups["fam"].Value.ToUpperInvariant(), XeonVersion = version };
        }

        if (n.Contains("Xeon", StringComparison.OrdinalIgnoreCase))
        {
            return new CpuModel { Kind = CpuKind.IntelXeon };
        }

        if (n.Contains("Core", StringComparison.OrdinalIgnoreCase) && n.Contains("Ultra", StringComparison.OrdinalIgnoreCase))
        {
            return new CpuModel { Kind = CpuKind.IntelCoreUltra };
        }

        if ((m = IntelCore().Match(n)).Success)
        {
            string digits = m.Groups["num"].Value;
            int gen = digits.Length >= 5 ? int.Parse(digits[..2], CultureInfo.InvariantCulture) : int.Parse(digits[..1], CultureInfo.InvariantCulture);
            return new CpuModel { Kind = CpuKind.IntelCore, Generation = gen, Tier = int.Parse(m.Groups["tier"].Value, CultureInfo.InvariantCulture) };
        }

        if (n.Contains("Pentium", StringComparison.OrdinalIgnoreCase) || n.Contains("Celeron", StringComparison.OrdinalIgnoreCase))
        {
            return new CpuModel { Kind = CpuKind.IntelPentiumCeleron };
        }

        if ((m = Ryzen().Match(n)).Success)
        {
            return new CpuModel
            {
                Kind = CpuKind.AmdRyzen,
                Tier = int.Parse(m.Groups["tier"].Value, CultureInfo.InvariantCulture),
                Generation = int.Parse(m.Groups["gen"].Value, CultureInfo.InvariantCulture),
            };
        }

        if (n.Contains("AMD", StringComparison.OrdinalIgnoreCase))
        {
            return new CpuModel { Kind = CpuKind.AmdOther };
        }

        return new CpuModel { Kind = CpuKind.Other };
    }

    [GeneratedRegex(@"Xeon.*?\b(?<fam>E[357])-\s?\d{4}[A-Z]?L?(?:\s*0)?(?:\s*v(?<v>\d))?", RegexOptions.IgnoreCase)]
    private static partial Regex XeonE();

    [GeneratedRegex(@"\bi(?<tier>[3579])-(?<num>\d{4,5})[A-Z]*", RegexOptions.IgnoreCase)]
    private static partial Regex IntelCore();

    [GeneratedRegex(@"Ryzen\s+(?:Threadripper\s+)?(?:PRO\s+)?(?<tier>\d)\s+(?:PRO\s+)?(?<gen>\d)\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex Ryzen();
}
