using Kalibr.Core.Hardware;

namespace Kalibr.Core.Gpu;

/// <summary>Показания датчиков видеокарты. null — датчика нет или он не ответил.</summary>
public sealed record GpuSample
{
    public double? TemperatureC { get; init; }

    public double? LoadPercent { get; init; }

    public double? CoreMHz { get; init; }

    public double? MemoryMHz { get; init; }

    public double? PowerW { get; init; }

    public double? FanPercent { get; init; }

    public double? VramUsedMb { get; init; }

    public double? VramTotalMb { get; init; }
}

/// <summary>Диапазон смещения частоты, МГц.</summary>
public sealed record OffsetRange(int Min, int Max)
{
    public bool IsUsable => Max > Min;

    public int Clamp(int value) => Math.Clamp(value, Min, Max);

    public bool Contains(int value) => value >= Min && value <= Max;
}

/// <summary>Лимит мощности, Вт.</summary>
public sealed record PowerLimitInfo(double MinW, double MaxW, double DefaultW, double CurrentW)
{
    /// <summary>Поднять выше штатного нельзя (например, GTX 1050 Ti) — ползунок скрыт.</summary>
    public bool IsFixed => MaxW - DefaultW < 1;
}

/// <summary>Данные расширенного разгона (NVAPI Pstates20, состояние P0).</summary>
public sealed record PstateClocks
{
    public required OffsetRange Core { get; init; }

    public int CoreOffset { get; init; }

    public int BaseCoreMHz { get; init; }

    /// <summary>null — драйвер не разрешает менять частоту памяти.</summary>
    public OffsetRange? Memory { get; init; }

    public int MemoryOffset { get; init; }

    public int BaseMemoryMHz { get; init; }
}

/// <summary>Вентиляторы: количество и допустимые обороты, %.</summary>
public sealed record FanInfo(int Count, int MinPercent, int MaxPercent);

/// <summary>Что умеет видеокарта NVIDIA и текущие значения.</summary>
public sealed record GpuControlInfo
{
    public PowerLimitInfo? Power { get; init; }

    /// <summary>Смещения через NVML (официально, новые карты). null — не умеет.</summary>
    public OffsetRange? NvmlCore { get; init; }

    public OffsetRange? NvmlMemory { get; init; }

    public int NvmlCoreOffset { get; init; }

    public int NvmlMemoryOffset { get; init; }

    /// <summary>Расширенный разгон: показывается, только если NVAPI отдал корректные данные.</summary>
    public PstateClocks? Pstates { get; init; }

    public bool CanWritePstates { get; init; }

    public FanInfo? Fans { get; init; }

    /// <summary>Штатная частота памяти, МГц (для рекомендованного разгона).</summary>
    public int? StockMemoryMHz { get; init; }

    public bool HasNvmlOffsets => NvmlCore?.IsUsable == true;

    public bool HasPstates => Pstates != null && CanWritePstates;
}

/// <summary>Значения разгона, которые выбрал пользователь (хранятся в settings.json).</summary>
public sealed record GpuOcValues
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; init; }

    /// <summary>null — лимит не менять.</summary>
    public double? PowerLimitW { get; init; }

    public int CoreOffset { get; init; }

    public int MemoryOffset { get; init; }

    /// <summary>Расширенный разгон (NVAPI Pstates20).</summary>
    public bool Extended { get; init; }

    public bool FanManual { get; init; }

    public int FanPercent { get; init; } = 60;

    public bool ApplyAtLogon { get; init; }
}

public enum TempLevel
{
    Normal,
    Warm,
    Hot,
}

/// <summary>Видеокарта на странице «Видеокарта».</summary>
public sealed record GpuDescriptor(string Name, GpuVendor Vendor, string PnpDeviceId, bool IsLaptop);

/// <summary>Источник показаний (NVML для NVIDIA, счётчики Windows для AMD и Intel).</summary>
public interface IGpuMonitor : IDisposable
{
    string Source { get; }

    /// <summary>Одно чтение. Исключение — опрос не удался.</summary>
    GpuSample Read();
}

/// <summary>Управление видеокартой NVIDIA.</summary>
public interface INvidiaGpuControl
{
    bool IsAvailable { get; }

    GpuControlInfo ReadInfo();

    void SetPowerLimit(double watts);

    void SetNvmlOffsets(int coreMHz, int memoryMHz);

    /// <summary>Смещения через NVAPI Pstates20 (недокументированная запись, с проверкой до и после).</summary>
    void SetPstateOffsets(int coreMHz, int? memoryMHz);

    /// <summary>Текущие обороты в ручном режиме, null — автоматический режим (по данным программы).</summary>
    int? ManualFanPercent { get; }

    void SetFans(int percent);

    void SetFansAuto();
}
