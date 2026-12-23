namespace Kalibr.Core.SystemApi;

public interface IMemoryCompression
{
    bool? GetEnabled();
    void SetEnabled(bool enabled);
}

public sealed record GpuScalingState(uint DisplayId, uint Mode);

public interface IGpuScaling
{
    GpuScalingState? Read();
    void Set(uint displayId, uint mode);
}

/// <summary>Задачи планировщика (COM Task Scheduler).</summary>
public interface IScheduledTasks
{
    /// <summary>null — задачи нет.</summary>
    bool? GetEnabled(string path);

    void SetEnabled(string path, bool enabled);
}

/// <summary>Журналы событий (EventLogConfiguration).</summary>
public interface IEventLogs
{
    /// <summary>null — журнала нет.</summary>
    bool? GetEnabled(string name);

    void SetEnabled(string name, bool enabled);
}

/// <summary>Схемы электропитания (powrprof).</summary>
public interface IPowerSchemes
{
    Guid GetActive();

    void SetActive(Guid scheme);

    bool Exists(Guid scheme);

    /// <summary>Вернуть отсутствующую штатную схему из настроек Windows по её исходному GUID.</summary>
    void RestoreDefault(Guid scheme);

    void Delete(Guid scheme);

    /// <summary>null — параметра нет в схеме.</summary>
    uint? Read(Guid scheme, Guid subgroup, Guid setting, bool ac);

    void Write(Guid scheme, Guid subgroup, Guid setting, bool ac, uint value);
}

/// <summary>SystemParametersInfo: логические параметры, анимация окон, мышь, двойной щелчок, обои.</summary>
public interface ISystemParameters
{
    bool GetFlag(uint getAction);

    /// <summary>byUiParam: значение передаётся в uiParam (SPI_SETFONTSMOOTHING, SPI_SETDRAGFULLWINDOWS), иначе в pvParam.</summary>
    void SetFlag(uint setAction, bool value, bool byUiParam);

    bool GetMinMaxAnimation();

    void SetMinMaxAnimation(bool enabled);

    /// <summary>Применить ускорение мыши (MouseThreshold1, MouseThreshold2, MouseSpeed).</summary>
    void SetMouse(int threshold1, int threshold2, int speed);

    void SetDoubleClickTime(int milliseconds);

    string GetWallpaper();

    void SetWallpaper(string path);

    /// <summary>Цвет рабочего стола (COLOR_DESKTOP).</summary>
    void SetDesktopColor(byte r, byte g, byte b);

    /// <summary>Разослать WM_SETTINGCHANGE с указанной строкой (ImmersiveColorSet, Environment…).</summary>
    void BroadcastSettingChange(string area);
}

public sealed record NvSetting(uint Value, bool IsDefault);

/// <summary>Настройки драйвера NVIDIA через NVAPI DRS, глобальный профиль.</summary>
public interface INvidiaSettings
{
    bool IsAvailable { get; }

    /// <summary>null — параметр не задан и драйвер не знает его значения.</summary>
    NvSetting? Get(uint settingId);

    /// <summary>Имя параметра, которое возвращает драйвер (для проверки ID).</summary>
    string? GetName(uint settingId);

    void Set(uint settingId, uint value);

    void RestoreDefault(uint settingId);
}

public sealed record DisplayModeInfo(string DeviceName, string Name, int Width, int Height, int CurrentHz, int MaxHz);

/// <summary>Режимы мониторов.</summary>
public interface IDisplayModes
{
    IReadOnlyList<DisplayModeInfo> List();

    /// <summary>Сменить частоту при текущем разрешении. false — Windows не приняла режим.</summary>
    bool SetFrequency(string deviceName, int hz);
}

public enum ReservedStorageOutcome
{
    Done,
    Busy,
    Failed,
}

public sealed record ReservedStorageResult(ReservedStorageOutcome Outcome, string WindowsMessage);

/// <summary>Зарезервированное хранилище Windows.</summary>
public interface IReservedStorage
{
    /// <summary>true — включено, false — выключено, null — неизвестно.</summary>
    bool? IsEnabled();

    ReservedStorageResult SetEnabled(bool enabled);
}

public sealed record PinnedItem(string Name);

/// <summary>Закреплённые значки панели задач.</summary>
public interface ITaskbarPins
{
    IReadOnlyList<PinnedItem> Pinned();

    /// <summary>Копия ярлыков и раздела Taskband; возвращает данные для журнала отката.</summary>
    Dictionary<string, string?> Backup();

    /// <summary>Открепить всё, кроме проводника. Возвращает число откреплённых.</summary>
    int UnpinAllExceptExplorer();

    void Restore(IReadOnlyDictionary<string, string?> backup);
}

public sealed record NetAdapterRef(string InstanceGuid, string Name);

/// <summary>Физические сетевые адаптеры (без виртуальных и Bluetooth).</summary>
public interface INetworkAdapters
{
    IReadOnlyList<NetAdapterRef> Physical();
}

/// <summary>Действия оболочки после применения: перезапуск проводника и службы уведомлений.</summary>
public interface IShellActions
{
    void RestartExplorer();

    void RestartNotificationService();
}
