using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.App.Services;
using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Model;
using Kalibr.Core.Operations;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.State;
using Kalibr.Core.Tweaks;
using Kalibr.Platform.SystemImpl;

namespace Kalibr.App.ViewModels;

/// <summary>Строка списка настроек.</summary>
public sealed partial class TweakRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck))]
    [NotifyPropertyChangedFor(nameof(Details))]
    private TweakStatus status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    private string? reason;

    public TweakRow(Tweak tweak)
    {
        Tweak = tweak;
    }

    public Tweak Tweak { get; }

    public string Title => Tweak.Title;

    public bool CanCheck => Status is TweakStatus.NotApplied or TweakStatus.Applied;

    public string Details => Reason == null ? Tweak.Description : $"{Tweak.Description} {Reason.TrimEnd('.')}.";

    partial void OnStatusChanged(TweakStatus value)
    {
        if (!CanCheck)
        {
            IsChecked = false;
        }
    }
}

/// <summary>Раздел «Оптимизация».</summary>
public sealed partial class OptimizationViewModel : PageViewModel
{
    private const string RestorePointOwner = "restore-point";

    private readonly SystemApis apis;
    private readonly TweakRunner runner;
    private readonly RollbackJournal journal;
    private readonly AnalysisViewModel analysis;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly AppStateStore state;
    private readonly bool isElevated;
    private List<Tweak> broken = new();

    [ObservableProperty]
    private TweakRow? selectedRow;

    [ObservableProperty]
    private bool createRestorePoint;

    [ObservableProperty]
    private bool hasAnalysis;

    [ObservableProperty]
    private bool isEvaluated;

    [ObservableProperty]
    private bool hasUnverified;

    [ObservableProperty]
    private string? updateBanner;

    public OptimizationViewModel(SystemApis apis, TweakRunner runner, RollbackJournal journal, AnalysisViewModel analysis,
        OperationRunner operations, IDialogService dialogs, IActionLog log, AppStateStore state, bool isElevated)
        : base("Оптимизация")
    {
        this.apis = apis;
        this.runner = runner;
        this.journal = journal;
        this.analysis = analysis;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.state = state;
        this.isElevated = isElevated;
        foreach (Tweak tweak in TweakCatalog.All)
        {
            Rows.Add(new TweakRow(tweak));
        }

        HasAnalysis = analysis.Snapshot != null;
        analysis.Analyzed += _ =>
        {
            HasAnalysis = true;
            IsEvaluated = false;
        };
    }

    public event Action<string>? NavigateRequested;

    public ObservableCollection<TweakRow> Rows { get; } = new();

    public bool HasUpdateBanner => UpdateBanner != null;

    /// <summary>Встроенные приложения.</summary>
    public required AppsViewModel Apps { get; init; }

    /// <summary>Очистка системы.</summary>
    public required CleanupViewModel Cleanup { get; init; }

    /// <summary>Google Chrome.</summary>
    public required ChromeViewModel Chrome { get; init; }

    public override void OnShown()
    {
        if ((!IsEvaluated || !Apps.IsLoaded) && !operations.IsBusy)
        {
            _ = RefreshThenAppsAsync();
        }
    }

    private async Task RefreshThenAppsAsync()
    {
        if (!IsEvaluated)
        {
            await RefreshAsync();
        }
        if (!Apps.IsLoaded && !operations.IsBusy)
        {
            await Apps.LoadAsync();
        }
    }

    partial void OnUpdateBannerChanged(string? value) => OnPropertyChanged(nameof(HasUpdateBanner));

    private TweakContext Context() => apis.CreateContext(analysis.Snapshot);

    // Состояние

    [RelayCommand]
    private Task RefreshAsync() => EvaluateRowsAsync(Rows.ToList());

    [RelayCommand]
    private Task RetryChecksAsync() => EvaluateRowsAsync(Rows.Where(r => r.Status == TweakStatus.Unverified).ToList());

    private async Task EvaluateRowsAsync(List<TweakRow> rows)
    {
        IsEvaluated = false;
        TweakContext ctx = Context();
        var tweaks = rows.Select(r => r.Tweak).ToList();
        (bool ok, List<(TweakState State, bool Recommended)>? states) = await operations.RunAsync("Проверка состояния настроек", c =>
        {
            var list = new List<(TweakState, bool)>();
            for (int i = 0; i < tweaks.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"Проверка: {tweaks[i].Title}", 100.0 * i / tweaks.Count);
                TweakState s = runner.Evaluate(tweaks[i], ctx);
                bool recommended = s.Status == TweakStatus.NotApplied && SafeRecommended(tweaks[i], ctx);
                list.Add((s, recommended));
            }

            return Task.FromResult(list);
        });
        if (!ok || states == null)
        {
            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Status = states[i].State.Status;
            rows[i].Reason = states[i].State.Reason;
            rows[i].IsChecked = states[i].Recommended;
        }

        HasUnverified = Rows.Any(r => r.Status == TweakStatus.Unverified);
        IsEvaluated = true;
    }

    private static bool SafeRecommended(Tweak tweak, TweakContext ctx)
    {
        try
        {
            return tweak.IsRecommended(ctx);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    // Применение

    [RelayCommand]
    private async Task ApplyCheckedAsync()
    {
        List<TweakRow> selected = Rows.Where(r => r.IsChecked && r.CanCheck).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Ничего не отмечено", "Отметьте пункты, которые нужно применить.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора: без этого Windows не даст изменить настройки.");
            return;
        }

        var items = selected.Select(r => new ConfirmItem(r.Title)).ToList();
        if (CreateRestorePoint)
        {
            items.Insert(0, new ConfirmItem("Сначала — точка восстановления Windows"));
        }

        if (!dialogs.Confirm("Применить отмеченное?", "Будет сделано (всё можно откатить):", items, "Применить"))
        {
            return;
        }

        await ApplyAsync(selected.Select(r => r.Tweak).ToList(), CreateRestorePoint);
    }

    private async Task ApplyAsync(List<Tweak> tweaks, bool withRestorePoint)
    {
        List<Tweak> displayTweaks = tweaks.Where(t => t.Id is MonitorRefreshTweak.TweakId or NvidiaGpuScalingTweak.TweakId).ToList();
        List<Tweak> others = tweaks.Except(displayTweaks).ToList();
        TweakContext ctx = Context();

        (bool ok, List<TweakResult>? results) = await operations.RunAsync("Применение настроек", c =>
        {
            if (withRestorePoint)
            {
                c.Report("Создание точки восстановления");
                CreateRestorePointCore();
            }

            var list = new List<TweakResult>();
            for (int i = 0; i < others.Count; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                c.Report($"Применяю: {others[i].Title}", 100.0 * i / others.Count);
                list.Add(runner.Apply(others[i], ctx, c.Token));
            }

            return Task.FromResult(list);
        });

        results ??= new List<TweakResult>();
        if (ok)
        {
            foreach (Tweak displayTweak in displayTweaks)
            {
                TweakResult? result = await ApplyDisplayAsync(displayTweak, ctx);
                if (result != null)
                {
                    results.Add(result);
                }
            }
        }

        await RefreshAsync();
        if (results.Count == 0)
        {
            return;
        }

        dialogs.InfoList(results.All(r => r.Ok) ? "Готово" : "Не все настройки применены", "Результат", results.Select(Summary).ToList());
        await OfferRestartsAsync(results.Where(r => r.Ok && r.Changes.Any(c => c.Outcome == ChangeOutcome.Applied)).Select(r => r.Tweak).ToList());
    }

    /// <summary>Изменения вывода изображения с подтверждением и автовозвратом через 15 секунд.</summary>
    private async Task<TweakResult?> ApplyDisplayAsync(Tweak tweak, TweakContext ctx)
    {
        (bool ok, TweakResult? result) = await operations.RunAsync(tweak.Title, c => Task.FromResult(runner.Apply(tweak, ctx, c.Token)));
        if (!ok || result == null || result.Changes.All(c => c.Outcome != ChangeOutcome.Applied && !c.MayHaveChanged))
        {
            return result;
        }

        bool keep = result.Ok && dialogs.Countdown("Сохранить параметры изображения?", "Если изображение пропало или мерцает, через 15 секунд вернутся прежние параметры.", 15);
        if (!keep)
        {
            (bool restored, RestoreReport? report) = await operations.RunAsync("Возврат параметров изображения", c => Task.FromResult(runner.Restore(tweak, ctx)));
            if (!restored || report is not { Success: true })
            {
                dialogs.Error("Откат параметров изображения", "Не удалось вернуть часть настроек. Подробности записаны в журнале.");
                return null;
            }

            return new TweakResult(tweak, result.Changes.Where(c => c.Outcome == ChangeOutcome.Failed).ToArray(),
                new[] { "Исходные параметры изображения восстановлены" });
        }

        return result;
    }

    private static ConfirmItem Summary(TweakResult r)
    {
        int failed = r.Changes.Count(c => c.Outcome == ChangeOutcome.Failed);
        string text = r.Tweak.Title;
        if (r.Changes.Count > 0)
        {
            text += failed > 0 ? $" — ошибок: {failed}. " + r.Changes.First(c => c.Outcome == ChangeOutcome.Failed).Message
                : r.Changes.Any(c => c.Outcome == ChangeOutcome.Applied) ? " — применено" : " — без изменений";
        }
        if (r.Skipped > 0)
        {
            text += $" (пропущено защищённых Windows: {r.Skipped})";
        }

        if (r.Notes.Count > 0)
        {
            text += ". " + string.Join(" ", r.Notes);
        }

        return new ConfirmItem(text, failed > 0);
    }

    private async Task OfferRestartsAsync(IReadOnlyList<Tweak> tweaks)
    {
        if (tweaks.Any(t => t.AffectsExplorer) &&
            dialogs.Ask("Перезапустить проводник?", "Оформление Windows обновится сразу. Открытые окна проводника закроются, программы — нет.", "Перезапустить"))
        {
            await operations.RunAsync("Перезапуск проводника", _ => apis.Shell.RestartExplorer());
        }

        if (tweaks.Any(t => t.NeedsReboot) &&
            dialogs.Ask("Перезагрузить ПК?", "Часть настроек вступит в силу после перезагрузки. Сохраните открытые файлы.", "Перезагрузить"))
        {
            log.Action("Перезагрузка ПК по запросу пользователя");
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        }
    }

    // Предпросмотр

    [RelayCommand]
    private async Task PreviewCheckedAsync()
    {
        List<Tweak> selected = Rows.Where(r => r.IsChecked && r.CanCheck).Select(r => r.Tweak).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Ничего не отмечено", "Отметьте пункты, чтобы посмотреть, что изменится.");
            return;
        }

        TweakContext ctx = Context();
        (bool ok, List<ChangeResult>? results) = await operations.RunAsync("Что изменится", c =>
        {
            var list = new List<ChangeResult>();
            foreach (Tweak tweak in selected)
            {
                list.AddRange(runner.Preview(tweak, ctx, c.Token));
            }

            return Task.FromResult(list);
        });
        if (!ok || results == null)
        {
            return;
        }

        var issues = results.Where(r => r.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped)
            .Select(r => new ConfirmItem($"{r.Change.Title} — {r.Message}", r.Outcome == ChangeOutcome.Failed)).ToList();
        var items = results.Where(r => r.Outcome == ChangeOutcome.Planned)
            .Select(r => new ConfirmItem($"{r.Change.Title}: {r.Current} → {r.Target}")).ToList();
        string message = issues.Count > 0
            ? $"Планируется изменений: {items.Count}. Недоступно или не удалось проверить: {issues.Count}. Изменения пока не внесены."
            : items.Count > 0 ? $"Планируется изменений: {items.Count}. Изменения пока не внесены."
            : results.Count == 0 ? "Нет доступных параметров." : "Всё уже настроено.";
        dialogs.InfoList("Что изменится", message, issues.Concat(items).ToList());
    }

    // Откат

    [RelayCommand]
    private async Task RollbackSelectedAsync()
    {
        if (!EnsureElevated())
        {
            return;
        }
        if (SelectedRow is not { } row)
        {
            dialogs.Info("Выберите строку", "Выберите в списке настройку, которую нужно откатить.");
            return;
        }

        var confirmed = journal.ForOwner(row.Tweak.Id);
        var plan = confirmed.Where(e => e.Owners.Count == 1).Reverse().ToList();
        if (confirmed.Count == 0)
        {
            dialogs.Info("Нечего откатывать", "Программа не меняла этот пункт — исходные значения не изменены.");
            return;
        }

        var items = plan.Take(40).Select(e => new ConfirmItem(e.Title)).ToList();
        if (plan.Count > 40)
        {
            items.Add(new ConfirmItem($"и ещё {plan.Count - 40}"));
        }

        if (confirmed.Count > plan.Count)
        {
            items.Add(new ConfirmItem($"Сохранятся для других настроек: {confirmed.Count - plan.Count}."));
        }
        if (!dialogs.Confirm($"Откатить «{row.Title}»?", "План отката", items, "Откатить"))
        {
            return;
        }

        TweakContext ctx = Context();
        (bool ok, RestoreReport? report) = await operations.RunAsync("Откат настройки", c => Task.FromResult(runner.Restore(row.Tweak, ctx, confirmed)));
        await RefreshAsync();
        if (ok && report != null)
        {
            ShowRestoreReport(report);
            if (report.Restored > 0)
            {
                await OfferRestartsAsync(new[] { row.Tweak });
            }
        }
    }

    [RelayCommand]
    private async Task RollbackAllAsync()
    {
        if (!EnsureElevated())
        {
            return;
        }
        var confirmed = journal.Snapshot();
        if (confirmed.Count == 0)
        {
            dialogs.Info("Нечего откатывать", "Программа ещё ничего не меняла.");
            return;
        }

        var owners = confirmed.SelectMany(e => e.Owners).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Tweak> changed = TweakCatalog.All.Where(t => owners.Contains(t.Id)).ToList();
        var items = changed.Select(t => new ConfirmItem(t.Title)).ToList();
        var known = changed.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        items.AddRange(confirmed.Where(e => !e.Owners.Any(known.Contains))
            .Select(e => new ConfirmItem(string.IsNullOrWhiteSpace(e.Title) ? e.Target : e.Title)));

        if (!dialogs.Confirm("Откатить все изменения?", "Будут возвращены исходные значения:", items, "Откатить всё"))
        {
            return;
        }

        TweakContext ctx = Context();
        (bool ok, RestoreReport? report) = await operations.RunAsync("Откат всех изменений", c => Task.FromResult(runner.RestoreAll(changed, ctx, confirmed)));
        await RefreshAsync();
        if (ok && report != null)
        {
            ShowRestoreReport(report);
            if (report.Success && report.Restored > 0)
            {
                await OfferRestartsAsync(changed);
            }
        }
    }

    private void ShowRestoreReport(RestoreReport report)
    {
        if (report.Success)
        {
            dialogs.Info("Откат выполнен", $"Возвращено параметров: {report.Restored}.");
            return;
        }

        dialogs.InfoList("Откат выполнен не полностью", $"Возвращено: {report.Restored}. Не удалось вернуть — записи остались в журнале отката, можно повторить позже:",
            report.Failures.Select(f => new ConfirmItem($"{f.Entry.Title}: {f.Message}", true)).ToList());
    }

    // Точка восстановления

    [RelayCommand]
    private async Task CreateRestorePointNowAsync()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        (bool ok, string? message) = await operations.RunAsync("Создание точки восстановления", c => Task.FromResult(CreateRestorePointCore()));
        if (ok && message != null)
        {
            dialogs.Info("Точка восстановления", message);
        }
    }

    /// <summary>
    /// Windows по умолчанию не создаёт точки чаще раза в сутки — ограничение снимается через журнал отката
    /// (SystemRestorePointCreationFrequency = 0), его можно вернуть «Откатить всё».
    /// </summary>
    private string CreateRestorePointCore()
    {
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        var frequency = executor.Execute(new RegistryValueChange(apis.Registry, @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore",
            "SystemRestorePointCreationFrequency", RegValue.Dword(0), "Частота точек восстановления без ограничения"), RestorePointOwner);
        if (frequency.Outcome is not (ChangeOutcome.Applied or ChangeOutcome.AlreadyApplied))
        {
            throw new InvalidOperationException("Не удалось подготовить точку восстановления. " + frequency.Message);
        }
        (bool created, string message) = RestorePoints.Create("Калибр: перед изменениями");
        if (created)
        {
            log.Action(message);
        }
        else
        {
            throw new InvalidOperationException(message);
        }

        return message;
    }

    // Проверка после обновлений Windows

    /// <summary>Сборка Windows изменилась: анализ, проверка применённых настроек, предложение применить заново.</summary>
    public async Task CheckAfterUpdateAsync()
    {
        log.Service($"Сборка Windows изменилась: {state.Current.LastBuild} → {apis.BuildText}");
        var previous = analysis.Snapshot;
        await analysis.AnalyzeCommand.ExecuteAsync(null);
        if (analysis.Snapshot == null || ReferenceEquals(previous, analysis.Snapshot))
        {
            log.Error("Проверка после обновления отложена. Свежий анализ ПК не получен.");
            return;
        }
        await RefreshAsync();
        if (!IsEvaluated)
        {
            log.Error("Проверка после обновления не завершена. Она повторится при следующем запуске.");
            return;
        }
        var previousRows = Rows.Where(r => state.Current.AppliedTweaks.Contains(r.Tweak.Id)).ToList();
        broken = previousRows.Where(r => r.Status == TweakStatus.NotApplied).Select(r => r.Tweak).ToList();
        bool incomplete = previousRows.Any(r => r.Status == TweakStatus.Unverified);
        if (incomplete)
        {
            log.Error("Часть настроек после обновления Windows проверить не удалось. Проверка повторится при следующем запуске.");
        }
        else
        {
            state.Update(s => s.LastBuild = apis.BuildText);
        }
        if (broken.Count == 0)
        {
            if (!incomplete)
            {
                log.Action(previousRows.Any(r => r.Status == TweakStatus.Unsupported)
                    ? "После обновления Windows часть прежних настроек недоступна. Остальные настройки сохранились."
                    : "Проверка после обновления Windows: все применённые настройки на месте");
            }
            return;
        }

        UpdateBanner = "После обновления Windows сбились настройки: " + string.Join(", ", broken.Select(t => $"«{t.Title}»")) + ".";
        log.Action(UpdateBanner);
    }

    [RelayCommand]
    private async Task ReapplyBrokenAsync()
    {
        if (broken.Count == 0 || !EnsureElevated())
        {
            return;
        }

        if (!dialogs.Confirm("Применить заново?", "Будут применены:", broken.Select(t => new ConfirmItem(t.Title)).ToList(), "Применить"))
        {
            return;
        }

        await ApplyAsync(broken, withRestorePoint: false);
        broken = broken.Where(t => Rows.Any(r => r.Tweak == t && r.Status != TweakStatus.Applied)).ToList();
        UpdateBanner = broken.Count == 0 ? null : "Осталось проверить: " + string.Join(", ", broken.Select(t => t.Title));
    }

    private bool EnsureElevated()
    {
        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
        }
        return isElevated;
    }

    [RelayCommand]
    private void GoToAnalysis() => NavigateRequested?.Invoke("analysis");

    [RelayCommand]
    private void OpenWindowsUpdate()
    {
        if (!ShellLauncher.Open(ShellLauncher.WindowsUpdate))
        {
            dialogs.Error("Центр обновления Windows", "Не удалось открыть параметры Windows.");
        }
    }

    [RelayCommand]
    private void OpenCoreIsolation()
    {
        if (!ShellLauncher.Open(ShellLauncher.CoreIsolation))
        {
            dialogs.Error("Не удалось открыть", "Откройте «Безопасность Windows» → «Безопасность устройства» → «Изоляция ядра» вручную.");
        }
    }
}
