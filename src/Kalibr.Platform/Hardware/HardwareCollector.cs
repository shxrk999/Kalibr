using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Kalibr.Core.Hardware;
using Kalibr.Core.Registry;
using Kalibr.Platform.Interop;

namespace Kalibr.Platform.Hardware;

/// <summary>
/// Сбор сведений о ПК: WMI/CIM, реестр, CfgMgr32, EnumDisplaySettings. Только чтение.
/// Каждый раздел собирается отдельно: ошибка в одном не мешает остальным.
/// </summary>
public sealed class HardwareCollector
{
    private const string GpuClassKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private static readonly int[] LaptopChassis = { 8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32 };

    private readonly IRegistry registry;
    private readonly List<string> warnings = new();

    public HardwareCollector(IRegistry registry)
    {
        this.registry = registry;
    }

    /// <summary>Собирает снимок; progress получает название текущего раздела.</summary>
    public HardwareSnapshot Collect(Action<string>? progress = null, CancellationToken token = default)
    {
        warnings.Clear();
        T Step<T>(string title, Func<T> read, T fallback)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(title);
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or InvalidOperationException or IOException or COMException or FormatException or ArgumentException)
            {
                warnings.Add($"{title}: {ex.Message}");
                return fallback;
            }
        }

        CpuInfo cpu = Step("Процессор", ReadCpu, new CpuInfo());
        IReadOnlyList<GpuInfo> gpus = Step("Видеокарта", ReadGpus, Array.Empty<GpuInfo>());
        IReadOnlyList<MemoryModule> memory = Step("Память", ReadMemory, Array.Empty<MemoryModule>());
        IReadOnlyList<DiskInfo> disks = Step("Диски", ReadDisks, Array.Empty<DiskInfo>());
        (long free, long size) = Step("Свободное место", ReadSystemDrive, (0L, 0L));
        IReadOnlyList<MonitorInfo> monitors = Step("Мониторы", ReadMonitors, Array.Empty<MonitorInfo>());
        IReadOnlyList<NetworkInfo> networks = Step("Сеть", ReadNetworks, Array.Empty<NetworkInfo>());
        OsInfo os = Step("Windows", ReadOs, new OsInfo());
        BoardInfo board = Step("Материнская плата", ReadBoard, new BoardInfo());
        bool laptop = Step("Тип ПК", ReadIsLaptop, false);
        bool? hvci = Step("Целостность памяти", ReadMemoryIntegrity, (bool?)null);
        bool? windowed = Step("Оптимизация для игр в окне", ReadWindowedOptimization, (bool?)null);

        return new HardwareSnapshot
        {
            TakenAt = DateTime.Now,
            Cpu = cpu,
            Gpus = gpus,
            Memory = memory,
            Disks = disks,
            SystemDriveFreeBytes = free,
            SystemDriveSizeBytes = size,
            Monitors = monitors,
            Networks = networks,
            Os = os,
            Board = board,
            IsLaptop = laptop,
            MemoryIntegrityOn = hvci,
            DefenderRealtimeOn = Step("Защита Defender в реальном времени", ReadDefender, (bool?)null),
            SystemVolumeEncryption = Step("Шифрование диска Windows", ReadEncryption, (VolumeEncryptionState?)null),
            WindowedGameOptimization = windowed,
            Warnings = warnings.ToArray(),
        };
    }

    private static bool? ReadDefender() =>
        Query("SELECT RealTimeProtectionEnabled FROM MSFT_MpComputerStatus", new ManagementScope(@"\\.\root\Microsoft\Windows\Defender"))
            .FirstOrDefault()?["RealTimeProtectionEnabled"] as bool?;

    private static VolumeEncryptionState? ReadEncryption()
    {
        string? drive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        var scope = new ManagementScope(@"\\.\root\cimv2\Security\MicrosoftVolumeEncryption");
        scope.Options.Authentication = AuthenticationLevel.PacketPrivacy;
        var volume = Query("SELECT DriveLetter, ConversionStatus FROM Win32_EncryptableVolume", scope)
            .FirstOrDefault(v => string.Equals(v["DriveLetter"] as string, drive, StringComparison.OrdinalIgnoreCase));
        return volume?["ConversionStatus"] is uint code && code <= 5 ? (VolumeEncryptionState)code : null;
    }

    // Процессор

    private static CpuInfo ReadCpu()
    {
        var rows = Query("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
        if (rows.Count == 0)
        {
            return new CpuInfo();
        }

        return new CpuInfo
        {
            Name = Str(rows[0]["Name"]).Trim(),
            Manufacturer = Str(rows[0]["Manufacturer"]),
            Sockets = rows.Count,
            Cores = rows.Sum(r => Int(r["NumberOfCores"])),
            Threads = rows.Sum(r => Int(r["NumberOfLogicalProcessors"])),
            BaseClockMHz = Int(rows[0]["MaxClockSpeed"]),
        };
    }

    // Видеокарта

    private IReadOnlyList<GpuInfo> ReadGpus()
    {
        var result = new List<GpuInfo>();
        foreach (ManagementBaseObject row in Query("SELECT Name, PNPDeviceID, AdapterRAM, DriverVersion, DriverDate, ConfigManagerErrorCode FROM Win32_VideoController"))
        {
            string pnp = Str(row["PNPDeviceID"]);
            if (!pnp.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
            {
                continue; // удалённый рабочий стол, виртуальные адаптеры
            }

            string name = Str(row["Name"]);
            int error = Int(row["ConfigManagerErrorCode"]);
            bool basic = name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Базовый видеоадаптер", StringComparison.OrdinalIgnoreCase);
            long vram = Optional("Видеопамять", () => (long?)ReadVram(pnp)) ?? 0;
            if (vram <= 0)
            {
                vram = (long)UInt(row["AdapterRAM"]);
            }

            result.Add(new GpuInfo
            {
                Name = name,
                Vendor = GpuCatalog.VendorFromPnpId(pnp),
                PnpDeviceId = pnp,
                VramBytes = vram,
                DriverVersion = basic ? null : NullIfEmpty(Str(row["DriverVersion"])),
                DriverDate = CimDate(row["DriverDate"]),
                HasDriverProblem = basic || error != 0,
                PcieCurrentWidth = (int?)DeviceProperties.PcieCurrentLinkWidth(pnp),
                PcieMaxWidth = (int?)DeviceProperties.PcieMaxLinkWidth(pnp),
                PcieCurrentGen = (int?)DeviceProperties.PcieCurrentLinkSpeed(pnp),
                PcieMaxGen = (int?)DeviceProperties.PcieMaxLinkSpeed(pnp),
                LargestBarBytes = Optional("Resizable BAR", () => ReadLargestBar(pnp)),
            });
        }

        return result;
    }

    /// <summary>Объём видеопамяти: HardwareInformation.qwMemorySize в разделе класса Display (AdapterRAM ограничен 4 ГБ).</summary>
    private long ReadVram(string pnpDeviceId)
    {
        foreach (string sub in registry.GetSubKeyNames(GpuClassKey))
        {
            string key = GpuClassKey + "\\" + sub;
            if (registry.GetValue(key, "MatchingDeviceId")?.Data is not string matching ||
                !pnpDeviceId.StartsWith(matching, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            RegValue? qw = registry.GetValue(key, "HardwareInformation.qwMemorySize");
            if (qw?.Data is long q)
            {
                return q;
            }

            if (qw?.Data is byte[] bytes && bytes.Length >= 8)
            {
                return BitConverter.ToInt64(bytes, 0);
            }

            RegValue? dw = registry.GetValue(key, "HardwareInformation.MemorySize");
            if (dw?.Data is int d)
            {
                return (uint)d;
            }

            if (dw?.Data is byte[] b4 && b4.Length >= 4)
            {
                return BitConverter.ToUInt32(b4, 0);
            }
        }

        return 0;
    }

    /// <summary>
    /// Самое большое окно памяти устройства — по нему виден Resizable BAR.
    /// Связь устройства и диапазонов — Win32_PNPAllocatedResource (Antecedent — Win32_DeviceMemoryAddress, Dependent — Win32_PnPEntity).
    /// </summary>
    private static long? ReadLargestBar(string pnpDeviceId)
    {
        var ranges = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (ManagementBaseObject row in Query("SELECT StartingAddress, EndingAddress FROM Win32_DeviceMemoryAddress"))
        {
            ulong start = UInt(row["StartingAddress"]);
            ulong end = UInt(row["EndingAddress"]);
            if (end > start)
            {
                ranges[start.ToString(CultureInfo.InvariantCulture)] = end - start + 1;
            }
        }

        long largest = 0;
        foreach (ManagementBaseObject row in Query("SELECT Antecedent, Dependent FROM Win32_PNPAllocatedResource"))
        {
            string dependent = Str(row["Dependent"]).Replace(@"\\", @"\", StringComparison.Ordinal);
            string antecedent = Str(row["Antecedent"]);
            if (!dependent.Contains(pnpDeviceId, StringComparison.OrdinalIgnoreCase) ||
                !antecedent.Contains("Win32_DeviceMemoryAddress", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int q = antecedent.IndexOf('"', StringComparison.Ordinal);
            string start = q >= 0 ? antecedent[(q + 1)..].TrimEnd('"') : string.Empty;
            if (ranges.TryGetValue(start, out ulong size))
            {
                largest = Math.Max(largest, (long)size);
            }
        }

        return largest > 0 ? largest : null;
    }

    /// <summary>Необязательное значение: ошибка записывается в предупреждения и не мешает остальному.</summary>
    private T? Optional<T>(string what, Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or InvalidOperationException or COMException or ArgumentException)
        {
            warnings.Add($"{what}: {ex.Message}");
            return default;
        }
    }

    // Память

    private static IReadOnlyList<MemoryModule> ReadMemory()
    {
        return Query("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, Manufacturer, PartNumber, BankLabel, DeviceLocator FROM Win32_PhysicalMemory")
            .Select(r => new MemoryModule
            {
                CapacityBytes = (long)UInt(r["Capacity"]),
                SpeedMHz = Int(r["Speed"]),
                ConfiguredMHz = Int(r["ConfiguredClockSpeed"]),
                Type = MemoryInfo.TypeName(Int(r["SMBIOSMemoryType"])),
                Manufacturer = Str(r["Manufacturer"]).Trim(),
                PartNumber = Str(r["PartNumber"]).Trim(),
                BankLabel = Str(r["BankLabel"]).Trim(),
                DeviceLocator = Str(r["DeviceLocator"]).Trim(),
            })
            .Where(m => m.CapacityBytes > 0)
            .ToArray();
    }

    // Диски

    private static IReadOnlyList<DiskInfo> ReadDisks()
    {
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
        string systemLetter = Path.GetPathRoot(Environment.SystemDirectory)?[..1] ?? "C";
        int? systemDisk = Query("SELECT DiskNumber, DriveLetter FROM MSFT_Partition", scope)
            .Where(p => p["DriveLetter"] is char c && char.ToUpperInvariant(c).ToString() == systemLetter.ToUpperInvariant())
            .Select(p => (int?)Int(p["DiskNumber"]))
            .FirstOrDefault();

        return Query("SELECT DeviceId, FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk", scope)
            .Select(d =>
            {
                int bus = Int(d["BusType"]);
                int media = Int(d["MediaType"]);
                return new DiskInfo
                {
                    Model = Str(d["FriendlyName"]).Trim(),
                    Bus = BusText(bus),
                    Media = bus == 17 ? DiskMedia.Nvme : media switch
                    {
                        3 => DiskMedia.Hdd,
                        4 => DiskMedia.Ssd,
                        _ => DiskMedia.Unknown,
                    },
                    SizeBytes = (long)UInt(d["Size"]),
                    IsSystem = int.TryParse(Str(d["DeviceId"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id == systemDisk,
                };
            })
            .OrderByDescending(d => d.IsSystem)
            .ToArray();
    }

    private static (long Free, long Size) ReadSystemDrive()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
        return (drive.AvailableFreeSpace, drive.TotalSize);
    }

    private static string BusText(int bus) => bus switch
    {
        17 => "NVMe",
        11 => "SATA",
        7 => "USB",
        8 => "RAID",
        10 => "SAS",
        _ => string.Empty,
    };

    // Мониторы

    private static IReadOnlyList<MonitorInfo> ReadMonitors()
    {
        Dictionary<string, string> names = ReadMonitorNames();
        var result = new List<MonitorInfo>();
        var adapter = DisplayNative.DisplayDevice.Create();
        for (uint i = 0; DisplayNative.EnumDisplayDevices(null, i, ref adapter, 0); i++, adapter = DisplayNative.DisplayDevice.Create())
        {
            if ((adapter.StateFlags & DisplayNative.DisplayDeviceAttachedToDesktop) == 0 || (adapter.StateFlags & DisplayNative.DisplayDeviceMirroringDriver) != 0)
            {
                continue;
            }

            string deviceName = adapter.Name;
            var current = DisplayNative.DevMode.Create();
            if (!DisplayNative.EnumDisplaySettings(deviceName, DisplayNative.EnumCurrentSettings, ref current))
            {
                continue;
            }

            int maxHz = (int)current.DisplayFrequency;
            var mode = DisplayNative.DevMode.Create();
            for (int m = 0; DisplayNative.EnumDisplaySettings(deviceName, m, ref mode); m++, mode = DisplayNative.DevMode.Create())
            {
                if (mode.PelsWidth == current.PelsWidth && mode.PelsHeight == current.PelsHeight && mode.DisplayFrequency > maxHz && mode.DisplayFrequency < 1000)
                {
                    maxHz = (int)mode.DisplayFrequency;
                }
            }

            string name = adapter.Description;
            var monitor = DisplayNative.DisplayDevice.Create();
            if (DisplayNative.EnumDisplayDevices(deviceName, 0, ref monitor, DisplayNative.EddGetDeviceInterfaceName) &&
                names.TryGetValue(InterfaceToInstance(monitor.Id), out string? friendly))
            {
                name = friendly;
            }
            else if (DisplayNative.EnumDisplayDevices(deviceName, 0, ref monitor, 0))
            {
                name = monitor.Description;
            }

            result.Add(new MonitorInfo
            {
                Name = name,
                DeviceName = deviceName,
                Width = (int)current.PelsWidth,
                Height = (int)current.PelsHeight,
                CurrentHz = (int)current.DisplayFrequency,
                MaxHz = maxHz,
            });
        }

        return result;
    }

    /// <summary>Сопоставляет идентификатор экземпляра монитора с названием из EDID (WmiMonitorID).</summary>
    private static Dictionary<string, string> ReadMonitorNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ManagementBaseObject row in Query("SELECT InstanceName, UserFriendlyName FROM WmiMonitorID", new ManagementScope(@"\\.\root\wmi")))
            {
                string instance = Str(row["InstanceName"]);
                int suffix = instance.LastIndexOf('_');
                if (suffix > 0)
                {
                    instance = instance[..suffix];
                }

                if (row["UserFriendlyName"] is ushort[] chars)
                {
                    string friendly = new string(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim();
                    if (friendly.Length > 0)
                    {
                        names[instance] = friendly;
                    }
                }
            }
        }
        catch (ManagementException)
        {
            // Нет данных EDID — останутся имена из EnumDisplayDevices.
        }

        return names;
    }

    /// <summary>Преобразует путь интерфейса монитора в идентификатор экземпляра устройства.</summary>
    internal static string InterfaceToInstance(string interfaceName)
    {
        string s = interfaceName;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            s = s[4..];
        }

        int guid = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0)
        {
            s = s[..guid];
        }

        return s.Replace('#', '\\');
    }

    // Сеть

    private static IReadOnlyList<NetworkInfo> ReadNetworks()
    {
        var scope = new ManagementScope(@"\\.\root\StandardCimv2");
        return Query("SELECT InterfaceDescription, Speed, MediaConnectState, NdisPhysicalMedium, HardwareInterface, Virtual FROM MSFT_NetAdapter", scope)
            .Where(n => n["HardwareInterface"] is true && n["Virtual"] is not true)
            .Select(n => new NetworkInfo
            {
                Name = Str(n["InterfaceDescription"]),
                SpeedBps = (long)UInt(n["Speed"]),
                IsConnected = Int(n["MediaConnectState"]) == 1,

                // NDIS_PHYSICAL_MEDIUM: 1 — WirelessLan, 9 — Native802_11
                IsWireless = Int(n["NdisPhysicalMedium"]) is 1 or 9,
            })
            .OrderByDescending(n => n.IsConnected)
            .ToArray();
    }

    // Windows и плата

    private OsInfo ReadOs()
    {
        const string key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        int build = int.TryParse(registry.GetValue(key, "CurrentBuildNumber")?.Data as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : Environment.OSVersion.Version.Build;
        string product = registry.GetValue(key, "ProductName")?.Data as string ?? "Windows";

        // В реестре Windows 11 по-прежнему называется «Windows 10».
        if (build >= 22000)
        {
            product = product.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
        }

        return new OsInfo
        {
            ProductName = product,
            DisplayVersion = registry.GetValue(key, "DisplayVersion")?.Data as string ?? registry.GetValue(key, "ReleaseId")?.Data as string ?? string.Empty,
            Build = build,
            Ubr = registry.GetValue(key, "UBR")?.Data is int ubr ? ubr : 0,
        };
    }

    private static BoardInfo ReadBoard()
    {
        var board = Query("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        var system = Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
        return new BoardInfo
        {
            Manufacturer = Str(board?["Manufacturer"]).Trim(),
            Product = Str(board?["Product"]).Trim(),
            BiosVersion = Str(bios?["SMBIOSBIOSVersion"]).Trim(),
            BiosDate = CimDate(bios?["ReleaseDate"]),
            SystemManufacturer = Str(system?["Manufacturer"]).Trim(),
            SystemModel = Str(system?["Model"]).Trim(),
        };
    }

    public static bool ReadIsLaptop()
    {
        foreach (ManagementBaseObject row in Query("SELECT ChassisTypes FROM Win32_SystemEnclosure"))
        {
            if (row["ChassisTypes"] is ushort[] types && types.Any(t => LaptopChassis.Contains(t)))
            {
                return true;
            }
        }

        return Query("SELECT Name FROM Win32_Battery").Count > 0;
    }

    /// <summary>«Целостность памяти»: Win32_DeviceGuard.SecurityServicesRunning содержит 2 (HVCI).</summary>
    private static bool? ReadMemoryIntegrity()
    {
        var row = Query("SELECT SecurityServicesRunning FROM Win32_DeviceGuard", new ManagementScope(@"\\.\root\Microsoft\Windows\DeviceGuard")).FirstOrDefault();
        if (row?["SecurityServicesRunning"] is uint[] running)
        {
            return running.Contains(2u);
        }

        return null;
    }

    /// <summary>DirectXUserGlobalSettings: «SwapEffectUpgradeEnable=1;» (null — не задано).</summary>
    private bool? ReadWindowedOptimization()
    {
        string? settings = registry.GetValue(@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings")?.Data as string;
        return DirectXSettings.Parse(settings).TryGetValue("SwapEffectUpgradeEnable", out string? v) ? v == "1" : null;
    }

    // Вспомогательное

    private static List<ManagementBaseObject> Query(string wql, ManagementScope? scope = null)
    {
        using var searcher = new ManagementObjectSearcher(scope ?? new ManagementScope(@"\\.\root\cimv2"), new ObjectQuery(wql));
        searcher.Options.Timeout = TimeSpan.FromSeconds(20);
        return searcher.Get().Cast<ManagementBaseObject>().ToList();
    }

    private static string Str(object? value) => value?.ToString() ?? string.Empty;

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static int Int(object? value) => value == null ? 0 : (int)Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static ulong UInt(object? value) => value == null ? 0 : Convert.ToUInt64(value, CultureInfo.InvariantCulture);

    private static DateTime? CimDate(object? value)
    {
        string s = Str(value);
        if (s.Length < 8)
        {
            return null;
        }

        try
        {
            return ManagementDateTimeConverter.ToDateTime(s).Date;
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.TryParseExact(s[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : null;
        }
    }
}
