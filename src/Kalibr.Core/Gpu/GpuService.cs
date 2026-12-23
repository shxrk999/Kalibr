using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;

namespace Kalibr.Core.Gpu;

/// <summary>Строка отчёта о применении.</summary>
public sealed record GpuReportLine(string Title, bool Ok, string Text);

/// <summary>
/// Применение разгона и вентиляторов через журнал отката (владелец «gpu»):
/// исходные значения записываются при первом изменении, после записи значения читаются снова и сверяются.
/// </summary>
public sealed class GpuService
{
    public const string Owner = "gpu";
    public const string TaskPath = @"\Kalibr GPU";
    public const string ApplyArgument = "--apply-gpu";

    private readonly INvidiaGpuControl gpu;
    private readonly ILogonTasks tasks;
    private readonly RollbackJournal journal;
    private readonly RollbackService rollback;
    private readonly IActionLog log;
    private readonly AppStateStore state;
    private readonly string executable;
    private readonly string arguments;

    public GpuService(INvidiaGpuControl gpu, ILogonTasks tasks, RollbackJournal journal, RollbackService rollback, IActionLog log, AppStateStore state, string executable, string arguments)
    {
        this.gpu = gpu;
        this.tasks = tasks;
        this.journal = journal;
        this.rollback = rollback;
        this.log = log;
        this.state = state;
        this.executable = executable;
        this.arguments = arguments;
    }

    public INvidiaGpuControl Gpu => gpu;

    public GpuOcValues Saved => state.Current.Gpu ?? new GpuOcValues();

    public bool LogonTaskExists => tasks.Exists(TaskPath);

    public LogonTaskStatus LogonStatus => tasks.Check(TaskPath, executable, arguments);

    public bool CanRemoveLogonTask => LogonStatus is LogonTaskStatus.Ready or LogonTaskStatus.Disabled &&
        journal.Find(LogonTaskChange.KindName, TaskPath)?.Data.GetValueOrDefault("existed") == "0";

    /// <summary>Изменения для выбранных значений (без задачи входа).</summary>
    public IReadOnlyList<IChange> Plan(GpuOcValues values, GpuControlInfo info, bool includeFans)
    {
        var changes = new List<IChange>();
        if (values.PowerLimitW is double watts && info.Power is { IsFixed: false })
        {
            changes.Add(new GpuPowerLimitChange(gpu, watts));
        }

        if (values.Extended ? info.HasPstates : info.HasNvmlOffsets)
        {
            changes.Add(new GpuOffsetChange(gpu, values.Extended ? GpuOffsetChange.Pstates : GpuOffsetChange.Nvml, values.CoreOffset, values.MemoryOffset));
        }

        if (includeFans && info.Fans != null)
        {
            changes.Add(new GpuFanChange(gpu, values.FanManual ? values.FanPercent : null));
        }

        return changes;
    }

    /// <summary>Что изменится («было → станет»), без изменений в системе.</summary>
    public IReadOnlyList<ChangeResult> Preview(GpuOcValues values, bool includeFans)
    {
        var executor = new ChangeExecutor(ExecutionMode.Preview, journal, log);
        var results = executor.ExecuteAll(Plan(values, gpu.ReadInfo(), includeFans), Owner).ToList();
        if (values.ApplyAtLogon)
        {
            results.Add(executor.Execute(LogonTask(), Owner));
        }

        return results;
    }

    /// <summary>Значения драйвера по умолчанию: штатный лимит, нулевые смещения, автоматические вентиляторы.</summary>
    public static GpuOcValues Defaults(GpuControlInfo info, GpuOcValues current) => current with
    {
        PowerLimitW = info.Power?.DefaultW,
        CoreOffset = 0,
        MemoryOffset = 0,
        FanManual = false,
        ApplyAtLogon = false,
    };

    /// <summary>Применить и сохранить значения. Задача входа создаётся или удаляется по галочке.</summary>
    public IReadOnlyList<GpuReportLine> Apply(GpuOcValues values, bool includeFans, CancellationToken token = default)
    {
        using var guard = journal.AcquireLock();
        GpuControlInfo info = gpu.ReadInfo();
        IReadOnlyList<string> errors = GpuRules.Validate(values, info);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join("\n", errors));
        }

        LogonTaskStatus status = LogonStatus;
        if (values.ApplyAtLogon && status is LogonTaskStatus.Different or LogonTaskStatus.Disabled)
        {
            return [new GpuReportLine("Автозапуск", false, "Проверьте существующую задачу «Kalibr GPU». Изменения не внесены.")];
        }
        var lines = Execute(Plan(values, info, includeFans), token);
        if (lines.Any(l => !l.Ok))
        {
            log.Error("Видеокарта не подтвердила все значения. Сохранённые настройки и автозапуск не изменены.");
            return lines;
        }
        if (status == LogonTaskStatus.Different)
        {
            lines.Add(new GpuReportLine("Автозапуск", false, "Настройки применены только на этот сеанс. Существующая задача и сохранённые значения не изменены."));
            return lines;
        }
        lines.AddRange(SyncLogonTask(values.ApplyAtLogon, token));
        if (lines.All(l => l.Ok))
        {
            state.Update(s => s.Gpu = values);
        }
        return lines;
    }

    /// <summary>«Сбросить по умолчанию»: значения драйвера по умолчанию (через журнал), задача входа удаляется.</summary>
    public IReadOnlyList<GpuReportLine> Reset(CancellationToken token = default)
    {
        using var guard = journal.AcquireLock();
        GpuControlInfo info = gpu.ReadInfo();
        GpuOcValues defaults = Defaults(info, Saved);
        var changes = new List<IChange>();
        if (defaults.PowerLimitW is double watts && info.Power is { IsFixed: false })
        {
            changes.Add(new GpuPowerLimitChange(gpu, watts));
        }

        if (info.HasNvmlOffsets)
        {
            changes.Add(new GpuOffsetChange(gpu, GpuOffsetChange.Nvml, 0, 0));
        }

        if (info.HasPstates)
        {
            changes.Add(new GpuOffsetChange(gpu, GpuOffsetChange.Pstates, 0, 0));
        }

        if (info.Fans != null)
        {
            changes.Add(new GpuFanChange(gpu, null));
        }

        var lines = Execute(changes, token);
        // Даже при частичном сбросе прежний разгон не должен вновь включаться при входе.
        state.Update(s => s.Gpu = lines.All(l => l.Ok) ? defaults : s.Gpu is { } saved ? saved with { ApplyAtLogon = false } : null);
        lines.AddRange(SyncLogonTask(false, token));
        return lines;
    }

    /// <summary>
    /// Запуск с ключом --apply-gpu при входе в Windows: сохранённые лимит и смещения, без окна.
    /// Ручные обороты вентиляторов не применяются: без открытого окна их некому защитить от перегрева.
    /// </summary>
    public IReadOnlyList<GpuReportLine> ApplySavedAtLogon()
    {
        if (!gpu.IsAvailable)
        {
            log.Service("Применение настроек видеокарты при входе: NVIDIA недоступна");
            return Array.Empty<GpuReportLine>();
        }

        if (state.Current.Gpu is not { ApplyAtLogon: true } saved)
        {
            log.Service("Применение настроек видеокарты при входе выключено или нет сохранённых значений");
            return Array.Empty<GpuReportLine>();
        }

        GpuControlInfo info = gpu.ReadInfo();
        GpuOcValues clamped = saved with
        {
            PowerLimitW = saved.PowerLimitW is double watts && info.Power is { IsFixed: false } p
                ? Math.Clamp(watts, p.MinW, p.MaxW) : null,
            CoreOffset = Clamp(saved.CoreOffset, saved.Extended ? info.Pstates?.Core : info.NvmlCore),
            MemoryOffset = Clamp(saved.MemoryOffset, saved.Extended ? info.Pstates?.Memory : info.NvmlMemory),
        };
        var lines = Execute(Plan(clamped, info, includeFans: false), CancellationToken.None);
        if (lines.Count == 0)
        {
            log.Service("Применение настроек видеокарты при входе: менять нечего");
        }
        else if (lines.Any(l => !l.Ok))
        {
            log.Error("Видеокарта при входе: " + string.Join("; ", lines.Where(l => !l.Ok).Select(l => $"{l.Title} — {l.Text}")));
        }
        else
        {
            log.Action("Настройки видеокарты применены при входе в Windows: " + string.Join("; ", lines.Select(l => $"{l.Title} — {l.Text}")));
        }

        return lines;
    }

    /// <summary>Вентиляторы — в автоматический режим (защита при 85 °C и при закрытии программы).</summary>
    public void ReturnFansToAuto(string reason)
    {
        if (gpu.ManualFanPercent == null)
        {
            return;
        }

        gpu.SetFansAuto();
        state.Update(s => s.Gpu = (s.Gpu ?? new GpuOcValues()) with { FanManual = false });
        log.Action($"Вентиляторы видеокарты возвращены в автоматический режим: {reason}");
    }

    private List<GpuReportLine> Execute(IEnumerable<IChange> changes, CancellationToken token)
    {
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        var lines = new List<GpuReportLine>();
        foreach (ChangeResult r in executor.ExecuteAll(changes, Owner, token))
        {
            GpuReportLine line = r.Outcome switch
            {
                ChangeOutcome.Applied when SafeIsApplied(r.Change) => new GpuReportLine(r.Change.Title, true, r.Change.DescribeTarget() + " — применено (проверено)"),
                ChangeOutcome.Applied => new GpuReportLine(r.Change.Title, false, "драйвер не применил значение, сейчас " + SafeDescribe(r.Change)),
                ChangeOutcome.AlreadyApplied => new GpuReportLine(r.Change.Title, true, r.Change.DescribeTarget() + " — уже так"),
                ChangeOutcome.Skipped => new GpuReportLine(r.Change.Title, false, "пропущено: " + r.Message),
                _ => new GpuReportLine(r.Change.Title, false, "ошибка: " + r.Message),
            };
            if (line.Ok)
            {
                log.Action($"{line.Title}: {line.Text}");
            }
            else if (r.Outcome == ChangeOutcome.Applied)
            {
                log.Action($"{line.Title}: {line.Text}");
            }

            lines.Add(line);
        }

        return lines;
    }

    private IEnumerable<GpuReportLine> SyncLogonTask(bool wanted, CancellationToken token)
    {
        if (wanted)
        {
            return Execute(new[] { LogonTask() }, token);
        }

        RollbackEntry? entry = journal.Find(LogonTaskChange.KindName, TaskPath);
        if (entry == null || LogonStatus == LogonTaskStatus.Different)
        {
            return Array.Empty<GpuReportLine>();
        }

        RestoreReport report = rollback.RestoreEntries(new[] { entry });
        bool ok = report.Success;
        if (ok)
        {
            log.Action("Задача применения настроек видеокарты при входе удалена");
        }

        return new[] { new GpuReportLine("Применять при входе в Windows", ok, ok ? "задача удалена" : "не удалось удалить задачу: " + report.Failures[0].Message) };
    }

    private LogonTaskChange LogonTask() => new(tasks, TaskPath, executable, arguments,
        "Калибр: применяет сохранённые настройки видеокарты при входе в Windows", "Применять настройки видеокарты при входе в Windows");

    private static int Clamp(int value, OffsetRange? range) => range?.IsUsable == true ? range.Clamp(value) : 0;

    private static bool SafeIsApplied(IChange change)
    {
        try
        {
            return change.IsApplied();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static string SafeDescribe(IChange change)
    {
        try
        {
            return change.DescribeCurrent();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "неизвестно";
        }
    }
}
