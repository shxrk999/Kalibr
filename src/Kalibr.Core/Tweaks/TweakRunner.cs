using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Model;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;

namespace Kalibr.Core.Tweaks;

/// <summary>Состояние пункта и, если он не поддерживается, причина.</summary>
public sealed record TweakState(TweakStatus Status, string? Reason);

/// <summary>Оценка состояния, применение и откат пунктов «Оптимизации».</summary>
public sealed class TweakRunner
{
    private readonly RollbackJournal journal;
    private readonly RollbackService rollback;
    private readonly AppStateStore state;
    private readonly IActionLog log;

    public TweakRunner(RollbackJournal journal, RollbackService rollback, AppStateStore state, IActionLog log)
    {
        this.journal = journal;
        this.rollback = rollback;
        this.state = state;
        this.log = log;
    }

    public static string ChangeKey(IChange change) => change.Kind + "|" + change.Target;

    /// <summary>
    /// «Применено» — все доступные изменения уже в нужном состоянии. Параметры, которые Windows не дала изменить,
    /// не мешают пункту показать «Применено».
    /// </summary>
    public TweakState Evaluate(Tweak tweak, TweakContext ctx)
    {
        try
        {
            return ReadState(tweak, ctx);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            log.Error($"Не удалось проверить настройку «{tweak.Title}»", ex);
            return new TweakState(TweakStatus.Unverified, ErrorText.ForUser(ex));
        }
    }

    private TweakState ReadState(Tweak tweak, TweakContext ctx)
    {
        string? reason = tweak.UnsupportedReason(ctx);
        if (reason != null)
        {
            return new TweakState(TweakStatus.Unsupported, reason);
        }

        IReadOnlySet<string> skipped = state.Current.SkippedFor(tweak.Id);
        int available = 0;
        bool denied = false;
        bool allApplied = true;
        foreach (IChange change in tweak.Changes(ctx))
        {
            try
            {
                if (!change.IsAvailable())
                {
                    continue;
                }

                if (skipped.Contains(ChangeKey(change)))
                {
                    denied = true;
                    continue;
                }
                if (!change.IsApplied())
                {
                    allApplied = false;
                }
                available++;
            }
            catch (Exception ex) when (ex is ChangeDeniedException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                denied = true;
            }
        }

        if (available == 0)
        {
            if (denied)
            {
                log.Service($"Проверка «{tweak.Title}» пропущена. Нет доступа к параметрам.");
                return new TweakState(TweakStatus.Unverified, "Windows ограничила доступ ко всем параметрам этого пункта.");
            }
            return new TweakState(TweakStatus.Unsupported, "Нечего менять на этом ПК");
        }

        return new TweakState(allApplied ? TweakStatus.Applied : TweakStatus.NotApplied, null);
    }

    /// <summary>Применить пункт: исходные значения — в журнал отката, защищённое пропускается.</summary>
    public TweakResult Apply(Tweak tweak, TweakContext ctx, CancellationToken token)
    {
        using var guard = journal.AcquireLock();
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        TweakResult result = tweak.Apply(ctx, executor, token);

        var skipped = result.Changes
            .Where(c => c.Outcome == ChangeOutcome.Skipped && c.Message != "Нет на этом ПК")
            .Select(c => ChangeKey(c.Change))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int applied = result.Changes.Count(c => c.Outcome == ChangeOutcome.Applied);
        if (result.Ok && result.Changes.Any(c => c.Outcome is ChangeOutcome.Applied or ChangeOutcome.AlreadyApplied))
        {
            state.Update(s => s.MarkApplied(tweak.Id, skipped));
        }
        if (applied > 0)
        {
            RunAfterChange(tweak, ctx);
        }
        string skippedText = result.Skipped > 0 ? $", пропущено защищённых: {result.Skipped}" : string.Empty;
        string summary = $"{tweak.Title} (изменено параметров: {applied}{skippedText})";
        if (!result.Ok)
        {
            log.Error($"Завершено с ошибками: {summary}");
        }
        else
        {
            log.Action((applied > 0 ? "Применено: " : "Без изменений: ") + summary);
        }
        foreach (string note in result.Notes)
        {
            log.Action($"{tweak.Title}: {note}");
        }

        return result;
    }

    /// <summary>Предпросмотр: что изменится. В системе и журнале ничего не меняется.</summary>
    public IReadOnlyList<ChangeResult> Preview(Tweak tweak, TweakContext ctx, CancellationToken token)
    {
        var executor = new ChangeExecutor(ExecutionMode.Preview, journal, log);
        return executor.ExecuteAll(tweak.Changes(ctx), tweak.Id, token);
    }

    /// <summary>«Откатить выбранную».</summary>
    public RestoreReport Restore(Tweak tweak, TweakContext ctx, IReadOnlyList<RollbackEntry>? confirmed = null)
    {
        using var guard = journal.AcquireLock();
        RestoreReport report = rollback.RestoreOwner(tweak.Id, confirmed);
        if (report.Success)
        {
            state.Update(s => s.MarkRestored(tweak.Id));
        }

        if (report.Restored > 0)
        {
            RunAfterChange(tweak, ctx);
        }
        log.Action(report.Success
            ? $"Откат: {tweak.Title} (восстановлено параметров: {report.Restored})"
            : $"Откат: {tweak.Title} — не всё удалось вернуть ({report.Failures.Count})");
        return report;
    }

    /// <summary>«Откатить всё».</summary>
    public RestoreReport RestoreAll(IEnumerable<Tweak> tweaks, TweakContext ctx, IReadOnlyList<RollbackEntry>? confirmed = null)
    {
        using var guard = journal.AcquireLock();
        bool restoringGpu = journal.ForOwner(Gpu.GpuService.Owner).Count > 0;
        RestoreReport report = rollback.RestoreAll(confirmed);
        if (report.Success)
        {
            state.Update(s =>
            {
                s.MarkAllRestored();
                if (restoringGpu)
                {
                    s.Gpu = null;
                }
            });
        }

        foreach (Tweak tweak in tweaks)
        {
            RunAfterChange(tweak, ctx);
        }

        log.Action(report.Success
            ? $"Откатить всё: восстановлено параметров: {report.Restored}"
            : $"Откатить всё: не всё удалось вернуть ({report.Failures.Count})");
        return report;
    }

    /// <summary>Есть ли у пункта записи в журнале отката.</summary>
    public bool HasRollback(Tweak tweak) => journal.ForOwner(tweak.Id).Count > 0;

    public bool HasAnyRollback => journal.Count > 0;

    private void RunAfterChange(Tweak tweak, TweakContext ctx)
    {
        try
        {
            tweak.AfterChange(ctx);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error($"{tweak.Title}: не удалось применить изменения сразу (подействуют после перезагрузки)", ex);
        }
    }
}
