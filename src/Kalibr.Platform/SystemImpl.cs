using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Hardware;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;
using Kalibr.Core.Tweaks;
using Kalibr.Platform.Nvidia;

namespace Kalibr.Platform.SystemImpl;

/// <summary>Все системные API в одном месте: контекст для настроек и обработчики отката.</summary>
public sealed class SystemApis
{
    private readonly Lazy<NvidiaDrs> nvidia = new(() => new NvidiaDrs());
    private readonly Lazy<NvidiaDisplayScaling> gpuScaling = new(() => new NvidiaDisplayScaling());
    private readonly Lazy<Kalibr.Platform.Gpu.NvidiaGpu> nvidiaGpu = new(() => new Kalibr.Platform.Gpu.NvidiaGpu());

    private readonly WindowsScheduledTasks tasks = new();

    public SystemApis(IRegistry registry, IServiceManager services, string dataDirectory)
    {
        Registry = registry;
        Services = services;
        Taskbar = new WindowsTaskbarPins(registry, Path.Combine(dataDirectory, "backup"));
    }

    public IRegistry Registry { get; }

    public IServiceManager Services { get; }

    public IScheduledTasks Tasks => tasks;

    public Core.Autoruns.ILegacyEdgeTasks LegacyEdgeTasks { get; } = new Autoruns.WindowsLegacyEdgeTasks();

    public Kalibr.Core.Gpu.ILogonTasks LogonTasks => tasks;

    /// <summary>Видеокарта NVIDIA (NVML и NVAPI), загружается при первом обращении.</summary>
    public Kalibr.Platform.Gpu.NvidiaGpu NvidiaGpu => nvidiaGpu.Value;

    public IEventLogs EventLogs { get; } = new WindowsEventLogs();

    public IPowerSchemes Power { get; } = new WindowsPowerSchemes();

    public ISystemParameters Spi { get; } = new WindowsSystemParameters();

    public INvidiaSettings Nvidia => nvidia.Value;

    public IDisplayModes Displays { get; } = new WindowsDisplayModes();

    public IReservedStorage ReservedStorage { get; } = new WindowsReservedStorage();

    public ITaskbarPins Taskbar { get; }

    public INetworkAdapters Network { get; } = new WindowsNetworkAdapters();

    public IShellActions Shell { get; } = new WindowsShellActions();
    public IMemoryCompression MemoryCompression { get; } = new WindowsMemoryCompression();
    public Core.Security.IDefenderFileExclusions DefenderFiles { get; } = new Security.DefenderFileExclusions();

    /// <summary>Сборка Windows: CurrentBuildNumber.UBR.</summary>
    public string BuildText
    {
        get
        {
            const string key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            string build = Registry.GetValue(key, "CurrentBuildNumber")?.Data as string ?? Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
            int ubr = Registry.GetValue(key, "UBR")?.Data is int u ? u : 0;
            return $"{build}.{ubr}";
        }
    }

    public TweakContext CreateContext(HardwareSnapshot? snapshot)
    {
        int build = int.TryParse(BuildText.Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : 0;
        long free = 0;
        try
        {
            free = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").AvailableFreeSpace;
        }
        catch (IOException)
        {
        }

        return new TweakContext
        {
            Registry = Registry,
            Services = Services,
            Tasks = Tasks,
            EventLogs = EventLogs,
            Power = Power,
            Spi = Spi,
            Nvidia = Nvidia,
            Displays = Displays,
            ReservedStorage = ReservedStorage,
            Taskbar = Taskbar,
            Network = Network,
            Shell = Shell,
            MemoryCompression = MemoryCompression,
            GpuScaling = gpuScaling.Value,
            Snapshot = snapshot,
            WindowsBuild = build,
            TotalMemoryBytes = snapshot?.TotalMemoryBytes is > 0 ? snapshot.TotalMemoryBytes : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            SystemDriveFreeBytes = free,
        };
    }

    /// <summary>Обработчики отката для всех видов изменений.</summary>
    public IEnumerable<IRestorer> Restorers()
    {
        yield return new RegistryRestorer(Registry);
        yield return new ServiceRestorer(Services);
        yield return new TaskRestorer(Tasks);
        yield return new Core.Autoruns.LegacyEdgeTaskRestorer(LegacyEdgeTasks);
        yield return new EventLogRestorer(EventLogs);
        yield return new PowerSchemeRestorer(Power);
        yield return new PowerSchemeRestorer(Power, restoreActive: false);
        yield return new PowerValueRestorer(Power);
        yield return new SpiRestorer(Spi, SpiFlagChange.KindName);
        yield return new SpiRestorer(Spi, SpiAnimationChange.KindName);
        yield return new WallpaperRestorer(Spi);
        yield return new NvidiaRestorer(Nvidia);
        yield return new MonitorRefreshRestorer(Displays);
        yield return new ReservedStorageRestorer(ReservedStorage);
        yield return new TaskbarRestorer(Taskbar);
        yield return new MemoryCompressionRestorer(MemoryCompression);
        yield return new Core.Security.GameFileExclusionRestorer(DefenderFiles);
        yield return new GpuScalingRestorer(gpuScaling.Value);
        yield return new Kalibr.Core.Gpu.GpuPowerRestorer(NvidiaGpu);
        yield return new Kalibr.Core.Gpu.GpuOffsetRestorer(NvidiaGpu);
        yield return new Kalibr.Core.Gpu.GpuFanRestorer(NvidiaGpu);
        yield return new Kalibr.Core.Gpu.LogonTaskRestorer(LogonTasks);
    }
}
