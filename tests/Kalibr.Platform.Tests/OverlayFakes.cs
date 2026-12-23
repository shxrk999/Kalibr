using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.Tests;

/// <summary>
/// Реестр «поверх» настоящего: чтение — из настоящего реестра этого ПК, запись — только в память.
/// Позволяет применить и откатить все пункты на реальных данных, ничего не меняя в Windows.
/// </summary>
internal sealed class OverlayRegistry : IRegistry
{
    private readonly IRegistry real;
    private readonly Dictionary<string, RegValue?> overrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> createdKeys = new(StringComparer.OrdinalIgnoreCase);

    public OverlayRegistry(IRegistry real)
    {
        this.real = real;
    }

    public IReadOnlyDictionary<string, RegValue?> Overrides => overrides;

    public int Writes { get; private set; }

    public RegValue? RealValue(string keyPath, string name) => real.GetValue(keyPath, name);

    public RegValue? GetValue(string keyPath, string name) =>
        overrides.TryGetValue(Id(keyPath, name), out RegValue? v) ? v : SafeReal(() => real.GetValue(keyPath, name));

    public void SetValue(string keyPath, string name, RegValue value)
    {
        string key = RegPath.Normalize(keyPath);
        for (string? k = key; k != null && k.Contains('\\') && !real.KeyExists(k); k = RegPath.Parent(k))
        {
            createdKeys.Add(k);
        }

        overrides[Id(key, name)] = value;
        Writes++;
    }

    public bool DeleteValue(string keyPath, string name)
    {
        bool existed = GetValue(keyPath, name) != null;
        overrides[Id(keyPath, name)] = null;
        Writes++;
        return existed;
    }

    public bool KeyExists(string keyPath) => createdKeys.Contains(RegPath.Normalize(keyPath)) || real.KeyExists(keyPath);

    public bool DeleteKeyIfEmpty(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        if (!createdKeys.Contains(key) || GetValueNames(key).Count > 0 || createdKeys.Any(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        createdKeys.Remove(key);
        return true;
    }

    public IReadOnlyList<string> GetSubKeyNames(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        var names = new HashSet<string>(SafeReal(() => real.GetSubKeyNames(key)) ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (string created in createdKeys.Where(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            names.Add(created[(key.Length + 1)..].Split('\\')[0]);
        }

        return names.ToArray();
    }

    public IReadOnlyList<string> GetValueNames(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        var names = new HashSet<string>(SafeReal(() => real.GetValueNames(key)) ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach ((string id, RegValue? value) in overrides)
        {
            int sep = id.LastIndexOf("::", StringComparison.Ordinal);
            if (!id[..sep].Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (value == null)
            {
                names.Remove(id[(sep + 2)..]);
            }
            else
            {
                names.Add(id[(sep + 2)..]);
            }
        }

        return names.ToArray();
    }

    public IReadOnlyCollection<string> CreatedKeys => createdKeys;

    private static string Id(string keyPath, string name) => RegPath.ValueTarget(keyPath, name);

    private static T? SafeReal<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}

/// <summary>Службы: состояние читается из Windows, изменения — только в памяти.</summary>
internal sealed class OverlayServices : IServiceManager
{
    private readonly IServiceManager real;
    private readonly Dictionary<string, ServiceState?> state = new(StringComparer.OrdinalIgnoreCase);

    public OverlayServices(IServiceManager real)
    {
        this.real = real;
    }

    public Dictionary<string, ServiceState?> Initial { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ServiceState? Get(string name)
    {
        if (!state.TryGetValue(name, out ServiceState? s))
        {
            s = real.Get(name);
            state[name] = s;
            Initial[name] = s;
        }

        return s;
    }

    public void SetStart(string name, ServiceStart start, bool delayedAutoStart) => state[name] = Get(name)! with { Start = start, DelayedAutoStart = delayedAutoStart };

    public void Stop(string name, TimeSpan timeout) => state[name] = Get(name)! with { Running = false };

    public void Start(string name, TimeSpan timeout) => state[name] = Get(name)! with { Running = true };
}

/// <summary>Логические значения «как в Windows» в памяти, начальные — из Windows.</summary>
internal sealed class OverlayFlags<TKey>
    where TKey : notnull
{
    private readonly Func<TKey, bool?> read;
    private readonly Dictionary<TKey, bool?> current = new();

    public OverlayFlags(Func<TKey, bool?> read)
    {
        this.read = read;
    }

    public Dictionary<TKey, bool?> Initial { get; } = new();

    public bool? Get(TKey key)
    {
        if (!current.TryGetValue(key, out bool? v))
        {
            v = read(key);
            current[key] = v;
            Initial[key] = v;
        }

        return v;
    }

    public void Set(TKey key, bool value)
    {
        Get(key);
        current[key] = value;
    }

    public IEnumerable<(TKey Key, bool? Initial, bool? Now)> Diff() => Initial.Select(p => (p.Key, p.Value, current[p.Key]));
}

internal sealed class OverlayTasks : IScheduledTasks
{
    public OverlayTasks(IScheduledTasks real)
    {
        Flags = new OverlayFlags<string>(real.GetEnabled);
    }

    public OverlayFlags<string> Flags { get; }

    public bool? GetEnabled(string path) => Flags.Get(path);

    public void SetEnabled(string path, bool enabled) => Flags.Set(path, enabled);
}

internal sealed class OverlayEventLogs : IEventLogs
{
    public OverlayEventLogs(IEventLogs real)
    {
        Flags = new OverlayFlags<string>(real.GetEnabled);
    }

    public OverlayFlags<string> Flags { get; }

    public bool? GetEnabled(string name) => Flags.Get(name);

    public void SetEnabled(string name, bool enabled) => Flags.Set(name, enabled);
}

internal sealed class OverlaySpi : ISystemParameters
{
    private readonly ISystemParameters real;
    private readonly Dictionary<uint, uint> setToGet = new()
    {
        [Core.Tweaks.SpiCodes.SetMenuAnimation] = Core.Tweaks.SpiCodes.GetMenuAnimation,
        [Core.Tweaks.SpiCodes.SetComboBoxAnimation] = Core.Tweaks.SpiCodes.GetComboBoxAnimation,
        [Core.Tweaks.SpiCodes.SetListBoxSmoothScrolling] = Core.Tweaks.SpiCodes.GetListBoxSmoothScrolling,
        [Core.Tweaks.SpiCodes.SetMenuFade] = Core.Tweaks.SpiCodes.GetMenuFade,
        [Core.Tweaks.SpiCodes.SetSelectionFade] = Core.Tweaks.SpiCodes.GetSelectionFade,
        [Core.Tweaks.SpiCodes.SetToolTipAnimation] = Core.Tweaks.SpiCodes.GetToolTipAnimation,
        [Core.Tweaks.SpiCodes.SetToolTipFade] = Core.Tweaks.SpiCodes.GetToolTipFade,
        [Core.Tweaks.SpiCodes.SetCursorShadow] = Core.Tweaks.SpiCodes.GetCursorShadow,
        [Core.Tweaks.SpiCodes.SetDropShadow] = Core.Tweaks.SpiCodes.GetDropShadow,
        [Core.Tweaks.SpiCodes.SetUiEffects] = Core.Tweaks.SpiCodes.GetUiEffects,
        [Core.Tweaks.SpiCodes.SetClientAreaAnimation] = Core.Tweaks.SpiCodes.GetClientAreaAnimation,
        [Core.Tweaks.SpiCodes.SetFontSmoothing] = Core.Tweaks.SpiCodes.GetFontSmoothing,
        [Core.Tweaks.SpiCodes.SetDragFullWindows] = Core.Tweaks.SpiCodes.GetDragFullWindows,
    };

    private string? wallpaper;

    public OverlaySpi(ISystemParameters real)
    {
        this.real = real;
        Flags = new OverlayFlags<uint>(get => get == 0 ? real.GetMinMaxAnimation() : real.GetFlag(get));
        InitialWallpaper = real.GetWallpaper();
    }

    public OverlayFlags<uint> Flags { get; }

    public string InitialWallpaper { get; }

    public int Calls { get; private set; }

    public bool GetFlag(uint getAction) => Flags.Get(getAction) == true;

    public void SetFlag(uint setAction, bool value, bool byUiParam) => Flags.Set(setToGet[setAction], value);

    public bool GetMinMaxAnimation() => Flags.Get(0) == true;

    public void SetMinMaxAnimation(bool enabled) => Flags.Set(0, enabled);

    public void SetMouse(int threshold1, int threshold2, int speed) => Calls++;

    public void SetDoubleClickTime(int milliseconds) => Calls++;

    public string GetWallpaper() => wallpaper ?? InitialWallpaper;

    public void SetWallpaper(string path) => wallpaper = path;

    public void SetDesktopColor(byte r, byte g, byte b) => Calls++;

    public void BroadcastSettingChange(string area) => Calls++;
}

internal sealed class OverlayPower : IPowerSchemes
{
    private readonly IPowerSchemes real;
    private readonly Dictionary<string, uint?> values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> created = new();
    private readonly HashSet<Guid> deleted = new();
    private Guid? active;

    public OverlayPower(IPowerSchemes real)
    {
        this.real = real;
        InitialActive = real.GetActive();
    }

    public Guid InitialActive { get; }

    public IReadOnlyCollection<Guid> Created => created;
    public bool CanRestoreDefault { get; set; } = true;
    public bool IgnoreValueWrites { get; set; }

    public Guid GetActive() => active ?? InitialActive;

    public void SetActive(Guid scheme) => active = scheme;

    public bool Exists(Guid scheme) => !deleted.Contains(scheme) && (created.Contains(scheme) || real.Exists(scheme));

    public void RestoreDefault(Guid scheme)
    {
        if (!CanRestoreDefault)
        {
            throw new InvalidOperationException("Штатная схема недоступна");
        }
        created.Add(scheme);
        deleted.Remove(scheme);
    }

    public void Delete(Guid scheme)
    {
        created.Remove(scheme);
        deleted.Add(scheme);
    }

    public uint? Read(Guid scheme, Guid subgroup, Guid setting, bool ac)
    {
        if (values.TryGetValue($"{scheme}/{subgroup}/{setting}/{ac}", out uint? v))
        {
            return v;
        }

        // Новая схема — копия шаблона «Максимальная производительность».
        return real.Read(created.Contains(scheme) ? Core.Changes.PowerGuids.Ultimate : scheme, subgroup, setting, ac);
    }

    public void Write(Guid scheme, Guid subgroup, Guid setting, bool ac, uint value)
    {
        if (!IgnoreValueWrites) values[$"{scheme}/{subgroup}/{setting}/{ac}"] = value;
    }
}

internal sealed class OverlayNvidia : INvidiaSettings
{
    private readonly INvidiaSettings real;
    private readonly Dictionary<uint, NvSetting?> current = new();

    public OverlayNvidia(INvidiaSettings real)
    {
        this.real = real;
    }

    public Dictionary<uint, NvSetting?> Initial { get; } = new();

    public bool IsAvailable => real.IsAvailable;

    public NvSetting? Get(uint settingId)
    {
        if (!current.TryGetValue(settingId, out NvSetting? v))
        {
            v = real.Get(settingId);
            current[settingId] = v;
            Initial[settingId] = v;
        }

        return v;
    }

    public string? GetName(uint settingId) => real.GetName(settingId);

    public void Set(uint settingId, uint value)
    {
        Get(settingId);
        current[settingId] = new NvSetting(value, false);
    }

    public void RestoreDefault(uint settingId)
    {
        Get(settingId);
        current[settingId] = Initial[settingId] is { IsDefault: true } d ? d : null;
    }

    public NvSetting? Now(uint id) => current.GetValueOrDefault(id);
}

internal sealed class FakeDisplays : IDisplayModes
{
    private readonly List<DisplayModeInfo> modes;

    public FakeDisplays(IEnumerable<DisplayModeInfo> real)
    {
        modes = real.ToList();
        Initial = modes.ToList();
    }

    public IReadOnlyList<DisplayModeInfo> Initial { get; }

    public IReadOnlyList<DisplayModeInfo> List() => modes;

    public bool SetFrequency(string deviceName, int hz)
    {
        int i = modes.FindIndex(m => m.DeviceName == deviceName);
        modes[i] = modes[i] with { CurrentHz = hz };
        return true;
    }
}

internal sealed class FakeReservedStorage : IReservedStorage
{
    public bool? Enabled { get; set; } = true;

    public bool? IsEnabled() => Enabled;

    public ReservedStorageResult SetEnabled(bool enabled)
    {
        Enabled = enabled;
        return new ReservedStorageResult(ReservedStorageOutcome.Done, "Операция успешно завершена.");
    }
}

internal sealed class FakeTaskbar : ITaskbarPins
{
    private List<PinnedItem> pins = new() { new("File Explorer"), new("Microsoft Edge"), new("Microsoft Store") };

    public IReadOnlyList<PinnedItem> Pinned() => pins;

    public Dictionary<string, string?> Backup() => new() { ["pins"] = string.Join("|", pins.Select(p => p.Name)) };

    public int UnpinAllExceptExplorer()
    {
        int n = pins.RemoveAll(p => !TaskbarNames.IsExplorer(p.Name));
        return n;
    }

    public void Restore(IReadOnlyDictionary<string, string?> backup) =>
        pins = (backup["pins"] ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries).Select(n => new PinnedItem(n)).ToList();
}

internal sealed class NoShell : IShellActions
{
    public void RestartExplorer()
    {
    }

    public void RestartNotificationService()
    {
    }
}
