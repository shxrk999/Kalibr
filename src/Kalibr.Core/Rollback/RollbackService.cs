using Kalibr.Core.Changes;
using Kalibr.Core.Logging;

namespace Kalibr.Core.Rollback;

/// <summary>Возвращает исходное состояние для записей одного вида.</summary>
public interface IRestorer
{
    string Kind { get; }

    void Restore(RollbackEntry entry);
}

public sealed record RestoreFailure(RollbackEntry Entry, string Message);

public sealed record RestoreReport(int Restored, int Kept, IReadOnlyList<RestoreFailure> Failures)
{
    public bool Success => Failures.Count == 0;
}

/// <summary>
/// Откат по журналу. Запись удаляется из журнала только после успешного восстановления —
/// неудачные остаются, чтобы их можно было откатить позже.
/// </summary>
public sealed class RollbackService
{
    private readonly RollbackJournal journal;
    private readonly IActionLog log;
    private readonly Dictionary<string, IRestorer> restorers;

    public RollbackService(RollbackJournal journal, IEnumerable<IRestorer> restorers, IActionLog log)
    {
        this.journal = journal;
        this.log = log;
        this.restorers = restorers.ToDictionary(r => r.Kind, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Что будет восстановлено при откате одной настройки (без изменений в системе).</summary>
    public IReadOnlyList<RollbackEntry> PlanOwner(string owner) =>
        journal.ForOwner(owner).Where(e => e.Owners.Count == 1).Reverse().ToArray();

    /// <summary>Откат одной настройки. Значения, которые нужны ещё другим настройкам, не трогаются.</summary>
    public RestoreReport RestoreOwner(string owner, IReadOnlyList<RollbackEntry>? confirmed = null)
    {
        using var guard = journal.AcquireLock();
        int restored = 0;
        int kept = 0;
        var failures = new List<RestoreFailure>();

        var entries = journal.ForOwner(owner);
        CheckPlan(entries, confirmed);
        foreach (RollbackEntry entry in entries.Reverse())
        {
            if (entry.Owners.Count > 1)
            {
                journal.RemoveOwner(entry.Kind, entry.Target, owner);
                kept++;
                continue;
            }

            if (TryRestore(entry, failures))
            {
                restored++;
            }
        }

        return new RestoreReport(restored, kept, failures);
    }

    /// <summary>«Откатить всё» — в обратном порядке.</summary>
    public RestoreReport RestoreAll(IReadOnlyList<RollbackEntry>? confirmed = null)
    {
        using var guard = journal.AcquireLock();
        int restored = 0;
        var failures = new List<RestoreFailure>();
        var entries = journal.Snapshot();
        CheckPlan(entries, confirmed);
        foreach (RollbackEntry entry in entries.Reverse())
        {
            if (TryRestore(entry, failures))
            {
                restored++;
            }
        }

        return new RestoreReport(restored, 0, failures);
    }

    /// <summary>Откат отдельных записей (например, удалить созданную программой задачу).</summary>
    public RestoreReport RestoreEntries(IEnumerable<RollbackEntry> entries)
    {
        using var guard = journal.AcquireLock();
        int restored = 0;
        var failures = new List<RestoreFailure>();
        foreach (RollbackEntry entry in entries)
        {
            RollbackEntry? current = journal.Find(entry.Kind, entry.Target);
            if (current == null)
            {
                continue;
            }
            if (!current.SameRecord(entry))
            {
                failures.Add(new RestoreFailure(entry, "Запись отката изменилась. Повторите операцию."));
                continue;
            }
            if (TryRestore(current, failures))
            {
                restored++;
            }
        }

        return new RestoreReport(restored, 0, failures);
    }

    private static void CheckPlan(IReadOnlyList<RollbackEntry> entries, IReadOnlyList<RollbackEntry>? confirmed)
    {
        if (confirmed != null && (entries.Count != confirmed.Count || !entries.Zip(confirmed).All(p => p.First.SameRecord(p.Second))))
        {
            throw new InvalidOperationException("Список изменений обновился. Проверьте его и подтвердите откат ещё раз.");
        }
    }

    private bool TryRestore(RollbackEntry entry, List<RestoreFailure> failures)
    {
        // Пока автоматическая проверка действует, восстановленная настройка снова сбросится.
        if (failures.Any(f => f.Entry.Kind == Autoruns.LegacyEdgeTaskRestorer.KindName &&
            f.Entry.Owners.Intersect(entry.Owners, StringComparer.OrdinalIgnoreCase).Any()))
        {
            failures.Add(new RestoreFailure(entry, "Сначала отмените задание Калибра для Edge Update."));
            return false;
        }
        if (!restorers.TryGetValue(entry.Kind, out IRestorer? restorer))
        {
            string message = $"Не умею откатывать записи вида «{entry.Kind}»";
            failures.Add(new RestoreFailure(entry, message));
            log.Error($"Откат «{entry.Title}»: {message}");
            return false;
        }

        try
        {
            restorer.Restore(entry);
            journal.Remove(entry.Kind, entry.Target);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = ErrorText.ForUser(ex);
            failures.Add(new RestoreFailure(entry, message));
            log.Error($"Откат «{entry.Title}» не выполнен: {message}");
            return false;
        }
    }
}
