using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
using Kalibr.Platform.Drivers;

namespace Kalibr.App.ViewModels;

public sealed record VendorChoice(GpuVendor Vendor, string Title);

public sealed record PlanGroup(string Title, IReadOnlyList<string> Items)
{
    public string Header => $"{Title} · {Items.Count}";
}

/// <summary>Предпросмотр и удаление компонентов видеодрайвера.</summary>
public sealed partial class DriverRemovalViewModel : PageViewModel
{
    private readonly DriverRemover remover;
    private readonly AnalysisViewModel analysis;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly Dispatcher dispatcher;
    private readonly bool isElevated;

    [ObservableProperty]
    private VendorChoice selectedVendor;

    [ObservableProperty]
    private bool blockWindowsUpdate = true;

    [ObservableProperty]
    private bool useSafeMode;

    [ObservableProperty]
    private bool hasPlan;

    [ObservableProperty]
    private bool hasRun;

    [ObservableProperty]
    private bool canRestoreDriverSettings;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(RebootNowCommand))]
    private bool hasPendingRemoval;

    [ObservableProperty]
    private string? planSummary;

    public DriverRemovalViewModel(DriverRemover remover, AnalysisViewModel analysis, OperationRunner operations, IDialogService dialogs, IActionLog log, Dispatcher dispatcher, bool isElevated)
        : base("Удаление драйвера")
    {
        this.remover = remover;
        this.analysis = analysis;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.dispatcher = dispatcher;
        this.isElevated = isElevated;
        GpuVendor detected = analysis.Snapshot?.PrimaryGpu?.Vendor ?? GpuVendor.Nvidia;
        selectedVendor = Vendors.FirstOrDefault(v => v.Vendor == detected) ?? Vendors[0];
        RefreshDriverSettings();
        RefreshPending();
    }

    public IReadOnlyList<VendorChoice> Vendors { get; } = new[]
    {
        new VendorChoice(GpuVendor.Nvidia, "NVIDIA"),
        new VendorChoice(GpuVendor.Amd, "AMD"),
        new VendorChoice(GpuVendor.Intel, "Intel"),
    };

    public ObservableCollection<PlanGroup> Plan { get; } = new();

    /// <summary>Журнал операции — показывается только после запуска.</summary>
    public ObservableCollection<string> OperationLog { get; } = new();

    public override void OnShown()
    {
        RefreshDriverSettings();
        RefreshPending();
    }

    private void RefreshPending()
    {
        try { HasPendingRemoval = SafeModeRunner.HasPending; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            HasPendingRemoval = true;
            log.Error("Не удалось проверить подготовку безопасного режима.", ex);
        }
    }

    [RelayCommand]
    private async Task CancelPendingAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите Калибр от имени администратора.");
            return;
        }
        if (!dialogs.Ask("Отменить удаление драйвера?",
            "Калибр проверит и вернёт обычную загрузку Windows. Драйвер останется на месте. Компьютер не перезагрузится автоматически.",
            "Вернуть обычную загрузку"))
        {
            return;
        }
        bool ok = await operations.RunAsync("Возврат обычной загрузки", _ => SafeModeRunner.Cancel());
        RefreshPending();
        if (ok)
        {
            log.Action("Удаление драйвера отменено. Обычная загрузка подтверждена.");
            dialogs.Info("Обычная загрузка восстановлена", "Удаление отменено. При следующем запуске Windows загрузится в обычном режиме.");
        }
    }

    [RelayCommand]
    private void SelectVendor(VendorChoice? choice)
    {
        if (choice != null)
        {
            SelectedVendor = choice;
        }
    }

    partial void OnSelectedVendorChanged(VendorChoice value)
    {
        Plan.Clear();
        HasPlan = false;
        PlanSummary = null;
    }

    private void RefreshDriverSettings()
    {
        try
        {
            CanRestoreDriverSettings = remover.InstallationPolicy.CanRestore;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CanRestoreDriverSettings = false;
            log.Error("Не удалось прочитать журнал автоустановки драйверов.", ex);
        }
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        RemovalPlan? plan = await ScanAsync();
        if (plan is { Items.Count: 0, Warnings.Count: 0 })
        {
            dialogs.Info("Удалять нечего", $"Драйвер {SelectedVendor.Title} на этом ПК не найден.");
        }
    }

    private async Task<RemovalPlan?> ScanAsync()
    {
        GpuVendor vendor = SelectedVendor.Vendor;
        (bool ok, RemovalPlan? plan) = await operations.RunAsync($"Поиск драйвера {SelectedVendor.Title}", c => Task.FromResult(DriverRemovalScanner.Scan(vendor)));
        if (!ok || plan == null || SelectedVendor.Vendor != vendor)
        {
            return null;
        }

        Plan.Clear();
        foreach (RemovalKind kind in Enum.GetValues<RemovalKind>())
        {
            var items = plan.Of(kind).Select(i => i.Title).ToList();
            if (items.Count > 0)
            {
                Plan.Add(new PlanGroup(RemovalPlan.KindTitle(kind), items));
            }
        }

        foreach (string warning in plan.Warnings)
        {
            log.Error("Удаление драйвера: " + warning);
        }

        HasPlan = true;
        PlanSummary = plan.Warnings.Count > 0
            ? "Список неполный. Удаление недоступно. Подробности в журнале."
            : plan.Items.Count == 0
            ? "Ничего не найдено"
            : $"Будет удалено: {plan.Items.Count}. В системе пока ничего не изменено.";
        return plan;
    }

    private bool CanRemoveOrReboot() => !HasPendingRemoval;

    [RelayCommand(CanExecute = nameof(CanRemoveOrReboot))]
    private async Task RemoveAsync()
    {
        RefreshPending();
        if (HasPendingRemoval)
        {
            dialogs.Error("Удаление отложено", "Сначала проверьте незавершённый переход в безопасный режим.");
            return;
        }
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        RemovalPlan? plan = await ScanAsync();
        if (plan == null)
        {
            return;
        }
        if (!plan.CanExecuteFor(SelectedVendor.Vendor))
        {
            dialogs.Info("Удаление не запущено", PlanSummary ?? "Проверьте список драйверов.");
            return;
        }

        var items = Plan.Select(g => new ConfirmItem($"{g.Title}: {g.Items.Count}", true)).ToList();
        bool block = BlockWindowsUpdate;
        bool safeMode = UseSafeMode;
        if (block)
        {
            items.Insert(0, new ConfirmItem("Запретить Windows ставить драйверы, пока вы не установите свой"));
        }

        if (safeMode)
        {
            items.Insert(0, new ConfirmItem("Перезагрузить ПК в безопасный режим, удалить там и вернуть обычную загрузку", true));
        }

        if (!dialogs.Confirm($"Удалить драйвер {SelectedVendor.Title}?", "Будет выполнено:", items, "Удалить драйвер", danger: true,
                warning: "После удаления разрешение экрана может снизиться. Сохраните открытые файлы." +
                    (safeMode ? " Убедитесь, что знаете пароль Windows и имеете доступ к ключу восстановления BitLocker, если диск зашифрован. До возврата обычной загрузки не перемещайте Калибр." : "")))
        {
            return;
        }

        if (safeMode)
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Не найден путь к программе");
            bool scheduled = await operations.RunAsync("Подготовка безопасного режима", c =>
                SafeModeRunner.Schedule(exe, plan, block, c.Token));
            if (scheduled)
            {
                log.Action($"Удаление драйвера {SelectedVendor.Title}: перезагрузка в безопасный режим");
            }
            RefreshPending();

            return;
        }

        OperationLog.Clear();
        await ExecuteAsync(plan, block);
    }

    private async Task<bool> ExecuteAsync(RemovalPlan plan, bool block)
    {
        if (block)
        {
            bool blocked = await operations.RunAsync("Запрет автоустановки драйверов", _ => remover.InstallationPolicy.Block());
            RefreshDriverSettings();
            if (!blocked)
            {
                return false;
            }
        }
        HasRun = true;
        void Line(string text) => dispatcher.BeginInvoke(() => OperationLog.Add(text));

        (bool ok, (int Done, int Failed, int OnReboot) result) = await operations.RunAsync($"Удаление драйвера {GpuVendorProfile.For(plan.Vendor).Title}", c =>
            Task.FromResult(remover.Execute(plan, s =>
            {
                Line(s);
                c.Report("Удаление драйвера: " + s.TrimStart('✓', '✗', ' '));
            }, c.Token)));
        if (ok)
        {
            Line($"Готово: выполнено {result.Done}, ошибок {result.Failed}, удалится при перезагрузке {result.OnReboot}. Перезагрузите ПК.");
        }
        return ok && result.Failed == 0;
    }

    /// <summary>Запуск в безопасном режиме: сначала — вернуть обычную загрузку, затем удалить и перезагрузить.</summary>
    public async Task RunSafeModePassAsync(GpuVendor vendor, bool block)
    {
        SelectedVendor = Vendors.First(v => v.Vendor == vendor);
        OperationLog.Clear();
        HasRun = true;
        var (prepared, planId) = await operations.RunAsync("Проверка безопасного режима",
            _ => Task.FromResult(SafeModeRunner.PrepareRemoval(vendor, block)));
        RefreshPending();
        if (!prepared)
        {
            const string reason = "Драйвер не удалён. Автоматической перезагрузки не будет. Проверьте обычную загрузку Windows.";
            log.Error(reason);
            OperationLog.Add("✗ " + reason);
            return;
        }
        OperationLog.Add("✓ Обычная загрузка восстановлена");
        log.Action("Обычная загрузка восстановлена");

        RemovalPlan? plan = await ScanAsync();
        if (plan == null || !plan.CanResumeFor(vendor, planId))
        {
            const string mismatch = "После перезагрузки не удалось подтвердить прежний список компонентов. " +
                "Драйвер не удалён. Перезагрузите ПК в обычный режим и проверьте список заново.";
            log.Error(mismatch);
            OperationLog.Add("✗ " + mismatch);
            dialogs.Error("Автоматическое удаление отменено", mismatch);
            return;
        }
        if (!await ExecuteAsync(plan, block))
        {
            OperationLog.Add("Автоматическая перезагрузка отменена. Проверьте журнал и перезагрузите ПК вручную.");
            return;
        }

        bool restarting = await operations.RunAsync("Перезагрузка в обычный режим", _ =>
        {
            var (code, message) = Kalibr.Platform.SystemImpl.ProcessRunner.Run(
                System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                "/r /t 60 /c \"Калибр: удаление драйвера завершено, перезагрузка в обычный режим\"", 30);
            if (code != 0)
            {
                throw new InvalidOperationException("Windows отклонила перезагрузку. " + message);
            }
        });
        OperationLog.Add(restarting ? "ПК перезагрузится в обычный режим через 60 секунд." : "Перезагрузите ПК вручную.");
    }

    [RelayCommand]
    private async Task UnblockAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }
        if (!dialogs.Confirm("Вернуть прежние настройки установки драйверов?", null,
                new[] { new ConfirmItem("Вернуть прежние значения политик Windows Update для драйверов") }, "Восстановить"))
        {
            return;
        }

        var (ok, report) = await operations.RunAsync("Возврат настроек автоустановки драйверов", _ => Task.FromResult(remover.InstallationPolicy.Restore()));
        RefreshDriverSettings();
        if (ok && (report is not { Success: true } || CanRestoreDriverSettings))
        {
            dialogs.Error("Настройки восстановлены не полностью", "Проверьте журнал и повторите восстановление.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveOrReboot))]
    private void RebootNow()
    {
        RefreshPending();
        if (HasPendingRemoval)
        {
            dialogs.Error("Перезагрузка отложена", "Сначала подтвердите возврат обычной загрузки Windows.");
            return;
        }
        if (dialogs.Ask("Перезагрузить сейчас?", "Сохраните открытые файлы.", "Перезагрузить"))
        {
            log.Action("Перезагрузка после удаления драйвера");
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        }
    }
}
