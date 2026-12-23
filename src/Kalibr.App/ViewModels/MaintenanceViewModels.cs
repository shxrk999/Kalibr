using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.App.Services;
using Kalibr.Core.Apps;
using Kalibr.Core.Cleanup;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
using Kalibr.Platform.Apps;
using Kalibr.Platform.Cleanup;

namespace Kalibr.App.ViewModels;

public sealed partial class AppRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked;

    public AppRow(BuiltInApp app)
    {
        App = app;
        IsChecked = app.DefaultChecked;
    }

    public BuiltInApp App { get; }

    public string Title => App.Title;

    public string Package => App.Package;
}

/// <summary>Встроенные приложения Windows.</summary>
public sealed partial class AppsViewModel : ObservableObject
{
    private readonly AppxManager appx;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly bool isElevated;

    [ObservableProperty]
    private bool isLoaded;

    public AppsViewModel(AppxManager appx, OperationRunner operations, IDialogService dialogs, IActionLog log, bool isElevated)
    {
        this.appx = appx;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.isElevated = isElevated;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRows));
    }

    public ObservableCollection<AppRow> Rows { get; } = new();

    public bool HasRows => Rows.Count > 0;

    [RelayCommand]
    private async Task RemoveGameBarAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }
        if (!dialogs.Confirm("Удалить Xbox Game Bar?", "Действие применяется к учётной записи, от имени которой запущен «Калибр».",
                new[] { new ConfirmItem("Удалить Xbox Game Bar для текущего пользователя", true) }, "Удалить", danger: true,
                warning: "Для возврата приложения потребуется установка из Microsoft Store."))
        {
            return;
        }

        (bool ok, AppRemoval? result) = await operations.RunAsync("Удаление Xbox Game Bar", _ => Task.FromResult(appx.RemoveGameBarForCurrentUser()));
        if (ok && result != null)
        {
            if (result.Removed)
            {
                log.Action(result.Message);
                dialogs.Info("Xbox Game Bar", result.Message);
            }
            else
            {
                log.Error(result.Message);
                dialogs.Error("Xbox Game Bar", result.Message);
            }
        }
    }

    [RelayCommand]
    private void OpenGameBarStore()
    {
        if (!ShellLauncher.Open(ShellLauncher.XboxGameBarStore))
        {
            dialogs.Error("Microsoft Store", "Не удалось открыть страницу Xbox Game Bar.");
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        (bool ok, IReadOnlyList<BuiltInApp>? apps) = await operations.RunAsync("Поиск встроенных приложений", c => Task.FromResult(AppCatalog.Present(appx.Present())));
        if (!ok || apps == null)
        {
            return;
        }

        Rows.Clear();
        foreach (BuiltInApp app in apps)
        {
            Rows.Add(new AppRow(app));
        }

        IsLoaded = true;
    }

    [RelayCommand]
    private async Task RemoveCheckedAsync()
    {
        List<AppRow> selected = Rows.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Ничего не отмечено", "Отметьте приложения, которые нужно удалить.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        if (!dialogs.Confirm("Удалить приложения?", "Будут удалены для всех пользователей и из образа Windows:",
                selected.Select(r => new ConfirmItem(r.Title)).ToList(), "Удалить", danger: true,
                warning: "Вернуть приложение можно только установкой из Microsoft Store."))
        {
            return;
        }

        (bool ok, List<AppRemoval>? results) = await operations.RunAsync("Удаление приложений", c =>
        {
            var list = new List<AppRemoval>();
            for (int i = 0; i < selected.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"Удаляю: {selected[i].Title}", 100.0 * i / selected.Count);
                AppRemoval r = appx.Remove(selected[i].Package);
                if (r.Removed)
                {
                    log.Action($"Удалено приложение: {selected[i].Title}");
                }
                else
                {
                    log.Error($"Не удалено приложение {selected[i].Title}: {r.Message}");
                }

                list.Add(r);
            }

            return Task.FromResult(list);
        });

        if (ok && results != null)
        {
            dialogs.InfoList("Удаление завершено", null, results.Select(r =>
                new ConfirmItem($"{selected.First(s => s.Package == r.Package).Title} — {(r.Removed ? "удалено" : r.Message)}", !r.Removed)).ToList());
        }

        await LoadAsync();
    }
}

public sealed partial class CleanupRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked;

    [ObservableProperty]
    private string size = string.Empty;

    public CleanupRow(CleanupItem item)
    {
        Item = item;
        IsChecked = item.DefaultChecked;
    }

    public CleanupItem Item { get; }

    public string Title => Item.Title;

    public bool Dangerous => Item.Dangerous;

    public string Details => Item.Warning == null ? Item.Description : $"{Item.Description} {Item.Warning}";
}

/// <summary>Очистка системы.</summary>
public sealed partial class CleanupViewModel : ObservableObject
{
    private readonly SystemCleaner cleaner;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly bool isElevated;

    [ObservableProperty]
    private CleanupRow? selectedRow;

    public CleanupViewModel(SystemCleaner cleaner, OperationRunner operations, IDialogService dialogs, IActionLog log, bool isElevated)
    {
        this.cleaner = cleaner;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.isElevated = isElevated;
        foreach (CleanupItem item in CleanupCatalog.All)
        {
            Rows.Add(new CleanupRow(item));
        }
    }

    public ObservableCollection<CleanupRow> Rows { get; } = new();

    [RelayCommand]
    private async Task EstimateAsync()
    {
        (bool ok, List<long?>? sizes) = await operations.RunAsync("Оценка размера", c =>
        {
            var list = new List<long?>();
            for (int i = 0; i < Rows.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"Оценка: {Rows[i].Title}", 100.0 * i / Rows.Count);
                list.Add(cleaner.Estimate(Rows[i].Item.Id));
            }

            return Task.FromResult(list);
        });
        if (!ok || sizes == null)
        {
            return;
        }

        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].Size = sizes[i] is long b ? HardwareText.FileSize(b) : "—";
        }
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        List<CleanupRow> selected = Rows.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Ничего не отмечено", "Отметьте пункты очистки.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        var warnings = selected.Where(r => r.Item.Warning != null && r.Item.Id != CleanupCatalog.Downloads).Select(r => r.Item.Warning!).ToList();
        if (!dialogs.Confirm("Очистить отмеченное?", "Будет выполнено:", selected.Select(r => new ConfirmItem(r.Title, r.Dangerous)).ToList(),
                "Очистить", danger: selected.Any(r => r.Dangerous), warning: warnings.Count > 0 ? string.Join(" ", warnings) : null))
        {
            return;
        }

        // «Загрузки» — отдельное предупреждение.
        if (selected.Any(r => r.Item.Id == CleanupCatalog.Downloads) &&
            !dialogs.Confirm("Удалить всё из «Загрузок»?", SystemCleaner.Folder("DOWNLOADS"), new[] { new ConfirmItem("Все файлы и папки в «Загрузках»", true) },
                "Удалить всё", danger: true, warning: CleanupCatalog.Get(CleanupCatalog.Downloads).Warning))
        {
            return;
        }

        long freeBefore = SystemCleaner.FreeSpace();
        (bool ok, List<CleanupItemResult>? results) = await operations.RunAsync("Очистка системы", c =>
        {
            var list = new List<CleanupItemResult>();
            for (int i = 0; i < selected.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"Очистка: {selected[i].Title}", 100.0 * i / selected.Count);
                CleanupItemResult r = cleaner.Run(selected[i].Item.Id, c.Token);
                if (r.Ok)
                {
                    log.Action($"Очистка: {r.Title} — {HardwareText.FileSize(r.Bytes)}. {r.Message}");
                }
                else
                {
                    log.Error($"Очистка: {r.Title} — {r.Message}");
                }

                list.Add(r);
            }

            return Task.FromResult(list);
        });
        if (!ok || results == null)
        {
            return;
        }

        long freed = Math.Max(0, SystemCleaner.FreeSpace() - freeBefore);
        log.Action($"Очистка завершена, освобождено {HardwareText.FileSize(freed)}");
        dialogs.InfoList("Очистка завершена", $"Освобождено места: {HardwareText.FileSize(freed)}.",
            results.Select(r => new ConfirmItem($"{r.Title} — {(r.Ok ? HardwareText.FileSize(r.Bytes) + ". " + r.Message : r.Message)}", !r.Ok)).ToList());
        await EstimateAsync();
    }
}

/// <summary>Google Chrome.</summary>
public sealed partial class ChromeViewModel : ObservableObject
{
    private readonly ChromeInstaller installer;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly string downloadDir;
    private readonly bool isElevated;

    [ObservableProperty]
    private string versionText = string.Empty;

    public ChromeViewModel(ChromeInstaller installer, OperationRunner operations, IDialogService dialogs, IActionLog log, string downloadDir, bool isElevated)
    {
        this.installer = installer;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.downloadDir = downloadDir;
        this.isElevated = isElevated;
        Refresh();
    }

    public void Refresh()
    {
        string? version = ChromeInstaller.InstalledVersion();
        VersionText = version == null ? "Не установлен" : $"Установлена версия {version}";
        log.Service("Версия Chrome: " + (version ?? "нет"));
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        if (!dialogs.Confirm("Установить последнюю версию Chrome?", "Будет сделано:",
                new[]
                {
                    new ConfirmItem("Скачать официальный установщик с dl.google.com (около 160 МБ)"),
                    new ConfirmItem("Проверить цифровую подпись Google LLC"),
                    new ConfirmItem("Установить или обновить Chrome без окон установщика"),
                },
                "Установить"))
        {
            return;
        }

        (bool ok, string? version) = await operations.RunAsync("Установка Chrome", async c =>
        {
            c.Report("Скачивание Chrome", 0);
            return await installer.DownloadAndInstallAsync(Path.Combine(downloadDir, "Chrome"),
                p => c.Report(p == null ? "Установка Chrome" : "Скачивание Chrome", p), c.Token).ConfigureAwait(false);
        });
        Refresh();
        if (ok)
        {
            log.Action($"Chrome установлен: {version}");
            dialogs.Info("Chrome установлен", $"Версия {version}.");
        }
    }
}
