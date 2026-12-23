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
    private readonly IEdgeStartupPolicy? edgePolicy;

    public AutorunService(RollbackJournal journal, RollbackService rollback, IActionLog log, IRegistry registry, IScheduledTasks tasks, IServiceManager services,
        IEdgeStartupPolicy? edgePolicy = null)
    {
        this.journal = journal;
        this.rollback = rollback;
        this.log = log;
        this.registry = registry;
        this.tasks = tasks;
        this.services = services;
        this.edgePolicy = edgePolicy;
    }

    /// <summary>Службы, которые программа перевела в «Вручную»: их нужно показывать как отключённые.</summary>
    public IReadOnlyList<string> DisabledServiceNames() =>
        journal.Snapshot()
            .Where(e => e.Kind == ServiceDisableChange.KindName && e.Owners.Any(o => o.StartsWith("startup:svc:", StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Target)
            .ToArray();

    public IReadOnlyList<AutorunEntry> WithSavedState(IReadOnlyList<AutorunEntry> entries, List<string> warnings)
    {
        if (edgePolicy == null) return entries;
        var result = entries.ToList();
        var snapshot = journal.Snapshot();
        foreach (EdgeStartupTarget target in Enum.GetValues<EdgeStartupTarget>())
        {
            RollbackEntry? rule = snapshot.FirstOrDefault(e => e.Matches(EdgePolicyChange.KindName, target.ToString()));
            bool active = false;
            if (rule != null)
            {
                try { active = edgePolicy.Exists(target); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { warnings.Add(ex.Message); }
            }
            int index = result.FindIndex(e => e.EdgeTarget == target);
            if (index >= 0)
            {
                var entry = result[index];
                bool managed = snapshot.Any(s => s.Owners.Contains(entry.Owner, StringComparer.OrdinalIgnoreCase) &&
                    s.Kind is ServiceDisableChange.KindName or TaskDisableChange.KindName && EdgeStartup.WasEnabled(s));
                result[index] = entry with { KeepDisabled = rule != null, CanPin = !active && (managed || rule != null) };
            }
            else if (rule != null)
            {
                // Даже после удаления Edge должна оставаться возможность убрать задание Калибра.
                result.Add(new AutorunEntry
                {
                    Id = "missing:" + target, Kind = target == EdgeStartupTarget.Service ? AutorunKind.Service : AutorunKind.Task,
                    Key = target == EdgeStartupTarget.Service ? "edgeupdate" : EdgeStartup.CoreTask,
                    Name = "Microsoft Edge Update — запись отсутствует", Location = EdgeStartup.TaskPath(target),
                    Command = target == EdgeStartupTarget.LogonTask ? "MicrosoftEdgeUpdate.exe" : string.Empty,
                    KeepDisabled = true, Missing = true,
                });
            }
        }
        return result;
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
        EdgeStartupTarget? target = edgePolicy == null ? null : entry.EdgeTarget;
        var rule = target == null ? null : journal.Find(EdgePolicyChange.KindName, target.Value.ToString());
        bool updateRule = enable ? rule != null : entry.CanPin && target != null;
        if (entry.IsEnabled == enable && !updateRule)
            return new(entry, true, enable ? "Уже включено" : "Уже отключено");

        if (entry.Missing && (!enable || rule == null))
            return new(entry, false, "Обновите список автозагрузки.");

        // При переустановке Edge меняется GUID задания. Удаляем прежнее правило до включения новой записи.
        if (rule != null && !rule.Owners.Contains(entry.Owner, StringComparer.OrdinalIgnoreCase))
        {
            if (!enable) return new(entry, false, "Для этой настройки уже действует правило Калибра. Сначала включите запись.");
            RestoreReport previous = rollback.RestoreOwner(rule.Owners.Single());
            if (!previous.Success) return new(entry, false, string.Join("; ", previous.Failures.Select(f => f.Message)));
            if (entry.Missing || entry.IsEnabled || (entry.Kind == AutorunKind.Task && tasks.GetEnabled(entry.Key) == true))
                return new(entry, true, "Задание Калибра удалено");
            rule = null;
        }

        IReadOnlyList<IChange> changes = AutorunChanges.For(entry, enable, registry, tasks, services);
        IChange change = changes.Single();
        RollbackEntry? saved = journal.ForOwner(entry.Owner).FirstOrDefault(e => e.Matches(change.Kind, change.Target));
        // Внешнее обновление могло вернуть исходное состояние. Повторный запрос не является откатом.
        if ((saved != null && OriginalEnabled(entry, saved) == enable) || (rule != null && enable))
        {
            RestoreReport report = rollback.RestoreOwner(entry.Owner);
            if (enable && entry.Kind == AutorunKind.Service && report.Success)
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

        if (!enable && target != null && rule == null && edgePolicy!.Exists(target.Value))
            return new(entry, false, "Одноимённое задание уже существует вне журнала Калибра. Проверьте Планировщик.");

        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        ChangeResult result = executor.Execute(change, entry.Owner);
        if (result.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped)
            return new(entry, false, result.Message);
        if (!change.IsAvailable() || !change.IsApplied())
            return new(entry, false, "Windows не подтвердила изменение. Обновите список автозагрузки.");

        if (!enable && target != null)
        {
            if (journal.Find(change.Kind, change.Target) == null)
                return new(entry, false, "Состояние изменилось до подтверждения. Обновите список.");
            ChangeResult keep = executor.Execute(new EdgePolicyChange(edgePolicy!, target.Value), entry.Owner);
            if (keep.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped)
                return new(entry, false, "Автозапуск отключён, но сохранить выбор в Планировщике не удалось. " + keep.Message);
        }
        log.Action($"Автозагрузка: {entry.Name} — {(enable ? "включено" : "отключено")}");
        return new(entry, true, enable ? "Включено" : "Отключено");
    }

    private static bool OriginalEnabled(AutorunEntry entry, RollbackEntry saved) => entry.Kind switch
    {
        AutorunKind.Service or AutorunKind.Task => EdgeStartup.WasEnabled(saved),
        AutorunKind.Edge => RegValueCodec.Decode(saved.Data)?.Data is not 0,
        _ => AutorunRules.IsApprovedEnabled(RegValueCodec.Decode(saved.Data)?.Data as byte[]),
    };

    private bool Matches(AutorunEntry entry, bool enable) => entry.Kind switch
    {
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
