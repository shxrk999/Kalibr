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

    public AutorunService(RollbackJournal journal, RollbackService rollback, IActionLog log, IRegistry registry, IScheduledTasks tasks, IServiceManager services)
    {
        this.journal = journal;
        this.rollback = rollback;
        this.log = log;
        this.registry = registry;
        this.tasks = tasks;
        this.services = services;
    }

    /// <summary>Службы, которые программа перевела в «Вручную»: их нужно показывать как отключённые.</summary>
    public IReadOnlyList<string> DisabledServiceNames() =>
        journal.Snapshot()
            .Where(e => e.Kind == ServiceDisableChange.KindName && e.Owners.Any(o => o.StartsWith("startup:svc:", StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Target)
            .ToArray();

    public AutorunToggleResult Toggle(AutorunEntry entry, bool enable)
    {
        if (entry.IsEnabled == enable)
        {
            return new AutorunToggleResult(entry, true, enable ? "Уже включено" : "Уже отключено");
        }

        using var guard = journal.AcquireLock();
        // Программа уже меняла эту запись: обратное переключение — это возврат исходного значения из журнала.
        if (journal.ForOwner(entry.Owner).Count > 0)
        {
            RestoreReport report = rollback.RestoreOwner(entry.Owner);
            if (enable && entry.Kind == AutorunKind.Service && report.Success)
            {
                StartService(entry.Key);
            }

            string done = enable ? "включено" : "отключено";
            string text = report.Success ? $"{(enable ? "Включено" : "Отключено")} (возвращено исходное значение)" : string.Join("; ", report.Failures.Select(f => f.Message));
            log.Action($"Автозагрузка: {entry.Name} — {(report.Success ? done : "не удалось изменить")}");
            return new AutorunToggleResult(entry, report.Success, text);
        }

        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        IReadOnlyList<ChangeResult> results = executor.ExecuteAll(AutorunChanges.For(entry, enable, registry, tasks, services), entry.Owner);
        ChangeResult? bad = results.FirstOrDefault(r => r.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped);
        bool ok = bad == null;
        log.Action($"Автозагрузка: {entry.Name} — {(ok ? (enable ? "включено" : "отключено") : "не удалось изменить")}");
        return new AutorunToggleResult(entry, ok, ok ? (enable ? "Включено" : "Отключено") : bad!.Message);
    }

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
