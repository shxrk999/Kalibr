using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Autoruns;

public sealed record AutorunToggleResult(AutorunEntry Entry, bool Ok, string Message);

/// <summary>
/// Отключение и включение записей автозагрузки. Каждое изменение — через журнал отката (владелец «startup:{Id}»).
/// Включение сначала возвращает исходное значение из журнала; если записи нет — включает явно (тоже с записью в журнал).
/// </summary>
public sealed class AutorunService
{
    private readonly RollbackJournal journal;
    private readonly RollbackService rollback;
    private readonly IActionLog log;
    private readonly IRegistry registry;
    private readonly IScheduledTasks tasks;
    private readonly IServiceManager services;
    private readonly ILegacyEdgeTasks? legacyTasks;

    public AutorunService(RollbackJournal journal, RollbackService rollback, IActionLog log, IRegistry registry, IScheduledTasks tasks, IServiceManager services,
        ILegacyEdgeTasks? legacyTasks = null)
    {
        this.journal = journal;
        this.rollback = rollback;
        this.log = log;
        this.registry = registry;
        this.tasks = tasks;
        this.services = services;
        this.legacyTasks = legacyTasks;
    }

    /// <summary>Службы из журнала остаются в списке после смены типа запуска.</summary>
    public IReadOnlyList<string> DisabledServiceNames() =>
        journal.Snapshot()
            .Where(e => e.Kind == ServiceDisableChange.KindName && e.Owners.Any(o => o.StartsWith("startup:svc:", StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Target)
            .ToArray();

    public IReadOnlyList<AutorunEntry> WithSavedState(IReadOnlyList<AutorunEntry> entries)
    {
        var saved = journal.Snapshot();
        bool singleTask = entries.Count(e => e.EdgeTarget == EdgeStartupTarget.LogonTask) == 1;
        return entries.Select(e =>
        {
            if (e.EdgeTarget == null) return e;
            string kind = e.Kind == AutorunKind.Service ? ServiceDisableChange.KindName : TaskDisableChange.KindName;
            var original = saved.FirstOrDefault(s => s.Matches(kind, e.Key) && s.Owners.Contains(e.Owner, StringComparer.OrdinalIgnoreCase));
            bool restore = original != null ? OriginalEnabled(e, original)
                : singleTask && e.EdgeTarget == EdgeStartupTarget.LogonTask && PreviousLogonTask(saved) != null;
            return e with { CanRestore = restore };
        }).ToArray();
    }

    private static RollbackEntry? PreviousLogonTask(IEnumerable<RollbackEntry> entries) =>
        entries.FirstOrDefault(s => s.Kind == TaskDisableChange.KindName && EdgeStartup.IsCoreTask(s.Target) &&
            s.Data.GetValueOrDefault("enabled") == "1" && s.Owners.Contains("startup:task:" + s.Target, StringComparer.OrdinalIgnoreCase));

    public bool HasLegacyTasks()
    {
        if (legacyTasks == null) return false;
        return journal.Snapshot().Any(e => e.Kind == LegacyEdgeTaskRestorer.KindName) ||
            Enum.GetValues<EdgeStartupTarget>().Any(legacyTasks.Exists);
    }

    // Не откатываем связанные службы и задачи Microsoft при удалении старых проверок.
    public void RemoveLegacyTasks()
    {
        if (legacyTasks == null) return;
        using var guard = journal.AcquireLock();
        foreach (EdgeStartupTarget target in Enum.GetValues<EdgeStartupTarget>())
        {
            var rule = journal.Find(LegacyEdgeTaskRestorer.KindName, target.ToString());
            if (rule != null)
            {
                RestoreReport report = rollback.RestoreEntries([rule]);
                if (!report.Success)
                    throw new InvalidOperationException(string.Join("; ", report.Failures.Select(f => f.Message)));
            }
            else if (legacyTasks.Exists(target))
            {
                legacyTasks.Remove(target);
                if (legacyTasks.Exists(target))
                    throw new InvalidOperationException($"Не удалось удалить задание {EdgeStartup.TaskPath(target)}.");
            }
        }
        log.Action("Удалены прежние задания Калибра для Edge Update");
    }

    public AutorunToggleResult Toggle(AutorunEntry entry, bool enable)
    {
        try { return ToggleCore(entry, enable); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error($"Автозагрузка: {entry.Name}", ex);
            return new(entry, false, ErrorText.ForUser(ex));
        }
    }

    private AutorunToggleResult ToggleCore(AutorunEntry entry, bool enable)
    {
        using var guard = journal.AcquireLock();
        bool edgeService = entry.EdgeTarget == EdgeStartupTarget.Service;
        if (entry.IsEnabled == enable && !(enable && entry.CanRestore))
            return new(entry, true, enable ? "Уже включено" : "Уже отключено");

        IReadOnlyList<IChange> changes = AutorunChanges.For(entry, enable, registry, tasks, services);
        IChange change = changes.Single();
        RollbackEntry? saved = journal.ForOwner(entry.Owner).FirstOrDefault(e => e.Matches(change.Kind, change.Target));
        string owner = entry.Owner;
        if (saved == null && enable && entry.CanRestore && entry.EdgeTarget == EdgeStartupTarget.LogonTask)
        {
            // Установщик Edge может заменить GUID задания MachineCore.
            saved = PreviousLogonTask(journal.Snapshot());
            if (saved == null || tasks.GetEnabled(saved.Target) != null || tasks is not IEdgeTaskLookup lookup ||
                !string.Equals(lookup.FindCurrentLogonTask(), entry.Key, StringComparison.OrdinalIgnoreCase))
                return new(entry, false, "Задание Edge Update изменилось. Обновите список автозагрузки.");
            owner = "startup:task:" + saved.Target;
        }
        // Внешнее обновление могло вернуть исходное состояние. Повторный запрос не является откатом.
        if (saved != null && OriginalEnabled(entry, saved) == enable)
        {
            RestoreReport report = rollback.RestoreOwner(owner);
            if (enable && entry.Kind == AutorunKind.Service && !edgeService && report.Success)
            {
                StartService(entry.Key);
            }

            if (report.Success && !Matches(entry, enable))
                return new(entry, false, "Windows не подтвердила возврат исходного состояния.");
            string done = enable ? "включено" : "отключено";
            string text = report.Success ? $"{(enable ? "Включено" : "Отключено")} (возвращено исходное значение)" : string.Join("; ", report.Failures.Select(f => f.Message));
            log.Action($"Автозагрузка: {entry.Name} — {(report.Success ? done : "не удалось изменить")}");
            return new AutorunToggleResult(entry, report.Success, text);
        }

        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        ChangeResult result = executor.Execute(change, entry.Owner);
        if (result.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped)
            return new(entry, false, result.Message);
        if (!change.IsAvailable() || !change.IsApplied())
            return new(entry, false, "Windows не подтвердила изменение. Обновите список автозагрузки.");

        log.Action($"Автозагрузка: {entry.Name} — {(enable ? "включено" : "отключено")}");
        return new(entry, true, enable ? "Включено" : "Отключено");
    }

    private static bool OriginalEnabled(AutorunEntry entry, RollbackEntry saved) => entry.Kind switch
    {
        AutorunKind.Service when EdgeStartup.IsUpdateService(entry.Key) => saved.Data["start"] != "4",
        AutorunKind.Service => saved.Data["start"] == "2",
        AutorunKind.Task => saved.Data["enabled"] == "1",
        AutorunKind.Edge => RegValueCodec.Decode(saved.Data)?.Data is not 0,
        _ => AutorunRules.IsApprovedEnabled(RegValueCodec.Decode(saved.Data)?.Data as byte[]),
    };

    private bool Matches(AutorunEntry entry, bool enable) => entry.Kind switch
    {
        AutorunKind.Service when EdgeStartup.IsUpdateService(entry.Key) => services.Get(entry.Key) is { } edge &&
            (edge.Start != ServiceStart.Disabled) == enable,
        AutorunKind.Service => services.Get(entry.Key) is { } s && (s.Start == ServiceStart.Automatic) == enable,
        AutorunKind.Task => tasks.GetEnabled(entry.Key) == enable,
        AutorunKind.Edge => (registry.GetValue(AutorunChanges.EdgePolicyKey, entry.ValueName)?.Data is not 0) == enable,
        _ => AutorunRules.IsApprovedEnabled(registry.GetValue(entry.ApprovedKey, entry.ValueName)?.Data as byte[]) == enable,
    };

    private void StartService(string name)
    {
        try
        {
            if (services.Get(name) is { Running: false, Start: ServiceStart.Automatic })
            {
                services.Start(name, TimeSpan.FromSeconds(30));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            log.Error($"Служба {name} не запустилась", ex);
        }
    }
}
