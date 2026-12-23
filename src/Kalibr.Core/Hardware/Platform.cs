using System.Text.RegularExpressions;

namespace Kalibr.Core.Hardware;

/// <summary>Ограничения платформы: чипсет, предел частоты памяти, поддержка Resizable BAR.</summary>
public static partial class PlatformRules
{
    /// <summary>
    /// Чипсеты Intel до 500-й серии без разгона памяти: память работает не выше официальной частоты процессора.
    /// </summary>
    private static readonly HashSet<string> IntelLockedChipsets = new(StringComparer.OrdinalIgnoreCase)
    {
        "H110", "B150", "H170", "Q150", "Q170", "B250", "H270", "Q250", "Q270",
        "H310", "B360", "B365", "H370", "Q370", "H410", "B460", "H470", "Q470",
    };

    /// <summary>Чипсет из модели платы: «H310M PRO-VD PLUS» → «H310», «X99-F8» → «X99».</summary>
    public static string? ChipsetFromBoard(string? product)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return null;
        }

        Match m = Chipset().Match(product.ToUpperInvariant());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Предел частоты памяти для платформы (МГц) и причина, или null — ограничения нет / неизвестно.
    /// </summary>
    public static (int LimitMHz, string Reason)? MemoryLimit(CpuModel cpu, string cpuName, string? chipset)
    {
        if (cpu.IsXeon && cpu.XeonFamily == "E5" && cpu.XeonVersion is int v)
        {
            int limit = v switch
            {
                1 => 1600,
                2 => 1866,
                3 => 2133,
                _ => 2400,
            };
            return (limit, $"Xeon E5 v{v} поддерживает память до {limit} МГц");
        }

        if (cpu.Kind != CpuKind.IntelCore || cpu.Generation is not int gen || chipset == null || !IntelLockedChipsets.Contains(chipset))
        {
            return null;
        }

        int tier = cpu.Tier ?? 5;
        int? official = gen switch
        {
            6 => 2133,
            7 => 2400,
            8 or 9 => tier <= 3 ? 2400 : 2666,
            10 => tier <= 5 ? 2666 : 2933,
            _ => null,
        };
        if (official is not int mhz)
        {
            return null;
        }

        return (mhz, $"{HardwareText.CleanCpuName(cpuName)} на чипсете {chipset} поддерживает память до {mhz} МГц — чипсет не разрешает разгон памяти");
    }

    /// <summary>Платформа поддерживает Resizable BAR: Intel Core 10-го поколения и новее, Ryzen 3000 и новее.</summary>
    public static bool PlatformSupportsResizableBar(CpuModel cpu) => cpu.Kind switch
    {
        CpuKind.IntelCore => cpu.Generation >= 10,
        CpuKind.IntelCoreUltra => true,
        CpuKind.AmdRyzen => cpu.Generation >= 3,
        _ => false,
    };

    /// <summary>Видеокарта сейчас работает с Resizable BAR (окно BAR больше 512 МБ и хотя бы половина видеопамяти).</summary>
    public static bool? ResizableBarEnabled(GpuInfo gpu)
    {
        if (gpu.LargestBarBytes is not long bar || gpu.VramBytes <= 0)
        {
            return null;
        }

        return bar > 512L * 1024 * 1024 && bar >= gpu.VramBytes / 2;
    }

    [GeneratedRegex(@"\b([ABHQXZ]\d{2,3}|C\d{3}|TRX\d{2}|WRX\d{2})[A-Z]{0,2}\b")]
    private static partial Regex Chipset();
}
