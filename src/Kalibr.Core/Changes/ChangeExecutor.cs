using System.Security;
using Kalibr.Core.Logging;
using Kalibr.Core.Rollback;
using Kalibr.Core.Safety;

namespace Kalibr.Core.Changes;

public enum ExecutionMode
{
    /// <summary>Изменения применяются к системе.</summary>
    Live,

    /// <summary>Только показать, что изменится. В системе и журнале отката ничего не меняется.</summary>
    Preview,
}

public enum ChangeOutcome
{
    Applied,
    AlreadyApplied,
    Planned,
    Skipped,
    Failed,
}

public sealed record ChangeResult(IChange Change, ChangeOutcome Outcome, string Message, string? Current = null, string? Target = null)
{
    /// <summary>Применение завершилось ошибкой после записи, исходное состояние не подтверждено.</summary>
    public bool MayHaveChanged { get; init; }

    /// <summary>Не мешает настройке показать «Применено»: пропуск защищённого параметра считается нормой.</summary>
    public bool IsOk => Outcome is ChangeOutcome.Applied or ChangeOutcome.AlreadyApplied or ChangeOutcome.Skipped or ChangeOutcome.Planned;
}

/// <summary>
/// Выполняет изменения по единому правилу: проверка безопасности → исходное значение в журнал отката
/// (только при первом изменении) → применение. Защищённое Windows пропускается и пишется в журнал.
/// </summary>
public sealed class ChangeExecutor
{
    private readonly RollbackJournal journal;
    private readonly IActionLog log;

    public ChangeExecutor(ExecutionMode mode, RollbackJournal journal, IActionLog log)
    {
        Mode = mode;
        this.journal = journal;
        this.log = log;
    }

    public ExecutionMode Mode { get; }

    public IReadOnlyList<ChangeResult> ExecuteAll(IEnumerable<IChange> changes, string owner, CancellationToken token = default)
    {
        var results = new List<ChangeResult>();

        // Список фиксируется до применения: изменения могут влиять на то, что перечисляется (реестр, мониторы).
        foreach (IChange change in changes.ToList())
        {
            token.ThrowIfCancellationRequested();
            results.Add(Execute(change, owner));
        }

        return results;
    }

    public ChangeResult Execute(IChange change, string owner)
    {
        try
        {
            SafetyGuard.Ensure(change);
        }
        catch (SafetyViolationException ex)
        {
            log.Error($"Заблокировано правилами безопасности: {change.Title}", ex);
            return new ChangeResult(change, ChangeOutcome.Failed, ex.Message);
        }

        bool canSkipDenied = false;
        try
        {
            using var guard = Mode == ExecutionMode.Live ? journal.AcquireLock() : null;
            canSkipDenied = true;
            if (!change.IsAvailable())
            {
                return new ChangeResult(change, ChangeOutcome.Skipped, "Нет на этом ПК");
            }

            if (Mode == ExecutionMode.Preview)
            {
                bool applied = change.IsApplied();
                return new ChangeResult(
                    change,
                    applied ? ChangeOutcome.AlreadyApplied : ChangeOutcome.Planned,
                    applied ? "Уже так" : "Будет изменено",
                    change.DescribeCurrent(),
                    change.DescribeTarget());
            }

            if (change.IsApplied())
            {
                canSkipDenied = false;
                journal.AddOwner(change.Kind, change.Target, owner);
                return new ChangeResult(change, ChangeOutcome.AlreadyApplied, "Уже так");
            }

            RollbackEntry original = change.Capture();
            canSkipDenied = false;
            RecordResult record = journal.Record(original, owner, out bool newOwner);
            try
            {
                change.Apply();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Запись могла успеть выполниться частично. Не вызываем Capture повторно у произвольного изменения.
                if (!ConfirmedUnchanged(change, original))
                {
                    string message = ErrorText.ForUser(ex) + " Состояние могло измениться. Запись для отката сохранена.";
                    log.Error($"Не удалось: {change.Title}. {message}");
                    return new ChangeResult(change, ChangeOutcome.Failed, message) { MayHaveChanged = true };
                }

                if (record == RecordResult.Added)
                {
                    journal.Remove(original.Kind, original.Target);
                }
                else if (newOwner)
                {
                    journal.RemoveOwner(original.Kind, original.Target, owner);
                }

                canSkipDenied = true;
                throw;
            }

            return new ChangeResult(change, ChangeOutcome.Applied, "Применено");
        }
        catch (Exception ex) when (canSkipDenied && ex is ChangeDeniedException or UnauthorizedAccessException or SecurityException)
        {
            log.Action($"Пропущено: {change.Title} — Windows не даёт изменить этот параметр");
            return new ChangeResult(change, ChangeOutcome.Skipped, ErrorText.ForUser(ex));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error($"Не удалось: {change.Title}", ex);
            return new ChangeResult(change, ChangeOutcome.Failed, ErrorText.ForUser(ex));
        }
    }

    private bool ConfirmedUnchanged(IChange change, RollbackEntry original)
    {
        try
        {
            return change.IsUnchanged(original);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error($"Не удалось проверить исходное состояние: {change.Title}", ex);
            return false;
        }
    }
}
