using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Drivers;

/// <summary>Две политики установки драйверов должны применяться и откатываться вместе.</summary>
public sealed class DriverInstallationPolicy(RollbackJournal journal, RollbackService rollback, IActionLog log, IRegistry registry)
{
    private const string Owner = "ddu-block";
    private readonly RegistryValueChange[] changes =
    [
        new(registry, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegValue.Dword(1), "Не включать драйверы в обновления Windows"),
        new(registry, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DriverSearching", "SearchOrderConfig", RegValue.Dword(0), "Не искать драйверы в Windows Update"),
    ];

    // Учитываем в том числе прерванную запись только одной из двух политик.
    public bool CanRestore => journal.ForOwner(Owner).Count > 0;

    public void Block()
    {
        using var guard = journal.AcquireLock();
        if (changes.All(c => c.IsApplied()))
        {
            return;
        }
        if (CanRestore)
        {
            throw new InvalidOperationException("Сначала верните прежние настройки установки драйверов. В журнале осталось незавершённое изменение.");
        }

        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        try
        {
            foreach (RegistryValueChange change in changes)
            {
                var result = executor.Execute(change, Owner);
                if (!result.IsOk || result.Outcome == ChangeOutcome.Skipped)
                {
                    throw new InvalidOperationException(result.Message);
                }
            }
            if (!changes.All(c => c.IsApplied()))
            {
                throw new InvalidOperationException("Windows не подтвердила оба параметра.");
            }
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            bool restored = Restore().Success;
            throw new InvalidOperationException("Удаление драйвера остановлено. " + (restored
                ? "Прежние настройки автоустановки сохранены."
                : "Не удалось вернуть настройки автоустановки. Повторите восстановление в разделе «Удаление драйвера»."), failure);
        }
        log.Action("Запрещена автоустановка драйверов из Windows Update");
    }

    public RestoreReport Restore()
    {
        var entries = journal.ForOwner(Owner);
        if (entries.Any(e => !changes.Any(c => e.Matches(c.Kind, c.Target))))
        {
            throw new InvalidDataException("Список отката автоустановки содержит постороннюю запись. Проверьте журнал Калибра.");
        }
        RestoreReport report = rollback.RestoreOwner(Owner, entries);
        if (!report.Success)
        {
            log.Error("Не удалось вернуть прежние настройки автоустановки драйверов.");
        }
        else if (report.Restored > 0)
        {
            log.Action("Восстановлены прежние параметры установки драйверов");
        }
        return report;
    }
}
