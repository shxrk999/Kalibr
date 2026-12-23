using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.Core.Autoruns;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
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

    public string StateText => Entry.IsEnabled ? "Включено" : "Отключено";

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
    private bool isLoaded;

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
        if (!IsLoaded && !operations.IsBusy)
        {
            _ = RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        (bool ok, (IReadOnlyList<AutorunEntry> Entries, List<string> Warnings) result) = await operations.RunAsync("Чтение автозагрузки", c =>
        {
            var warnings = new List<string>();
            IReadOnlyList<AutorunEntry> entries = scanner.Scan(service.DisabledServiceNames(), warnings);
            return Task.FromResult((entries, warnings));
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

        IsLoaded = true;
    }

    [RelayCommand]
    private Task DisableCheckedAsync() => ToggleAsync(false);

    [RelayCommand]
    private Task EnableCheckedAsync() => ToggleAsync(true);

    private async Task ToggleAsync(bool enable)
    {
        List<AutorunRow> selected = Rows.Where(r => r.IsChecked && r.IsEnabled != enable).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Нечего менять", enable ? "Отметьте отключённые записи, которые нужно включить." : "Отметьте включённые записи, которые нужно отключить.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        var items = selected.Select(r => new ConfirmItem(r.Hint == null ? r.Name : $"{r.Name} — {r.Hint}", r.Hint != null && !enable)).ToList();
        string heading = enable ? "Включить отмеченные?" : "Отключить отмеченные?";
        string message = enable ? "Будут снова запускаться вместе с Windows:" : "Перестанут запускаться вместе с Windows (ничего не удаляется, можно включить обратно):";
        if (!dialogs.Confirm(heading, message, items, enable ? "Включить" : "Отключить"))
        {
            return;
        }

        (bool ok, List<AutorunToggleResult>? results) = await operations.RunAsync(enable ? "Включение автозагрузки" : "Отключение автозагрузки", c =>
        {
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
