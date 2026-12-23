namespace Kalibr.Core.Hardware;

public enum GpuVendor
{
    Other,
    Nvidia,
    Amd,
    Intel,
}

public enum DiskMedia
{
    Unknown,
    Hdd,
    Ssd,
    Nvme,
}

public enum ChannelMode
{
    Unknown,
    Single,
    Dual,
    Triple,
    Quad,
}

public sealed record CpuInfo
{
    public string Name { get; init; } = string.Empty;

    public string Manufacturer { get; init; } = string.Empty;

    public int Sockets { get; init; } = 1;

    public int Cores { get; init; }

    public int Threads { get; init; }

    /// <summary>Базовая частота, МГц.</summary>
    public int BaseClockMHz { get; init; }
}

public sealed record GpuInfo
{
    public string Name { get; init; } = string.Empty;

    public GpuVendor Vendor { get; init; }

    public string PnpDeviceId { get; init; } = string.Empty;

    public long VramBytes { get; init; }

    /// <summary>Версия драйвера, как её показывает Windows (32.0.15.8278).</summary>
    public string? DriverVersion { get; init; }

    public DateTime? DriverDate { get; init; }

    /// <summary>Устройство работает без драйвера производителя (базовый видеоадаптер или ошибка).</summary>
    public bool HasDriverProblem { get; init; }

    public int? PcieCurrentWidth { get; init; }

    public int? PcieMaxWidth { get; init; }

    /// <summary>Поколение PCIe: 1 — 2,5 ГТ/с, 2 — 5, 3 — 8, 4 — 16, 5 — 32.</summary>
    public int? PcieCurrentGen { get; init; }

    public int? PcieMaxGen { get; init; }

    /// <summary>Самый большой диапазон памяти устройства (окно BAR), байт.</summary>
    public long? LargestBarBytes { get; init; }

    public bool IsIntegrated => Vendor == GpuVendor.Intel && !Name.Contains("Arc", StringComparison.OrdinalIgnoreCase);
}

public sealed record MemoryModule
{
    public long CapacityBytes { get; init; }

    /// <summary>Скорость из SMBIOS (то, что сообщает BIOS), МГц.</summary>
    public int SpeedMHz { get; init; }

    /// <summary>Текущая скорость, МГц.</summary>
    public int ConfiguredMHz { get; init; }

    public string Type { get; init; } = string.Empty;

    public string Manufacturer { get; init; } = string.Empty;

    public string PartNumber { get; init; } = string.Empty;

    public string BankLabel { get; init; } = string.Empty;

    public string DeviceLocator { get; init; } = string.Empty;
}

public sealed record DiskInfo
{
    public string Model { get; init; } = string.Empty;

    public DiskMedia Media { get; init; }

    public string Bus { get; init; } = string.Empty;

    public long SizeBytes { get; init; }

    public bool IsSystem { get; init; }
}

public sealed record MonitorInfo
{
    public string Name { get; init; } = string.Empty;

    public string DeviceName { get; init; } = string.Empty;

    public int Width { get; init; }

    public int Height { get; init; }

    public int CurrentHz { get; init; }

    /// <summary>Максимальная частота при текущем разрешении.</summary>
    public int MaxHz { get; init; }
}

public sealed record NetworkInfo
{
    public string Name { get; init; } = string.Empty;

    public long SpeedBps { get; init; }

    public bool IsWireless { get; init; }

    public bool IsConnected { get; init; }
}

public sealed record OsInfo
{
    public string ProductName { get; init; } = string.Empty;

    public string DisplayVersion { get; init; } = string.Empty;

    public int Build { get; init; }

    public int Ubr { get; init; }

    public bool IsWindows11 => Build >= 22000;

    public string BuildText => $"{Build}.{Ubr}";
}

public sealed record BoardInfo
{
    public string Manufacturer { get; init; } = string.Empty;

    public string Product { get; init; } = string.Empty;

    public string BiosVersion { get; init; } = string.Empty;

    public DateTime? BiosDate { get; init; }

    public string SystemManufacturer { get; init; } = string.Empty;

    public string SystemModel { get; init; } = string.Empty;
}

/// <summary>Снимок железа и настроек, на котором строятся карточки и рекомендации.</summary>
public sealed record HardwareSnapshot
{
    public DateTime TakenAt { get; init; } = DateTime.Now;

    public CpuInfo Cpu { get; init; } = new();

    public IReadOnlyList<GpuInfo> Gpus { get; init; } = Array.Empty<GpuInfo>();

    public IReadOnlyList<MemoryModule> Memory { get; init; } = Array.Empty<MemoryModule>();

    public long SystemDriveFreeBytes { get; init; }

    public long SystemDriveSizeBytes { get; init; }

    public IReadOnlyList<DiskInfo> Disks { get; init; } = Array.Empty<DiskInfo>();

    public IReadOnlyList<MonitorInfo> Monitors { get; init; } = Array.Empty<MonitorInfo>();

    public IReadOnlyList<NetworkInfo> Networks { get; init; } = Array.Empty<NetworkInfo>();

    public OsInfo Os { get; init; } = new();

    public BoardInfo Board { get; init; } = new();

    public bool IsLaptop { get; init; }

    /// <summary>Включена ли «Целостность памяти» (HVCI).</summary>
    public bool? MemoryIntegrityOn { get; init; }

    public bool? DefenderRealtimeOn { get; init; }

    public VolumeEncryptionState? SystemVolumeEncryption { get; init; }

    /// <summary>«Оптимизация для игр в оконном режиме»: true/false, null — не задано (значение Windows по умолчанию).</summary>
    public bool? WindowedGameOptimization { get; init; }

    /// <summary>Что не удалось прочитать (для журнала).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public long TotalMemoryBytes => Memory.Sum(m => m.CapacityBytes);

    /// <summary>Основная видеокарта: дискретная, если есть.</summary>
    public GpuInfo? PrimaryGpu =>
        Gpus.Where(g => !g.IsIntegrated).OrderByDescending(g => g.VramBytes).FirstOrDefault() ?? Gpus.FirstOrDefault();

    public DiskInfo? SystemDisk => Disks.FirstOrDefault(d => d.IsSystem);
}

// Значения ConversionStatus, которые возвращает Win32_EncryptableVolume.
public enum VolumeEncryptionState
{
    Decrypted, Encrypted, Encrypting, Decrypting, EncryptionPaused, DecryptionPaused,
}
