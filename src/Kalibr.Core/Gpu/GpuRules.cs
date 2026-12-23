using Kalibr.Core.Hardware;

namespace Kalibr.Core.Gpu;

/// <summary>Правила раздела «Видеокарта».</summary>
public static class GpuRules
{
    public const double WarmC = 72;
    public const double HotC = 83;

    /// <summary>При этой температуре ручные обороты вентиляторов возвращаются в автоматический режим.</summary>
    public const double FanSafetyC = 85;

    public static TempLevel Level(double? temperatureC) => temperatureC switch
    {
        >= HotC => TempLevel.Hot,
        >= WarmC => TempLevel.Warm,
        _ => TempLevel.Normal,
    };

    public static bool MustReturnFansToAuto(bool fansManual, double? temperatureC) =>
        fansManual && (temperatureC is not double t || !double.IsFinite(t) || t >= FanSafetyC);

    /// <summary>Смещение ядра по поколению: RTX 50 +150, RTX 40 +100, RTX 30/20/GTX 16/GTX 10 +75, старше +50.</summary>
    public static int RecommendedCoreOffset(GpuFamily family) => family switch
    {
        GpuFamily.NvidiaRtx50 => 150,
        GpuFamily.NvidiaRtx40 => 100,
        GpuFamily.NvidiaRtx30 or GpuFamily.NvidiaRtx20 or GpuFamily.NvidiaGtx16 or GpuFamily.NvidiaGtx10 or GpuFamily.NvidiaVolta => 75,
        _ => 50,
    };

    /// <summary>Память: около 5 % от штатной частоты, кратно 25, от 100 до 600 МГц.</summary>
    public static int RecommendedMemoryOffset(int stockMemoryMHz)
    {
        int value = (int)(stockMemoryMHz * 0.05) / 25 * 25;
        return Math.Clamp(value, 100, 600);
    }

    /// <summary>
    /// «Рекомендованный разгон»: безопасные значения по поколению, лимит мощности — максимум.
    /// На ноутбуке всё вдвое меньше. Значения ограничиваются пределами, которые разрешил драйвер.
    /// </summary>
    public static GpuOcValues Recommended(GpuFamily family, bool isLaptop, GpuControlInfo info, GpuOcValues current)
    {
        int core = RecommendedCoreOffset(family);
        int memory = RecommendedMemoryOffset(info.StockMemoryMHz ?? 0);
        double? power = info.Power is { IsFixed: false } p ? p.MaxW : null;
        if (isLaptop)
        {
            core = core / 2 / 5 * 5;
            memory = memory / 2 / 25 * 25;
            if (info.Power is { IsFixed: false } lp)
            {
                power = Math.Round(lp.DefaultW + (lp.MaxW - lp.DefaultW) / 2);
            }
        }

        bool extended = (!info.HasNvmlOffsets || current.Extended) && info.HasPstates;
        OffsetRange? coreRange = extended ? info.Pstates!.Core : info.NvmlCore;
        OffsetRange? memoryRange = extended ? info.Pstates!.Memory : info.NvmlMemory;

        return current with
        {
            PowerLimitW = power,
            CoreOffset = coreRange?.IsUsable == true ? coreRange.Clamp(core) : 0,
            MemoryOffset = memoryRange?.IsUsable == true ? memoryRange.Clamp(memory) : 0,
            Extended = extended,
        };
    }

    /// <summary>Проверка значений перед применением. Пустой список — всё в пределах.</summary>
    public static IReadOnlyList<string> Validate(GpuOcValues values, GpuControlInfo info)
    {
        var errors = new List<string>();
        if (values.PowerLimitW is double w && info.Power is PowerLimitInfo p && (w < p.MinW - 0.5 || w > p.MaxW + 0.5))
        {
            errors.Add($"Лимит мощности: от {p.MinW:0} до {p.MaxW:0} Вт");
        }

        OffsetRange? core = values.Extended ? info.Pstates?.Core : info.NvmlCore;
        OffsetRange? memory = values.Extended ? info.Pstates?.Memory : info.NvmlMemory;
        if (values.CoreOffset != 0 && (core == null || !core.Contains(values.CoreOffset)))
        {
            errors.Add(core == null ? "Смещение ядра недоступно" : $"Смещение ядра: от {core.Min} до {core.Max} МГц");
        }

        if (values.MemoryOffset != 0 && (memory == null || !memory.Contains(values.MemoryOffset)))
        {
            errors.Add(memory == null ? "Смещение памяти недоступно" : $"Смещение памяти: от {memory.Min} до {memory.Max} МГц");
        }

        if (values.FanManual && info.Fans is FanInfo f && (values.FanPercent < f.MinPercent || values.FanPercent > f.MaxPercent))
        {
            errors.Add($"Обороты вентиляторов: от {f.MinPercent} до {f.MaxPercent} %");
        }

        return errors;
    }
}

/// <summary>Ошибки опроса пишутся в журнал один раз за серию, а не каждую секунду.</summary>
public sealed class ErrorSeries
{
    private bool failing;

    /// <summary>true — это первая ошибка серии, её нужно записать.</summary>
    public bool Fail()
    {
        if (failing)
        {
            return false;
        }

        failing = true;
        return true;
    }

    /// <summary>true — серия ошибок закончилась.</summary>
    public bool Succeed()
    {
        bool was = failing;
        failing = false;
        return was;
    }
}

/// <summary>История показаний для графика (кольцевой буфер).</summary>
public sealed class SampleHistory
{
    private readonly double?[] values;
    private int start;

    public SampleHistory(int capacity)
    {
        values = new double?[capacity];
    }

    public int Capacity => values.Length;

    public int Count { get; private set; }

    public void Add(double? value)
    {
        if (Count < values.Length)
        {
            values[(start + Count) % values.Length] = value;
            Count++;
        }
        else
        {
            values[start] = value;
            start = (start + 1) % values.Length;
        }
    }

    /// <summary>Значения от старых к новым.</summary>
    public IReadOnlyList<double?> Values()
    {
        var list = new double?[Count];
        for (int i = 0; i < Count; i++)
        {
            list[i] = values[(start + i) % values.Length];
        }

        return list;
    }
}
