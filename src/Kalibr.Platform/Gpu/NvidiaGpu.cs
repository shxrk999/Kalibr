using Kalibr.Core.Gpu;

namespace Kalibr.Platform.Gpu;

/// <summary>Видеокарта NVIDIA: датчики и управление через NVML, расширенный разгон — через NVAPI Pstates20.</summary>
public sealed class NvidiaGpu : INvidiaGpuControl, IGpuMonitor
{
    private readonly Nvml? nvml;
    private readonly IntPtr device;
    private readonly Lazy<NvapiPstates?> pstates;
    private int fanCount;
    private readonly FanControl fans = new();

    public NvidiaGpu()
    {
        nvml = Nvml.Instance;
        if (nvml != null && nvml.DeviceCount() > 0)
        {
            device = nvml.Device(0);
            Name = nvml.Name(device) ?? "NVIDIA";
        }

        pstates = new Lazy<NvapiPstates?>(() => IsAvailable ? NvapiPstates.Open(null) : null);
    }

    public bool IsAvailable => nvml != null && device != IntPtr.Zero;

    public string Name { get; } = "NVIDIA";

    public string Source => "NVML";

    public int? ManualFanPercent => fans.ManualPercent;

    public GpuSample Read()
    {
        Nvml n = Require();
        int temp = n.GetUIntArg("nvmlDeviceGetTemperature", device, Nvml.TemperatureGpu, out uint t);
        if (temp == Nvml.ErrorGpuIsLost)
        {
            throw new InvalidOperationException("Видеокарта перестала отвечать (NVML)");
        }

        bool hasLoad = n.Utilization(device, out uint load) == Nvml.Success;
        bool hasCore = n.GetUIntArg("nvmlDeviceGetClockInfo", device, Nvml.ClockGraphics, out uint core) == Nvml.Success;
        bool hasMem = n.GetUIntArg("nvmlDeviceGetClockInfo", device, Nvml.ClockMem, out uint mem) == Nvml.Success;
        bool hasPower = n.GetUInt("nvmlDeviceGetPowerUsage", device, out uint mw) == Nvml.Success;
        bool hasFan = n.GetUInt("nvmlDeviceGetFanSpeed", device, out uint fan) == Nvml.Success;
        bool hasVram = n.Memory(device, out ulong total, out ulong used) == Nvml.Success;
        if (temp != Nvml.Success && !hasLoad && !hasCore)
        {
            throw new InvalidOperationException("NVML не отвечает: " + Nvml.ErrorText(temp));
        }

        return new GpuSample
        {
            TemperatureC = temp == Nvml.Success ? t : null,
            LoadPercent = hasLoad ? load : null,
            CoreMHz = hasCore ? core : null,
            MemoryMHz = hasMem ? mem : null,
            PowerW = hasPower ? mw / 1000.0 : null,
            FanPercent = hasFan ? fan : null,
            VramUsedMb = hasVram ? used / 1048576.0 : null,
            VramTotalMb = hasVram ? total / 1048576.0 : null,
        };
    }

    public GpuControlInfo ReadInfo()
    {
        Nvml n = Require();
        PowerLimitInfo? power = null;
        if (n.GetUIntPair("nvmlDeviceGetPowerManagementLimitConstraints", device, out uint minMw, out uint maxMw) == Nvml.Success &&
            n.GetUInt("nvmlDeviceGetPowerManagementDefaultLimit", device, out uint defMw) == Nvml.Success &&
            n.GetUInt("nvmlDeviceGetPowerManagementLimit", device, out uint curMw) == Nvml.Success &&
            maxMw >= minMw && maxMw > 0)
        {
            power = new PowerLimitInfo(minMw / 1000.0, maxMw / 1000.0, defMw / 1000.0, curMw / 1000.0);
        }

        OffsetRange? core = ReadRange(n, "nvmlDeviceGetGpcClkMinMaxVfOffset");
        OffsetRange? memory = ReadRange(n, "nvmlDeviceGetMemClkMinMaxVfOffset");
        int coreOffset = 0, memoryOffset = 0;
        if (core != null && n.GetInt("nvmlDeviceGetGpcClkVfOffset", device, out coreOffset) != Nvml.Success)
        {
            core = null;
        }
        if (memory != null && n.GetInt("nvmlDeviceGetMemClkVfOffset", device, out memoryOffset) != Nvml.Success)
        {
            memory = null;
        }

        FanInfo? fans = null;
        if (n.GetUInt("nvmlDeviceGetNumFans", device, out uint count) == Nvml.Success && count > 0 &&
            n.GetUIntPair("nvmlDeviceGetMinMaxFanSpeed", device, out uint minFan, out uint maxFan) == Nvml.Success && maxFan > minFan && maxFan <= 100)
        {
            fanCount = (int)count;
            fans = new FanInfo((int)count, (int)minFan, (int)maxFan);
        }

        NvapiPstates? nvapi = pstates.Value;
        PstateClocks? p = nvapi?.Read();
        int? stockMemory = n.GetUIntArg("nvmlDeviceGetMaxClockInfo", device, Nvml.ClockMem, out uint maxMem) == Nvml.Success ? (int)maxMem : null;
        if (stockMemory == null && p is { BaseMemoryMHz: > 0 })
        {
            // Частота P0 в Pstates20 уже включает текущее смещение.
            stockMemory = p.BaseMemoryMHz - p.MemoryOffset;
        }

        return new GpuControlInfo
        {
            Power = power,
            NvmlCore = core,
            NvmlMemory = memory,
            NvmlCoreOffset = coreOffset,
            NvmlMemoryOffset = memoryOffset,
            Pstates = p,
            CanWritePstates = nvapi?.CanWrite == true,
            Fans = fans,
            StockMemoryMHz = stockMemory,
        };
    }

    public void SetPowerLimit(double watts) =>
        Check(Require().SetUInt("nvmlDeviceSetPowerManagementLimit", device, (uint)Math.Round(watts * 1000)), "лимит мощности");

    public void SetNvmlOffsets(int coreMHz, int memoryMHz)
    {
        Nvml n = Require();
        GpuControlInfo info = ReadInfo();
        if (!info.HasNvmlOffsets || (info.NvmlMemory == null && memoryMHz != 0))
        {
            throw new InvalidOperationException("Не удалось прочитать текущие смещения видеокарты.");
        }
        Check(n.SetInt("nvmlDeviceSetGpcClkVfOffset", device, coreMHz), "смещение частоты ядра");
        if (info.NvmlMemory != null)
        {
            Check(n.SetInt("nvmlDeviceSetMemClkVfOffset", device, memoryMHz), "смещение частоты памяти");
        }
    }

    public void SetPstateOffsets(int coreMHz, int? memoryMHz)
    {
        NvapiPstates nvapi = pstates.Value ?? throw new InvalidOperationException("NVAPI недоступен");
        nvapi.SetOffsets(coreMHz, memoryMHz);
    }

    public void SetFans(int percent)
    {
        Nvml n = Require();
        if (GpuRules.MustReturnFansToAuto(true, Read().TemperatureC))
        {
            throw new InvalidOperationException("Ручной режим недоступен. Проверьте температуру видеокарты и показания датчика.");
        }
        fans.SetManual(EnsureFanCount(), percent,
            i => Check(n.SetUIntUInt("nvmlDeviceSetFanSpeed_v2", device, i, (uint)percent), "обороты вентилятора"),
            i => Check(n.SetUInt("nvmlDeviceSetDefaultFanSpeed_v2", device, i), "автоматический режим вентилятора"));
    }

    public void SetFansAuto()
    {
        Nvml n = Require();
        fans.Reset(EnsureFanCount(),
            i => Check(n.SetUInt("nvmlDeviceSetDefaultFanSpeed_v2", device, i), "автоматический режим вентилятора"));
    }

    public void Dispose()
    {
        // NVML остаётся загруженной до конца работы программы.
    }

    private static void Check(int status, string what)
    {
        if (status != Nvml.Success)
        {
            throw new InvalidOperationException($"Не удалось изменить {what}: {Nvml.ErrorText(status)}");
        }
    }

    private int EnsureFanCount()
    {
        if (fanCount == 0 && Require().GetUInt("nvmlDeviceGetNumFans", device, out uint count) == Nvml.Success)
        {
            fanCount = (int)count;
        }

        return fanCount > 0 ? fanCount : throw new InvalidOperationException("У видеокарты нет управляемых вентиляторов");
    }

    private OffsetRange? ReadRange(Nvml n, string function) =>
        n.GetIntPair(function, device, out int min, out int max) == Nvml.Success && max > min ? new OffsetRange(min, max) : null;

    private Nvml Require() => IsAvailable ? nvml! : throw new InvalidOperationException("NVML недоступна");
}

/// <summary>Даже если один вентилятор не ответил, остальные должны вернуться под управление драйвера.</summary>
internal sealed class FanControl
{
    private readonly object sync = new();
    private int? manualPercent;

    public int? ManualPercent
    {
        get { lock (sync) { return manualPercent; } }
    }

    public void SetManual(int count, int percent, Action<uint> set, Action<uint> reset)
    {
        lock (sync)
        {
            manualPercent = percent;
            try
            {
                for (uint i = 0; i < count; i++)
                {
                    set(i);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Reset(count, reset);
                throw;
            }
        }
    }

    public void Reset(int count, Action<uint> reset)
    {
        lock (sync)
        {
            Exception? failure = null;
            for (uint i = 0; i < count; i++)
            {
                try
                {
                    reset(i);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failure ??= ex;
                }
            }
            if (failure != null)
            {
                throw new InvalidOperationException("Не все вентиляторы вернулись в автоматический режим. " + failure.Message, failure);
            }
            manualPercent = null;
        }
    }
}
