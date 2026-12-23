using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.App.Services;
using Kalibr.Core.Analysis;
using Kalibr.Core.Changes;
using Kalibr.Core.Security;
using Kalibr.Core.Stability;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Model;
using Kalibr.Core.Operations;
using Kalibr.Platform.Hardware;
using Microsoft.Win32;

namespace Kalibr.App.ViewModels;

public sealed class RecommendationItem
{
    public RecommendationItem(Recommendation recommendation, IRelayCommand<RecommendationItem> act)
    {
        Recommendation = recommendation;
        ActCommand = act;
    }

    public Recommendation Recommendation { get; }

    public Severity Severity => Recommendation.Severity;

    public string Title => Recommendation.Title;

    public string Text => Recommendation.Text;

    public string? ActionText => Recommendation.Action == RecommendationAction.None ? null : Recommendation.ActionText;

    public IRelayCommand<RecommendationItem> ActCommand { get; }
}

/// <summary>Группа событий проверки стабильности.</summary>
public sealed class StabilityGroupItem
{
    public StabilityGroupItem(StabilityGroup group)
    {
        Group = group;
    }

    public StabilityGroup Group { get; }

    public Severity Severity => Group.Severity;

    public string Title => Group.Title;

    public string Conclusion => Group.Conclusion;

    public string? Meta => Group.Count == 0 && Group.Last == null
        ? null
        : string.Join(" · ", new[]
        {
            Group.Count > 1 || Group.Key != "mdsched" ? $"{Group.Count} {HardwareText.Plural(Group.Count, "раз", "раза", "раз")}" : null,
            Group.Last is DateTime last ? (Group.Key == "mdsched" ? "проверка " : "последний ") + last.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : null,
        }.Where(s => s != null));

    public IReadOnlyList<string> Details => Group.Details;

    public bool HasDetails => Group.Details.Count > 0;
}

/// <summary>Состояние диска.</summary>
public sealed class DiskItem
{
    public DiskItem(DiskVerdict verdict)
    {
        Verdict = verdict;
    }

    public DiskVerdict Verdict { get; }

    public Severity Severity => Verdict.Severity;

    public string Title => $"Диск {Verdict.Disk.Number} · {Verdict.Disk.Name}";

    public string Summary => Verdict.Summary;

    public string Facts => string.Join(" · ", Verdict.Facts);
}

/// <summary>Раздел «Анализ ПК». Анализ и проверка стабильности запускаются только по кнопке.</summary>
public sealed partial class AnalysisViewModel : PageViewModel
{
    private readonly HardwareCollector collector;
    private readonly AnalysisStore store;
    private readonly OperationRunner operations;
    private readonly IActionLog log;
    private readonly IDialogService dialogs;
    private readonly Func<Action<string>, CancellationToken, StabilityReport> checkStability;
    private readonly Action startMemoryTest;
    private HardwareSnapshot? snapshot;
    private StabilityReport? stability;
    private IReadOnlyList<Recommendation> recommendations = Array.Empty<Recommendation>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private bool hasResult;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string? analysisSubtitle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(ShowOverview))]
    private bool showStability;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private bool hasStability;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string? stabilitySubtitle;

    [ObservableProperty]
    private string? stabilityWarnings;

    [ObservableProperty]
    private bool noDisks;

    [ObservableProperty]
    private string? stabilityCaption;

    public AnalysisViewModel(HardwareCollector collector, AnalysisStore store, OperationRunner operations, IActionLog log, IDialogService dialogs,
        Func<Action<string>, CancellationToken, StabilityReport> checkStability, Action startMemoryTest,
        IDefenderFileExclusions defenderFiles, ChangeExecutor executor, bool elevated)
        : base("Анализ ПК")
    {
        this.collector = collector;
        this.store = store;
        this.operations = operations;
        this.log = log;
        this.dialogs = dialogs;
        this.checkStability = checkStability;
        this.startMemoryTest = startMemoryTest;
        this.defenderFiles = defenderFiles;
        this.executor = executor;
        CanEditExclusions = elevated;
        ActCommand = new RelayCommand<RecommendationItem>(Act);

        // Показываем результат прошлого анализа (сам анализ не запускается).
        HardwareSnapshot? last = store.Load();
        if (last != null)
        {
            Show(last);
        }
    }

    /// <summary>Переход в другой раздел по кнопке рекомендации.</summary>
    public event Action<string>? NavigateRequested;

    /// <summary>Новый результат анализа (для оптимизации).</summary>
    public event Action<HardwareSnapshot>? Analyzed;

    public HardwareSnapshot? Snapshot => snapshot;

    public ObservableCollection<AnalysisCard> Cards { get; } = new();

    public ObservableCollection<RecommendationItem> Recommendations { get; } = new();

    public ObservableCollection<StabilityGroupItem> StabilityGroups { get; } = new();

    public ObservableCollection<DiskItem> Disks { get; } = new();

    public bool ShowOverview
    {
        get => !ShowStability;
        set => ShowStability = !value;
    }

    public string? Subtitle => ShowStability ? StabilitySubtitle : AnalysisSubtitle;

    private IRelayCommand<RecommendationItem> ActCommand { get; }

    [RelayCommand]
    private async Task CheckStabilityAsync()
    {
        (bool ok, StabilityReport? report) = await operations.RunAsync("Проверка стабильности", ctx =>
            Task.FromResult(checkStability(s => ctx.Report(s), ctx.Token)));
        if (!ok || report == null)
        {
            return;
        }

        foreach (string warning in report.Warnings)
        {
            log.Error("Проверка стабильности: не удалось прочитать " + warning);
        }

        ShowStabilityReport(report);
        int problems = report.Groups.Count(g => g.Severity >= Severity.Desirable) + report.Disks.Count(d => d.Severity >= Severity.Desirable);
        log.Action(problems == 0 && report.Warnings.Count > 0
            ? "Проверка стабильности выполнена частично. Часть данных недоступна."
            : problems == 0
            ? $"Проверка стабильности: за {report.Days} дней серьёзных сбоев не найдено"
            : $"Проверка стабильности: {problems} {HardwareText.Plural(problems, "проблема", "проблемы", "проблем")}");
    }

    [RelayCommand]
    private void MemoryTest()
    {
        var items = new List<ConfirmItem>
        {
            new("Откроется «Проверка памяти Windows» — в ней выберите «Выполнить перезагрузку и проверку» или проверку при следующем включении"),
            new("Проверка идёт до загрузки Windows, обычно 10–30 минут", true),
            new("Результат появится здесь после следующей проверки стабильности"),
        };
        if (!dialogs.Confirm("Запустить проверку памяти Windows?", "Что произойдёт:", items, "Открыть проверку памяти",
                warning: "Перед перезагрузкой сохраните открытые файлы."))
        {
            return;
        }

        try
        {
            startMemoryTest();
            log.Action("Открыта «Проверка памяти Windows» (mdsched.exe)");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error("Не удалось запустить проверку памяти Windows", ex);
            dialogs.Error("Не удалось запустить", ErrorText.ForUser(ex));
        }
    }

    private void ShowStabilityReport(StabilityReport report)
    {
        stability = report;
        StabilityGroups.Clear();
        foreach (StabilityGroup g in report.Groups)
        {
            StabilityGroups.Add(new StabilityGroupItem(g));
        }

        Disks.Clear();
        foreach (DiskVerdict d in report.Disks)
        {
            Disks.Add(new DiskItem(d));
        }

        NoDisks = Disks.Count == 0;
        StabilityWarnings = report.Warnings.Count == 0 ? null : "Не удалось прочитать: " + string.Join("; ", report.Warnings);
        StabilitySubtitle = $"Проверка {report.CheckedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}";
        StabilityCaption = $"Системный журнал Windows за {report.Days} дней";
        HasStability = true;
        SaveReportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        (bool ok, HardwareSnapshot? result) = await operations.RunAsync("Анализ ПК", ctx =>
        {
            HardwareSnapshot s = collector.Collect(section => ctx.Report($"Анализ ПК: {section}"), ctx.Token);
            return Task.FromResult(s);
        });
        if (!ok || result == null)
        {
            return;
        }

        foreach (string warning in result.Warnings)
        {
            log.Error("Анализ ПК: не удалось прочитать " + warning);
        }

        try
        {
            store.Save(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("Не удалось сохранить результат анализа", ex);
        }

        Show(result);
        int important = recommendations.Count(r => r.Severity >= Severity.Desirable);
        log.Action(important == 0 && result.Warnings.Count > 0
            ? "Анализ ПК выполнен частично. Часть данных недоступна."
            : important == 0
            ? "Анализ ПК выполнен: серьёзных проблем не найдено"
            : $"Анализ ПК выполнен: {important} {HardwareText.Plural(important, "рекомендация", "рекомендации", "рекомендаций")}");
        Analyzed?.Invoke(result);
    }

    private bool CanSaveReport => HasResult || HasStability;

    [RelayCommand(CanExecute = nameof(CanSaveReport))]
    private void SaveReport()
    {
        if (snapshot == null && stability == null)
        {
            return;
        }

        DateTime taken = snapshot?.TakenAt ?? stability!.CheckedAt;
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить отчёт",
            FileName = $"Калибр — отчёт {taken.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture)}.txt",
            Filter = "Текстовый файл|*.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            string version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty;
            var text = new StringBuilder();
            if (snapshot != null)
            {
                text.Append(AnalysisCards.Report(snapshot, recommendations, version));
            }

            if (stability != null)
            {
                text.AppendLine().Append(StabilityText.Format(stability));
            }

            File.WriteAllText(dialog.FileName, text.ToString(), new UTF8Encoding(true));
            log.Action($"Отчёт сохранён: {dialog.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("Не удалось сохранить отчёт", ex);
            dialogs.Error("Отчёт не сохранён", ex.Message);
        }
    }

    partial void OnHasResultChanged(bool value) => SaveReportCommand.NotifyCanExecuteChanged();

    partial void OnHasStabilityChanged(bool value) => SaveReportCommand.NotifyCanExecuteChanged();

    private void Show(HardwareSnapshot s)
    {
        snapshot = s;
        recommendations = RecommendationEngine.Build(s, DateTime.Now);
        Cards.Clear();
        foreach (AnalysisCard card in AnalysisCards.Build(s))
        {
            Cards.Add(card);
        }

        Recommendations.Clear();
        foreach (Recommendation r in recommendations)
        {
            Recommendations.Add(new RecommendationItem(r, ActCommand));
        }

        AnalysisSubtitle = $"Анализ от {s.TakenAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}";
        HasResult = true;
    }

    private readonly IDefenderFileExclusions defenderFiles;
    private readonly ChangeExecutor executor;

    public bool CanEditExclusions { get; }

    [RelayCommand(CanExecute = nameof(CanEditExclusions))]
    private async Task ExcludeGameFileAsync()
    {
        var picker = new OpenFileDialog { Title = "Выберите файл Steam или игры", Filter = "Приложения (*.exe)|*.exe" };
        if (picker.ShowDialog() != true ||
            !dialogs.Confirm("Добавить файл в исключения Defender?", "Defender будет пропускать этот файл при проверке.",
                [new ConfirmItem(picker.FileName)], "Добавить файл", danger: true))
        {
            return;
        }

        string path = picker.FileName;
        (bool ok, string? message) = await operations.RunAsync("Исключение Defender", ctx =>
        {
            var change = new GameFileExclusion(defenderFiles, path);
            var result = executor.Execute(change, GameFileExclusion.KindName);
            string status = result.Outcome switch
            {
                ChangeOutcome.Applied => change.IsApplied() ? "Файл добавлен. Убрать исключение можно в разделе «Оптимизация» кнопкой «Откатить всё» или в настройках Defender."
                    : "Defender не подтвердил добавление файла. Проверьте политики Windows.",
                ChangeOutcome.AlreadyApplied => "Этот файл уже есть в списке.",
                _ => result.Message,
            };
            log.Action($"{change.Title} — {status}");
            return Task.FromResult(status);
        });
        if (ok && message != null)
        {
            dialogs.Info("Исключение Defender", message);
        }
    }

    private void Act(RecommendationItem? item)
    {
        switch (item?.Recommendation.Action)
        {
            case RecommendationAction.OpenDefender:
                Open(ShellLauncher.DefenderSettings);
                break;
            case RecommendationAction.OpenEncryption:
                if (snapshot?.Os.ProductName.Contains("Home", StringComparison.OrdinalIgnoreCase) == true ||
                    snapshot?.Os.ProductName.Contains("Домаш", StringComparison.OrdinalIgnoreCase) == true ||
                    !ShellLauncher.Open(Path.Combine(Environment.SystemDirectory, "control.exe"), "/name Microsoft.BitLockerDriveEncryption"))
                {
                    Open(ShellLauncher.DeviceEncryption);
                }
                break;
            case RecommendationAction.OpenCoreIsolation:
                Open(ShellLauncher.CoreIsolation);
                break;
            case RecommendationAction.OpenGraphicsSettings:
                Open(ShellLauncher.GraphicsSettings);
                break;
            case RecommendationAction.OpenDisplaySettings:
                Open(ShellLauncher.DisplaySettings);
                break;
            case RecommendationAction.GoToOptimization:
                NavigateRequested?.Invoke("optimization");
                break;
            case RecommendationAction.GoToDrivers:
                NavigateRequested?.Invoke("drivers");
                break;
        }
    }

    private void Open(string target)
    {
        if (!ShellLauncher.Open(target))
        {
            dialogs.Error("Не удалось открыть", "Windows не открыла нужную страницу. Откройте её вручную.");
        }
    }
}
