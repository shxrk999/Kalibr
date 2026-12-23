using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.Core.Autoruns;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
using Kalibr.Core.Services;
using Kalibr.Platform.Autoruns;

namespace Kalibr.App.ViewModels;

public sealed partial class AutorunRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked;

    public AutorunRow(AutorunEntry entry)
    {
        Entry = entry;
    }

    public AutorunEntry Entry { get; }

    public string Name => Entry.Name;

    public string Command => Entry.Command;

    public string TypeText => Entry.TypeText;

    public bool IsEnabled => Entry.IsEnabled;

    public string StateText => Entry.StartType switch
    {
        ServiceStart.Disabled when Entry.IsEnabled => "Не остановлена",
        ServiceStart.Disabled => "Отключена",
        ServiceStart.Manual => "Вручную",
        ServiceStart.Automatic => "Автоматически",
        _ => Entry.IsEnabled ? "Включено" : "Отключено",
    };

    public bool IsMicrosoft => Entry.IsMicrosoft;

    public string? Hint => Entry.Hint;

    public string Details => Hint == null ? Entry.Location : $"{Entry.Location}. {Hint}";
}

/// <summary>Отключение и восстановление записей автозагрузки без их удаления.</summary>
public sealed partial class AutorunsViewModel : PageViewModel
{
    private readonly AutorunScanner scanner;
    private readonly AutorunService service;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly bool isElevated;

    [ObservableProperty]
    private AutorunRow? selectedRow;

    [ObservableProperty]
    private bool hasEdgeStartup;

    [ObservableProperty]
    private bool hasLegacyTasks;

    public AutorunsViewModel(AutorunScanner scanner, AutorunService service, OperationRunner operations, IDialogService dialogs, IActionLog log, bool isElevated)
        : base("Автозагрузка")
    {
        this.scanner = scanner;
        this.service = service;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.isElevated = isElevated;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRows));
    }

    public ObservableCollection<AutorunRow> Rows { get; } = new();

    public bool HasRows => Rows.Count > 0;

    public override void OnShown()
    {
        if (!operations.IsBusy && !Rows.Any(r => r.IsChecked))
        {
            _ = RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        (bool ok, (IReadOnlyList<AutorunEntry> Entries, List<string> Warnings, bool Legacy) result) = await operations.RunAsync("Чтение автозагрузки", c =>
        {
            var warnings = new List<string>();
            IReadOnlyList<AutorunEntry> entries = scanner.Scan(service.DisabledServiceNames(), warnings);
            bool legacy = false;
            try { legacy = service.HasLegacyTasks(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warnings.Add("задания Калибра 0.9.2 — " + ex.Message);
            }

            return Task.FromResult((service.WithSavedState(entries), warnings, legacy));
        });
        if (!ok)
        {
            return;
        }

        foreach (string w in result.Warnings)
        {
            log.Error("Автозагрузка: не удалось прочитать " + w);
        }

        Rows.Clear();
        foreach (AutorunEntry e in result.Entries)
        {
            Rows.Add(new AutorunRow(e));
        }

        HasLegacyTasks = result.Legacy;
        HasEdgeStartup = Rows.Any(r => r.Entry.EdgeTarget != null);
    }

    [RelayCommand]
    private Task DisableCheckedAsync() => ToggleAsync(false);

    [RelayCommand]
    private Task EnableCheckedAsync() => ToggleAsync(true);

    [RelayCommand]
    private Task DisableEdgeAsync() => ToggleAsync(false, edgeOnly: true);

    [RelayCommand]
    private Task RestoreEdgeAsync() => ToggleAsync(true, edgeOnly: true);

    [RelayCommand]
    private async Task RemoveLegacyTasksAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        if (!dialogs.Confirm("Удалить задания Калибра 0.9.2?",
            "Фоновые проверки Edge Update прекратятся. Текущие параметры служб и заданий Microsoft сохранятся.",
            [], "Удалить")) return;

        await operations.RunAsync("Удаление заданий Калибра 0.9.2", _ => service.RemoveLegacyTasks());
        await RefreshAsync();
    }

    private async Task ToggleAsync(bool enable, bool edgeOnly = false)
    {
        List<AutorunRow> selected = Rows.Where(r => edgeOnly
            ? r.Entry.EdgeTarget != null && (enable ? r.Entry.CanRestore : r.IsEnabled)
            : r.IsChecked && (r.IsEnabled != enable || (enable && r.Entry.CanRestore))).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Нечего менять", edgeOnly
                ? (enable ? "Нет сохранённых настроек Edge Update для восстановления." : "Все найденные записи Edge Update уже отключены.")
                : (enable ? "Отметьте отключённые записи, которые нужно включить." : "Отметьте включённые записи, которые нужно отключить."));
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        var items = selected.Select(r => new ConfirmItem(enable || r.Hint == null ? r.Name : $"{r.Name} — {r.Hint}", r.Hint != null && !enable)).ToList();
        bool edge = selected.Any(r => r.Entry.EdgeTarget != null);
        bool cleanup = edge && HasLegacyTasks;
        string heading = edgeOnly
            ? (enable ? "Восстановить Edge Update?" : "Отключить Edge Update?")
            : (enable ? "Включить отмеченные?" : "Отключить отмеченные?");
        string message = enable ? "Записи будут включены." : "Записи будут отключены. Их можно включить обратно.";
        if (edge)
        {
            message = enable
                ? "Калибр вернёт сохранённые параметры запуска. Службы Edge Update без сохранённых параметров перейдут в ручной режим."
                : "Калибр один раз отключит указанные записи и остановит выбранные службы Edge Update. Установщик или обновление Windows могут вернуть автозапуск.";
            if (cleanup) message += " Калибр также удалит свои задания проверки Edge Update из версии 0.9.2.";
        }
        if (!dialogs.Confirm(heading, message, items, enable ? (edgeOnly ? "Восстановить" : "Включить") : "Отключить",
            danger: edge && !enable, warning: edge && !enable
                ? "Edge и WebView2 могут перестать получать обновления безопасности." : null))
        {
            return;
        }

        (bool ok, List<AutorunToggleResult>? results) = await operations.RunAsync(enable ? "Включение автозагрузки" : "Отключение автозагрузки", c =>
        {
            if (cleanup) service.RemoveLegacyTasks();
            var list = new List<AutorunToggleResult>();
            for (int i = 0; i < selected.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"{(enable ? "Включаю" : "Отключаю")}: {selected[i].Name}", 100.0 * i / selected.Count);
                list.Add(service.Toggle(selected[i].Entry, enable));
            }

            return Task.FromResult(list);
        });

        await RefreshAsync();
        if (ok && results != null && results.Any(r => !r.Ok))
        {
            dialogs.InfoList("Не всё удалось изменить", null, results.Select(r => new ConfirmItem($"{r.Entry.Name} — {r.Message}", !r.Ok)).ToList());
        }
    }
}
