using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Gpu;

public enum LogonTaskStatus { Missing, Ready, Disabled, Different }

/// <summary>Задачи «при входе в Windows» для --apply-gpu.</summary>
public interface ILogonTasks
{
    bool Exists(string path);

    LogonTaskStatus Check(string path, string executable, string arguments);

    void RegisterAtLogon(string path, string executable, string arguments, string description);

    void Delete(string path);
}

/// <summary>Лимит мощности видеокарты NVIDIA.</summary>
public sealed class GpuPowerLimitChange : IChange
{
    public const string KindName = "gpu-power";
    private readonly INvidiaGpuControl gpu;
    private readonly double watts;

    public GpuPowerLimitChange(INvidiaGpuControl gpu, double watts)
    {
        this.gpu = gpu;
        this.watts = watts;
    }

    public string Kind => KindName;

    public string Target => "power";

    public string Title => "Лимит мощности видеокарты";

    public bool IsAvailable() => gpu.IsAvailable && gpu.ReadInfo().Power != null;

    public bool IsApplied() => gpu.ReadInfo().Power is PowerLimitInfo p && Math.Abs(p.CurrentW - watts) < 0.5;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["watts"] = (gpu.ReadInfo().Power?.CurrentW ?? throw new InvalidOperationException("Не удалось прочитать лимит мощности.")).ToString("0.###", CultureInfo.InvariantCulture) },
    };

    public void Apply() => gpu.SetPowerLimit(watts);

    public string DescribeCurrent() => gpu.ReadInfo().Power is PowerLimitInfo p ? $"{p.CurrentW:0} Вт" : "—";

    public string DescribeTarget() => $"{watts:0} Вт";
}

/// <summary>Смещения частот ядра и памяти: через NVML или через NVAPI Pstates20 (расширенный разгон).</summary>
public sealed class GpuOffsetChange : IChange
{
    public const string KindName = "gpu-offset";
    public const string Nvml = "nvml";
    public const string Pstates = "pstates";
    private readonly INvidiaGpuControl gpu;
    private readonly int core;
    private readonly int memory;

    public GpuOffsetChange(INvidiaGpuControl gpu, string api, int core, int memory)
    {
        this.gpu = gpu;
        Target = api;
        this.core = core;
        this.memory = memory;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title => Target == Pstates ? "Смещения частот видеокарты (расширенный разгон)" : "Смещения частот видеокарты";

    public bool IsAvailable()
    {
        if (!gpu.IsAvailable)
        {
            return false;
        }

        GpuControlInfo info = gpu.ReadInfo();
        return Target == Pstates ? info.HasPstates : info.HasNvmlOffsets;
    }

    public bool IsApplied()
    {
        (int c, int m) = Current(gpu.ReadInfo(), Target);
        return c == core && m == memory;
    }

    public RollbackEntry Capture()
    {
        (int c, int m) = Current(gpu.ReadInfo(), Target);
        return new RollbackEntry
        {
            Kind = Kind,
            Target = Target,
            Title = Title,
            Data =
            {
                ["core"] = c.ToString(CultureInfo.InvariantCulture),
                ["memory"] = m.ToString(CultureInfo.InvariantCulture),
            },
        };
    }

    public void Apply() => Set(gpu, Target, core, memory);

    public string DescribeCurrent()
    {
        (int c, int m) = Current(gpu.ReadInfo(), Target);
        return Describe(c, m);
    }

    public string DescribeTarget() => Describe(core, memory);

    internal static (int Core, int Memory) Current(GpuControlInfo info, string api) => api switch
    {
        Pstates when info.Pstates is { } p => (p.CoreOffset, p.MemoryOffset),
        Nvml when info.HasNvmlOffsets => (info.NvmlCoreOffset, info.NvmlMemoryOffset),
        _ => throw new InvalidOperationException("Не удалось прочитать смещения видеокарты."),
    };

    internal static void Set(INvidiaGpuControl gpu, string api, int core, int memory)
    {
        if (api == Pstates)
        {
            GpuControlInfo info = gpu.ReadInfo();
            gpu.SetPstateOffsets(core, info.Pstates?.Memory != null ? memory : null);
        }
        else
        {
            gpu.SetNvmlOffsets(core, memory);
        }
    }

    private static string Describe(int c, int m) => $"ядро {Signed(c)} МГц, память {Signed(m)} МГц";

    private static string Signed(int v) => v > 0 ? "+" + v : v.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Ручные обороты вентиляторов. Исходное состояние — автоматический режим.</summary>
public sealed class GpuFanChange : IChange
{
    public const string KindName = "gpu-fan";
    private readonly INvidiaGpuControl gpu;
    private readonly int? percent;

    /// <param name="percent">null — автоматический режим.</param>
    public GpuFanChange(INvidiaGpuControl gpu, int? percent)
    {
        this.gpu = gpu;
        this.percent = percent;
    }

    public string Kind => KindName;

    public string Target => "fans";

    public string Title => "Обороты вентиляторов видеокарты";

    public bool IsAvailable() => gpu.IsAvailable && gpu.ReadInfo().Fans != null;

    public bool IsApplied() => gpu.ManualFanPercent == percent;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["percent"] = gpu.ManualFanPercent?.ToString(CultureInfo.InvariantCulture) },
    };

    public void Apply()
    {
        if (percent is int p)
        {
            gpu.SetFans(p);
        }
        else
        {
            gpu.SetFansAuto();
        }
    }

    public string DescribeCurrent() => Describe(gpu.ManualFanPercent);

    public string DescribeTarget() => Describe(percent);

    private static string Describe(int? p) => p is int v ? $"{v} %" : "автоматически";
}

/// <summary>Задача планировщика «при входе в Windows». Исходное состояние — задачи нет.</summary>
public sealed class LogonTaskChange : IChange
{
    public const string KindName = "logon-task";
    private readonly ILogonTasks tasks;
    private readonly string executable;
    private readonly string arguments;
    private readonly string description;

    public LogonTaskChange(ILogonTasks tasks, string path, string executable, string arguments, string description, string title)
    {
        this.tasks = tasks;
        Target = path;
        this.executable = executable;
        this.arguments = arguments;
        this.description = description;
        Title = title;
    }

    public string Kind => KindName;

    public string Target { get; }

    public string Title { get; }

    public bool IsApplied() => tasks.Check(Target, executable, arguments) switch
    {
        LogonTaskStatus.Missing => false,
        LogonTaskStatus.Ready => true,
        LogonTaskStatus.Disabled => throw new InvalidOperationException("Задача «Kalibr GPU» отключена в Планировщике заданий."),
        _ => throw new InvalidOperationException("У задачи «Kalibr GPU» другая команда запуска. Проверьте её в Планировщике заданий."),
    };

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["existed"] = tasks.Exists(Target) ? "1" : "0", ["exe"] = executable, ["args"] = arguments },
    };

    public bool IsUnchanged(RollbackEntry before) => before.Data["existed"] == "0" && !tasks.Exists(Target);

    public void Apply() => tasks.RegisterAtLogon(Target, executable, arguments, description);

    public string DescribeCurrent() => tasks.Exists(Target) ? "есть" : "нет";

    public string DescribeTarget() => "есть";
}

public sealed class GpuPowerRestorer : IRestorer
{
    private readonly INvidiaGpuControl gpu;

    public GpuPowerRestorer(INvidiaGpuControl gpu)
    {
        this.gpu = gpu;
    }

    public string Kind => GpuPowerLimitChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        EnsureAvailable(gpu);
        double watts = double.Parse(entry.Data["watts"] ?? throw new FormatException("Не указан лимит мощности."), CultureInfo.InvariantCulture);
        if (gpu.ReadInfo().Power is not { } p || !double.IsFinite(watts) || watts < p.MinW || watts > p.MaxW)
        {
            throw new InvalidOperationException("Исходный лимит мощности недоступен для этой видеокарты.");
        }
        gpu.SetPowerLimit(watts);
        if (!new GpuPowerLimitChange(gpu, watts).IsApplied())
        {
            throw new InvalidOperationException("Драйвер не подтвердил восстановление лимита мощности.");
        }
    }

    internal static void EnsureAvailable(INvidiaGpuControl gpu)
    {
        if (!gpu.IsAvailable)
        {
            throw new InvalidOperationException("Видеокарта NVIDIA недоступна");
        }
    }
}

public sealed class GpuOffsetRestorer : IRestorer
{
    private readonly INvidiaGpuControl gpu;

    public GpuOffsetRestorer(INvidiaGpuControl gpu)
    {
        this.gpu = gpu;
    }

    public string Kind => GpuOffsetChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        GpuPowerRestorer.EnsureAvailable(gpu);
        int core = int.Parse(entry.Data["core"] ?? throw new FormatException("Не указано смещение ядра."), CultureInfo.InvariantCulture);
        int memory = int.Parse(entry.Data["memory"] ?? throw new FormatException("Не указано смещение памяти."), CultureInfo.InvariantCulture);
        GpuControlInfo info = gpu.ReadInfo();
        _ = GpuOffsetChange.Current(info, entry.Target);
        var target = new GpuOcValues { Extended = entry.Target == GpuOffsetChange.Pstates, CoreOffset = core, MemoryOffset = memory };
        if (GpuRules.Validate(target, info).Count > 0)
        {
            throw new InvalidOperationException("Исходные смещения недоступны для этой видеокарты.");
        }
        GpuOffsetChange.Set(gpu, entry.Target, core, memory);
        if (GpuOffsetChange.Current(gpu.ReadInfo(), entry.Target) != (core, memory))
        {
            throw new InvalidOperationException("Драйвер не подтвердил возврат исходных частот.");
        }
    }
}

public sealed class GpuFanRestorer : IRestorer
{
    private readonly INvidiaGpuControl gpu;

    public GpuFanRestorer(INvidiaGpuControl gpu)
    {
        this.gpu = gpu;
    }

    public string Kind => GpuFanChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        GpuPowerRestorer.EnsureAvailable(gpu);
        if (entry.Data.GetValueOrDefault("percent") is string p)
        {
            gpu.SetFans(int.Parse(p, CultureInfo.InvariantCulture));
        }
        else
        {
            gpu.SetFansAuto();
        }
    }
}

public sealed class LogonTaskRestorer : IRestorer
{
    private readonly ILogonTasks tasks;

    public LogonTaskRestorer(ILogonTasks tasks)
    {
        this.tasks = tasks;
    }

    public string Kind => LogonTaskChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        if (entry.Data.GetValueOrDefault("existed") == "0" && tasks.Exists(entry.Target))
        {
            string exe = entry.Data.GetValueOrDefault("exe") ?? Environment.ProcessPath ?? string.Empty;
            string args = entry.Data.GetValueOrDefault("args") ?? GpuService.ApplyArgument;
            if (entry.Target != GpuService.TaskPath || tasks.Check(entry.Target, exe, args) is not (LogonTaskStatus.Ready or LogonTaskStatus.Disabled))
            {
                throw new InvalidOperationException("Команда задачи «Kalibr GPU» изменилась. Задача сохранена.");
            }
            tasks.Delete(entry.Target);
            if (tasks.Exists(entry.Target))
            {
                throw new InvalidOperationException("Планировщик не удалил задачу «Kalibr GPU».");
            }
        }
    }
}
