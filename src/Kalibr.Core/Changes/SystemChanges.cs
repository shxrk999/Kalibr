using System.Globalization;
using Kalibr.Core.Rollback;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Changes;

/// <summary>Выключить (или включить) задачу планировщика.</summary>
public sealed class TaskDisableChange : IChange
{
    public const string KindName = "task";
    private readonly IScheduledTasks tasks;
    private readonly bool enabled;

    public TaskDisableChange(IScheduledTasks tasks, string path, string title, bool enabled = false)
    {
        this.tasks = tasks;
        this.enabled = enabled;
        Target = path;
        Title = title;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title { get; }

    public bool IsAvailable() => tasks.GetEnabled(Target) != null;

    public bool IsApplied() => tasks.GetEnabled(Target) == enabled;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["enabled"] = tasks.GetEnabled(Target) == true ? "1" : "0" },
    };

    public bool IsUnchanged(RollbackEntry before) => IsAvailable() && before.SameData(Capture());

    public void Apply() => tasks.SetEnabled(Target, enabled);

    public string DescribeCurrent() => tasks.GetEnabled(Target) switch
    {
        true => "включена",
        false => "выключена",
        _ => "нет задачи",
    };

    public string DescribeTarget() => enabled ? "включена" : "выключена";
}

public sealed class TaskRestorer : IRestorer
{
    private readonly IScheduledTasks tasks;

    public TaskRestorer(IScheduledTasks tasks)
    {
        this.tasks = tasks;
    }

    public string Kind => TaskDisableChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        string path = entry.Target;
        bool enable = entry.Data.GetValueOrDefault("enabled") == "1";
        if (tasks.GetEnabled(path) == null)
        {
            if (!enable || !Autoruns.EdgeStartup.IsCoreTask(path) || tasks is not Autoruns.IEdgeTaskLookup lookup ||
                lookup.FindCurrentLogonTask() is not { } replacement || !Autoruns.EdgeStartup.IsCoreTask(replacement))
                return;
            path = replacement;
        }
        tasks.SetEnabled(path, enable);
        if (tasks.GetEnabled(path) != enable)
            throw new InvalidOperationException("Планировщик не подтвердил восстановление задачи.");
    }
}

/// <summary>Выключить журнал событий.</summary>
public sealed class EventLogDisableChange : IChange
{
    public const string KindName = "eventlog";
    private readonly IEventLogs logs;

    public EventLogDisableChange(IEventLogs logs, string name, string title)
    {
        this.logs = logs;
        Target = name;
        Title = title;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title { get; }

    public bool IsAvailable() => logs.GetEnabled(Target) != null;

    public bool IsApplied() => logs.GetEnabled(Target) == false;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["enabled"] = logs.GetEnabled(Target) == true ? "1" : "0" },
    };

    public bool IsUnchanged(RollbackEntry before) => IsAvailable() && before.SameData(Capture());

    public void Apply() => logs.SetEnabled(Target, false);

    public string DescribeCurrent() => logs.GetEnabled(Target) switch
    {
        true => "включён",
        false => "выключен",
        _ => "нет журнала",
    };

    public string DescribeTarget() => "выключен";
}

public sealed class EventLogRestorer : IRestorer
{
    private readonly IEventLogs logs;

    public EventLogRestorer(IEventLogs logs)
    {
        this.logs = logs;
    }

    public string Kind => EventLogDisableChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        if (logs.GetEnabled(entry.Target) != null)
        {
            logs.SetEnabled(entry.Target, entry.Data.GetValueOrDefault("enabled") == "1");
        }
    }
}

/// <summary>Логический параметр SystemParametersInfo (анимации, тени, сглаживание шрифтов…).</summary>
public sealed class SpiFlagChange : IChange
{
    public const string KindName = "spi";
    private readonly ISystemParameters spi;
    private readonly uint getAction;
    private readonly uint setAction;
    private readonly bool byUiParam;
    private readonly bool value;

    public SpiFlagChange(ISystemParameters spi, string name, uint getAction, uint setAction, bool value, string title, bool byUiParam = false)
    {
        this.spi = spi;
        this.getAction = getAction;
        this.setAction = setAction;
        this.value = value;
        this.byUiParam = byUiParam;
        Target = name;
        Title = title;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title { get; }

    public uint GetAction => getAction;

    public uint SetAction => setAction;

    public bool ByUiParam => byUiParam;

    public bool IsApplied() => spi.GetFlag(getAction) == value;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data =
        {
            ["value"] = spi.GetFlag(getAction) ? "1" : "0",
            ["set"] = setAction.ToString(CultureInfo.InvariantCulture),
            ["ui"] = byUiParam ? "1" : "0",
        },
    };

    public void Apply() => spi.SetFlag(setAction, value, byUiParam);

    public string DescribeCurrent() => spi.GetFlag(getAction) ? "включено" : "выключено";

    public string DescribeTarget() => value ? "включено" : "выключено";
}

/// <summary>Анимация окон при свёртывании и развёртывании (SPI_SETANIMATION).</summary>
public sealed class SpiAnimationChange : IChange
{
    public const string KindName = "spi-animation";
    private readonly ISystemParameters spi;
    private readonly bool value;

    public SpiAnimationChange(ISystemParameters spi, bool value, string title)
    {
        this.spi = spi;
        this.value = value;
        Title = title;
    }

    public string Kind => KindName;

    public string Target => "MinMaxAnimation";

    public string Title { get; }

    public bool IsApplied() => spi.GetMinMaxAnimation() == value;

    public RollbackEntry Capture() => new() { Kind = Kind, Target = Target, Title = Title, Data = { ["value"] = spi.GetMinMaxAnimation() ? "1" : "0" } };

    public void Apply() => spi.SetMinMaxAnimation(value);

    public string DescribeCurrent() => spi.GetMinMaxAnimation() ? "включено" : "выключено";

    public string DescribeTarget() => value ? "включено" : "выключено";
}

public sealed class SpiRestorer : IRestorer
{
    private readonly ISystemParameters spi;
    private readonly string kind;

    public SpiRestorer(ISystemParameters spi, string kind)
    {
        this.spi = spi;
        this.kind = kind;
    }

    public string Kind => kind;

    public void Restore(RollbackEntry entry)
    {
        bool value = entry.Data.GetValueOrDefault("value") == "1";
        if (kind == SpiAnimationChange.KindName)
        {
            spi.SetMinMaxAnimation(value);
            return;
        }

        uint set = uint.Parse(entry.Data["set"] ?? "0", CultureInfo.InvariantCulture);
        spi.SetFlag(set, value, entry.Data.GetValueOrDefault("ui") == "1");
    }
}

/// <summary>Обои рабочего стола: «» — без картинки (сплошной цвет).</summary>
public sealed class WallpaperChange : IChange
{
    public const string KindName = "wallpaper";
    private readonly ISystemParameters spi;
    private readonly string path;

    public WallpaperChange(ISystemParameters spi, string path, string title)
    {
        this.spi = spi;
        this.path = path;
        Title = title;
    }

    public string Kind => KindName;

    public string Target => "desktop";

    public string Title { get; }

    public bool IsApplied() => string.Equals(spi.GetWallpaper(), path, StringComparison.OrdinalIgnoreCase);

    public RollbackEntry Capture() => new() { Kind = Kind, Target = Target, Title = Title, Data = { ["path"] = spi.GetWallpaper() } };

    public void Apply() => spi.SetWallpaper(path);

    public string DescribeCurrent()
    {
        string current = spi.GetWallpaper();
        return current.Length == 0 ? "без картинки" : current;
    }

    public string DescribeTarget() => path.Length == 0 ? "без картинки" : path;
}

public sealed class WallpaperRestorer : IRestorer
{
    private readonly ISystemParameters spi;

    public WallpaperRestorer(ISystemParameters spi)
    {
        this.spi = spi;
    }

    public string Kind => WallpaperChange.KindName;

    public void Restore(RollbackEntry entry) => spi.SetWallpaper(entry.Data.GetValueOrDefault("path") ?? string.Empty);
}

/// <summary>Параметр драйвера NVIDIA в глобальном профиле.</summary>
public sealed class NvidiaSettingChange : IChange
{
    public const string KindName = "nvidia";
    private readonly INvidiaSettings nvidia;
    private readonly uint id;
    private readonly uint value;
    private readonly Func<uint, string> describe;

    public NvidiaSettingChange(INvidiaSettings nvidia, uint id, uint value, string title, Func<uint, string> describe)
    {
        this.nvidia = nvidia;
        this.id = id;
        this.value = value;
        this.describe = describe;
        Title = title;
    }

    public string Kind => KindName;

    public string Target => "0x" + id.ToString("X8", CultureInfo.InvariantCulture);

    public uint SettingId => id;

    public string Title { get; }

    public bool IsAvailable() => nvidia.IsAvailable;

    public bool IsApplied() => nvidia.Get(id)?.Value == value;

    public RollbackEntry Capture()
    {
        NvSetting? current = nvidia.Get(id);
        return new RollbackEntry
        {
            Kind = Kind,
            Target = Target,
            Title = Title,
            Data =
            {
                ["value"] = current?.Value.ToString(CultureInfo.InvariantCulture),
                ["default"] = current == null || current.IsDefault ? "1" : "0",
            },
        };
    }

    public void Apply() => nvidia.Set(id, value);

    public string DescribeCurrent()
    {
        NvSetting? current = nvidia.Get(id);
        return current == null ? "по умолчанию" : describe(current.Value) + (current.IsDefault ? " (по умолчанию)" : string.Empty);
    }

    public string DescribeTarget() => describe(value);
}

public sealed class NvidiaRestorer : IRestorer
{
    private readonly INvidiaSettings nvidia;

    public NvidiaRestorer(INvidiaSettings nvidia)
    {
        this.nvidia = nvidia;
    }

    public string Kind => NvidiaSettingChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        if (!nvidia.IsAvailable)
        {
            throw new InvalidOperationException("Драйвер NVIDIA недоступен");
        }

        uint id = uint.Parse(entry.Target[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (entry.Data.GetValueOrDefault("default") == "1" || entry.Data.GetValueOrDefault("value") is not string v)
        {
            nvidia.RestoreDefault(id);
        }
        else
        {
            nvidia.Set(id, uint.Parse(v, CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>Частота монитора при текущем разрешении.</summary>
public sealed class MonitorRefreshChange : IChange
{
    public const string KindName = "display";
    private readonly IDisplayModes displays;
    private readonly int hz;

    public MonitorRefreshChange(IDisplayModes displays, string deviceName, int hz, string title)
    {
        this.displays = displays;
        this.hz = hz;
        Target = deviceName;
        Title = title;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title { get; }

    private DisplayModeInfo? Current => displays.List().FirstOrDefault(d => d.DeviceName.Equals(Target, StringComparison.OrdinalIgnoreCase));

    public bool IsAvailable() => Current != null;

    public bool IsApplied() => Current?.CurrentHz >= hz;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["hz"] = (Current?.CurrentHz ?? throw new InvalidOperationException("Не удалось прочитать частоту монитора.")).ToString(CultureInfo.InvariantCulture) },
    };

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        if (!displays.SetFrequency(Target, hz))
        {
            throw new InvalidOperationException($"Windows не приняла частоту {hz} Гц");
        }
    }

    public string DescribeCurrent() => Current is { } c ? $"{c.CurrentHz} Гц" : "нет монитора";

    public string DescribeTarget() => $"{hz} Гц";
}

public sealed class MonitorRefreshRestorer : IRestorer
{
    private readonly IDisplayModes displays;

    public MonitorRefreshRestorer(IDisplayModes displays)
    {
        this.displays = displays;
    }

    public string Kind => MonitorRefreshChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        int hz = int.Parse(entry.Data["hz"] ?? throw new FormatException("Не указана частота монитора."), CultureInfo.InvariantCulture);
        if (!displays.SetFrequency(entry.Target, hz))
        {
            throw new InvalidOperationException($"Windows не вернула частоту {hz} Гц");
        }
    }
}

/// <summary>Освобождение зарезервированного хранилища.</summary>
public sealed class ReservedStorageChange : IChange
{
    public const string KindName = "reservedstorage";
    private readonly IReservedStorage storage;

    public ReservedStorageChange(IReservedStorage storage, string title)
    {
        this.storage = storage;
        Title = title;
    }

    public string Kind => KindName;

    public string Target => "state";

    public string Title { get; }

    /// <summary>Последний ответ Windows (показывается пользователю).</summary>
    public ReservedStorageResult? LastResult { get; private set; }

    public bool IsAvailable() => storage.IsEnabled() != null;

    public bool IsApplied() => storage.IsEnabled() == false;

    public RollbackEntry Capture() => new() { Kind = Kind, Target = Target, Title = Title, Data = { ["enabled"] = storage.IsEnabled() == true ? "1" : "0" } };

    public void Apply()
    {
        LastResult = storage.SetEnabled(false);
        if (LastResult.Outcome != ReservedStorageOutcome.Done)
        {
            throw new ReservedStorageException(LastResult);
        }
    }

    public string DescribeCurrent() => storage.IsEnabled() switch
    {
        true => "включено",
        false => "выключено",
        _ => "неизвестно",
    };

    public string DescribeTarget() => "выключено";
}

public sealed class ReservedStorageException : Exception
{
    public ReservedStorageException(ReservedStorageResult result)
        : base(result.WindowsMessage)
    {
        Result = result;
    }

    public ReservedStorageResult Result { get; }
}

public sealed class ReservedStorageRestorer : IRestorer
{
    private readonly IReservedStorage storage;

    public ReservedStorageRestorer(IReservedStorage storage)
    {
        this.storage = storage;
    }

    public string Kind => ReservedStorageChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        if (entry.Data.GetValueOrDefault("enabled") != "1")
        {
            return;
        }

        ReservedStorageResult result = storage.SetEnabled(true);
        if (result.Outcome != ReservedStorageOutcome.Done)
        {
            throw new InvalidOperationException(result.WindowsMessage);
        }
    }
}

/// <summary>Открепить значки панели задач (кроме проводника), с копией ярлыков и раздела Taskband.</summary>
public sealed class TaskbarUnpinChange : IChange
{
    public const string KindName = "taskbar";
    private readonly ITaskbarPins pins;

    public TaskbarUnpinChange(ITaskbarPins pins, string title)
    {
        this.pins = pins;
        Title = title;
    }

    public string Kind => KindName;

    public string Target => "pins";

    public string Title { get; }

    private IReadOnlyList<PinnedItem> Others() => pins.Pinned().Where(p => !TaskbarNames.IsExplorer(p.Name)).ToArray();

    public bool IsApplied() => Others().Count == 0;

    public RollbackEntry Capture() => new() { Kind = Kind, Target = Target, Title = Title, Data = pins.Backup() };

    public void Apply() => pins.UnpinAllExceptExplorer();

    public string DescribeCurrent()
    {
        IReadOnlyList<PinnedItem> others = Others();
        return others.Count == 0 ? "только проводник" : string.Join(", ", others.Select(p => p.Name));
    }

    public string DescribeTarget() => "только проводник";
}

public static class TaskbarNames
{
    public static bool IsExplorer(string name) =>
        name.Equals("File Explorer", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Проводник", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Explorer", StringComparison.OrdinalIgnoreCase);
}

public sealed class TaskbarRestorer : IRestorer
{
    private readonly ITaskbarPins pins;

    public TaskbarRestorer(ITaskbarPins pins)
    {
        this.pins = pins;
    }

    public string Kind => TaskbarUnpinChange.KindName;

    public void Restore(RollbackEntry entry) => pins.Restore(entry.Data);
}
