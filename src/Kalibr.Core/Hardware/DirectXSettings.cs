namespace Kalibr.Core.Hardware;

/// <summary>
/// Строка DirectXUserGlobalSettings вида «SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;».
/// При изменении одной пары остальные сохраняются.
/// </summary>
public static class DirectXSettings
{
    public static Dictionary<string, string> Parse(string? value)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0)
            {
                result[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
            }
        }

        return result;
    }

    /// <summary>Задаёт пару, сохраняя порядок и остальные пары.</summary>
    public static string Set(string? value, string name, string newValue)
    {
        var pairs = (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool found = false;
        for (int i = 0; i < pairs.Count; i++)
        {
            int eq = pairs[i].IndexOf('=');
            if (eq > 0 && pairs[i][..eq].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                pairs[i] = $"{name}={newValue}";
                found = true;
            }
        }

        if (!found)
        {
            pairs.Add($"{name}={newValue}");
        }

        return string.Join(";", pairs) + ";";
    }
}
