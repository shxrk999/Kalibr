using System.Globalization;
using System.Text.RegularExpressions;

namespace Kalibr.Core.Hardware;

/// <summary>Разбор памяти: паспортная частота по маркировке, каналы, тип.</summary>
public static partial class MemoryInfo
{
    /// <summary>Коды скорости в маркировках: 26 → 2666, 32 → 3200…</summary>
    private static readonly Dictionary<int, int> SpeedCodes = new()
    {
        [16] = 1600, [18] = 1866, [21] = 2133, [24] = 2400, [26] = 2666, [28] = 2800, [29] = 2933, [30] = 3000,
        [32] = 3200, [33] = 3333, [34] = 3466, [36] = 3600, [37] = 3733, [38] = 3800, [40] = 4000, [41] = 4133,
        [42] = 4266, [44] = 4400, [46] = 4600, [48] = 4800, [52] = 5200, [56] = 5600, [60] = 6000, [62] = 6200,
        [64] = 6400, [66] = 6600, [68] = 6800, [70] = 7000, [72] = 7200, [76] = 7600, [80] = 8000,
    };

    private static readonly Dictionary<string, int> SamsungSuffix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CPB"] = 2133, ["CRC"] = 2400, ["CTD"] = 2666, ["CVF"] = 2933, ["CWE"] = 3200, ["CWF"] = 3200,
        ["CQK"] = 4800, ["CWM"] = 5600, ["CXK"] = 6400,
    };

    private static readonly Dictionary<string, int> HynixSuffix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TF"] = 2133, ["UH"] = 2400, ["VK"] = 2666, ["WM"] = 2933, ["XN"] = 3200, ["XNG"] = 3200,
    };

    /// <summary>Паспортная частота (МГц) по маркировке модуля или null.</summary>
    public static int? SpeedFromPartNumber(string? partNumber)
    {
        if (string.IsNullOrWhiteSpace(partNumber))
        {
            return null;
        }

        string p = partNumber.Trim().ToUpperInvariant();
        Match m;

        // Явное «DDR4-3200»
        if ((m = Explicit().Match(p)).Success)
        {
            return Full(m.Groups[1].Value);
        }

        // Corsair: CMK16GX4M2B3200C16
        if ((m = Corsair().Match(p)).Success)
        {
            return Full(m.Groups[1].Value);
        }

        // G.Skill: F4-3200C16D-16GVKB
        if ((m = GSkill().Match(p)).Success)
        {
            return Full(m.Groups[1].Value);
        }

        // Kingston Fury / HyperX: KF426C16BB/8, HX432C16FB3/8, KF560C40BBK2-32
        if ((m = KingstonFury().Match(p)).Success)
        {
            return Code(m.Groups[1].Value);
        }

        // Kingston ValueRAM: KVR26N19S8/8
        if ((m = KingstonValue().Match(p)).Success)
        {
            return Code(m.Groups[1].Value);
        }

        // Crucial: CT8G4DFS8266.M8FD, CT16G4DFD832A, Ballistix BL8G32C16U4B
        if ((m = Crucial().Match(p)).Success)
        {
            return Code(m.Groups[1].Value[..2]);
        }

        if ((m = Ballistix().Match(p)).Success)
        {
            return Code(m.Groups[1].Value);
        }

        // Patriot: PVS416G320C6, PSD48G266681
        if ((m = Patriot().Match(p)).Success)
        {
            return Code(m.Groups[1].Value[..2]);
        }

        // Micron: MTA8ATF1G64AZ-2G6E1
        if ((m = Micron().Match(p)).Success)
        {
            return Code(m.Groups[1].Value + m.Groups[2].Value);
        }

        // Samsung: M378A1K43CB2-CTD
        if ((m = Samsung().Match(p)).Success && SamsungSuffix.TryGetValue(m.Groups[1].Value, out int samsung))
        {
            return samsung;
        }

        // SK Hynix: HMA81GU6CJR8N-VK
        if ((m = Hynix().Match(p)).Success && HynixSuffix.TryGetValue(m.Groups[1].Value, out int hynix))
        {
            return hynix;
        }

        return null;
    }

    /// <summary>Паспортная частота модуля: большее из SMBIOS и маркировки.</summary>
    public static int RatedSpeed(MemoryModule module) =>
        Math.Max(module.SpeedMHz, SpeedFromPartNumber(module.PartNumber) ?? 0);

    /// <summary>Канал модуля по подписи слота: «ChannelA-DIMM0», «DIMM_B1», «P0 CHANNEL A», «A1_DIMM0».</summary>
    public static char? ChannelOf(MemoryModule module)
    {
        foreach (string text in new[] { module.DeviceLocator, module.BankLabel })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            Match m = ChannelWord().Match(text);
            if (!m.Success)
            {
                m = SlotLetter().Match(text);
            }

            if (m.Success)
            {
                return char.ToUpperInvariant(m.Groups[1].Value[0]);
            }
        }

        return null;
    }

    public static ChannelMode DetectChannels(IReadOnlyList<MemoryModule> modules)
    {
        if (modules.Count == 0)
        {
            return ChannelMode.Unknown;
        }

        if (modules.Count == 1)
        {
            return ChannelMode.Single;
        }

        var channels = modules.Select(ChannelOf).ToList();
        if (channels.Any(c => c == null))
        {
            return ChannelMode.Unknown;
        }

        return channels.Distinct().Count() switch
        {
            1 => ChannelMode.Single,
            2 => ChannelMode.Dual,
            3 => ChannelMode.Triple,
            _ => ChannelMode.Quad,
        };
    }

    /// <summary>SMBIOS Memory Type → «DDR4».</summary>
    public static string TypeName(int smbiosType) => smbiosType switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => string.Empty,
    };

    public static string ChannelText(ChannelMode mode) => mode switch
    {
        ChannelMode.Single => "Одноканальный режим",
        ChannelMode.Dual => "Двухканальный режим",
        ChannelMode.Triple => "Трёхканальный режим",
        ChannelMode.Quad => "Четырёхканальный режим",
        _ => "Режим каналов не определён",
    };

    private static int? Full(string digits)
    {
        int v = int.Parse(digits, CultureInfo.InvariantCulture);
        return v is >= 1333 and <= 9600 ? v : null;
    }

    private static int? Code(string twoDigits) =>
        int.TryParse(twoDigits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) && SpeedCodes.TryGetValue(code, out int speed) ? speed : null;

    [GeneratedRegex(@"DDR[345]L?-?(\d{4})")]
    private static partial Regex Explicit();

    [GeneratedRegex(@"^CM[A-Z0-9]*?X[345]M\d[A-Z]?(\d{4})C\d")]
    private static partial Regex Corsair();

    [GeneratedRegex(@"^F[345]-(\d{4})[CJU]")]
    private static partial Regex GSkill();

    [GeneratedRegex(@"^(?:KF|HX)[345](\d{2})[A-Z]")]
    private static partial Regex KingstonFury();

    [GeneratedRegex(@"^KVR(\d{2})[A-Z]")]
    private static partial Regex KingstonValue();

    [GeneratedRegex(@"^CT\d+G[45][A-Z]+\d?(\d{2,3})[A-Z]?(?:\.|$)")]
    private static partial Regex Crucial();

    [GeneratedRegex(@"^BL[SE]?\d+G(\d{2})C\d")]
    private static partial Regex Ballistix();

    [GeneratedRegex(@"^P[A-Z]{1,2}[345]\d+G(\d{3})")]
    private static partial Regex Patriot();

    [GeneratedRegex(@"^MT[A-Z0-9]+-(\d)G(\d)")]
    private static partial Regex Micron();

    [GeneratedRegex(@"^M[34]\d{2}[A-Z0-9]+-([A-Z]{3})")]
    private static partial Regex Samsung();

    [GeneratedRegex(@"^HM[A-Z0-9]+-([A-Z]{2,3})")]
    private static partial Regex Hynix();

    [GeneratedRegex(@"CHANNEL\s*-?\s*([A-H])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelWord();

    [GeneratedRegex(@"(?:^|[_\s-])([A-H])[0-9](?:$|[_\s-])", RegexOptions.IgnoreCase)]
    private static partial Regex SlotLetter();
}
