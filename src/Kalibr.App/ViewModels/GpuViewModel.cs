using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.Core.Changes;
using Kalibr.Core.Gpu;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;

namespace Kalibr.App.ViewModels;

/// <summary>Плитка мониторинга с графиком истории.</summary>
public sealed partial class GpuTile : ObservableObject
{
    public const int HistoryLength = 120;

    [ObservableProperty]
    private string value = "—";

    [ObservableProperty]
    private string? details;

    [ObservableProperty]
    private TempLevel level;

    [ObservableProperty]
    private bool isVisible;

    [ObservableProperty]
    private IReadOnlyList<double?>? points;

    [ObservableProperty]
    private double maximum;

    public GpuTile(string title, string unit, double maximum = double.NaN)
    {
        Title = title;
        Unit = unit;
        this.maximum = maximum;
    }

    public string Title { get; }

    public string Unit { get; }

    public SampleHistory History { get; } = new(HistoryLength);

    public void Push(double? reading, string? text = null, double? chartValue = null)
    {
        History.Add(chartValue ?? reading);
        if (reading is double r)
        {
            IsVisible = true;
            Value = text ?? r.ToString("0", CultureInfo.InvariantCulture);
        }
        else if (IsVisible)
        {
            Value = "—";
        }

        Points = History.Values();
    }
}

/// <summary>Мониторинг GPU и управление частотами и вентиляторами NVIDIA.</summary>
public sealed partial class GpuViewModel : PageViewModel
{
    private readonly GpuService service;
    private readonly Func<GpuDescriptor?> detect;
    private readonly Func<GpuDescriptor, IGpuMonitor?> openMonitor;
    private readonly Action<GpuVendor> openVendorPanel;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly DispatcherTimer timer;
    private readonly ErrorSeries errors = new();
    private readonly bool isElevated;
    private GpuDescriptor? gpu;
    private IGpuMonitor? monitor;
    private GpuControlInfo? info;
    private bool loaded;
    private bool shown;
    private bool polling;

    [ObservableProperty]
    private string? subtitle;

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    private bool hasGpu;

    [ObservableProperty]
    private string? emptyText;

    [ObservableProperty]
    private string? pollError;

    [ObservableProperty]
    private string? notice;

    [ObservableProperty]
    private bool hasControl;

    [ObservableProperty]
    private bool showVendorPanel;

    [ObservableProperty]
    private bool showPower;

    [ObservableProperty]
    private double powerMin;

    [ObservableProperty]
    private double powerMax;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PowerText))]
    private double powerLimit;

    [ObservableProperty]
    private bool showExtended;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffsetsEnabled), nameof(CoreRangeText), nameof(MemoryRangeText), nameof(ShowMemoryOffset), nameof(OffsetsHint))]
    private bool extended;

    [ObservableProperty]
    private string coreText = "0";

    [ObservableProperty]
    private string memoryText = "0";

    [ObservableProperty]
    private bool showFans;

    [ObservableProperty]
    private int fanMin;

    [ObservableProperty]
    private int fanMax = 100;

    [ObservableProperty]
    private bool fanManual;

    [ObservableProperty]
    private int fanPercent = 60;

    [ObservableProperty]
    private bool applyAtLogon;

    [ObservableProperty]
    private string? logonWarning;

    [ObservableProperty]
    private int tileColumns = 4;

    public GpuViewModel(GpuService service, Func<GpuDescriptor?> detect, Func<GpuDescriptor, IGpuMonitor?> openMonitor, Action<GpuVendor> openVendorPanel,
        OperationRunner operations, IDialogService dialogs, IActionLog log, Dispatcher dispatcher, bool isElevated)
        : base("Видеокарта")
    {
        this.service = service;
        this.detect = detect;
        this.openMonitor = openMonitor;
        this.openVendorPanel = openVendorPanel;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.isElevated = isElevated;
        timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnTick, dispatcher);
        timer.Stop();
    }

    public GpuTile Temperature { get; } = new("Температура", "°C", 100);

    public GpuTile Load { get; } = new("Нагрузка", "%", 100);

    public GpuTile CoreClock { get; } = new("Частота ядра", "МГц");

    public GpuTile MemoryClock { get; } = new("Частота памяти", "МГц");

    public GpuTile Power { get; } = new("Мощность", "Вт");

    public GpuTile Fan { get; } = new("Вентиляторы", "%", 100);

    public GpuTile Vram { get; } = new("Видеопамять", "МБ");

    public IReadOnlyList<GpuTile> Tiles => new[] { Temperature, Load, CoreClock, MemoryClock, Power, Fan, Vram };

    /// <summary>Плитки, для которых есть показания (у GTX 1050 Ti, например, нет датчика мощности).</summary>
    public ObservableCollection<GpuTile> VisibleTiles { get; } = new();

    public string PowerText => $"{PowerLimit:0} Вт";

    public bool OffsetsEnabled => info != null && (Extended ? info.HasPstates : info.HasNvmlOffsets);

    public bool ShowMemoryOffset => MemoryRange != null;

    public string CoreRangeText => RangeText(CoreRange);

    public string MemoryRangeText => RangeText(MemoryRange);

    public string? OffsetsHint => info != null && !info.HasNvmlOffsets && !Extended
        ? (info.HasPstates ? "Эта видеокарта меняет частоты только в расширенном разгоне" : "Драйвер не разрешает менять частоты этой видеокарты")
        : null;

    /// <summary>Ручные обороты сейчас действуют — мониторинг идёт и на других вкладках.</summary>
    public bool FansManualActive => service.Gpu.IsAvailable && service.Gpu.ManualFanPercent != null;

    private OffsetRange? CoreRange => info == null ? null : Extended ? info.Pstates?.Core : info.NvmlCore;

    private OffsetRange? MemoryRange => info == null ? null : Extended ? info.Pstates?.Memory : info.NvmlMemory;

    public override async void OnShown()
    {
        shown = true;
        if (!loaded)
        {
            loaded = true;
            await LoadAsync();
        }

        if (monitor != null)
        {
            timer.Start();
        }
    }

    public override void OnHidden()
    {
        shown = false;
        if (!FansManualActive)
        {
            timer.Stop();
        }
    }

    /// <summary>Закрытие программы: ручные обороты возвращаются в автоматический режим.</summary>
    public void OnExit()
    {
        timer.Stop();
        if (FansManualActive)
        {
            try
            {
                service.ReturnFansToAuto("программа закрыта");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Error("Не удалось вернуть вентиляторы в автоматический режим", ex);
            }
        }

        monitor?.Dispose();
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            (GpuDescriptor? found, IGpuMonitor? m, GpuControlInfo? i) = await Task.Run<(GpuDescriptor?, IGpuMonitor?, GpuControlInfo?)>(() =>
            {
                GpuDescriptor? d = detect();
                if (d == null)
                {
                    return (null, null, null);
                }

                IGpuMonitor? mon = openMonitor(d);
                GpuControlInfo? ci = d.Vendor == GpuVendor.Nvidia && service.Gpu.IsAvailable ? service.Gpu.ReadInfo() : null;
                return (d, mon, ci);
            });

            gpu = found;
            monitor = m;
            info = i;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error("Видеокарта: не удалось получить данные", ex);
        }
        finally
        {
            IsLoading = false;
        }

        if (gpu == null)
        {
            EmptyText = "Видеокарта не найдена";
            return;
        }

        HasGpu = true;
        Subtitle = gpu.Name;
        if (monitor == null)
        {
            PollError = gpu.Vendor == GpuVendor.Nvidia ? "NVML недоступна: показания не читаются" : "Счётчики Windows для этой видеокарты недоступны";
            log.Service("Мониторинг GPU: " + PollError);
        }
        else
        {
            log.Service($"Мониторинг GPU: {gpu.Name}, источник — {monitor.Source}");
        }

        ShowVendorPanel = gpu.Vendor is GpuVendor.Amd or GpuVendor.Intel;
        if (gpu.Vendor == GpuVendor.Nvidia && !service.Gpu.IsAvailable)
        {
            log.Service("NVAPI/NVML недоступны: управление видеокартой отключено");
        }

        ApplyInfo(useSaved: true);
    }

    private void ApplyInfo(bool useSaved)
    {
        if (info == null)
        {
            HasControl = false;
            return;
        }

        HasControl = true;
        ShowPower = info.Power is { IsFixed: false };
        ShowExtended = info.HasPstates;
        ShowFans = info.Fans != null;
        if (info.Power is PowerLimitInfo p)
        {
            PowerMin = p.MinW;
            PowerMax = p.MaxW;
        }

        if (info.Fans is FanInfo f)
        {
            FanMin = f.MinPercent;
            FanMax = f.MaxPercent;
        }

        GpuOcValues? saved = useSaved ? service.Saved : null;
        bool hasSaved = saved != null && (saved.CoreOffset != 0 || saved.MemoryOffset != 0 || saved.PowerLimitW != null || saved.Extended || saved.ApplyAtLogon);
        if (hasSaved)
        {
            Extended = saved!.Extended && info.HasPstates;
            CoreText = saved.CoreOffset.ToString(CultureInfo.InvariantCulture);
            MemoryText = saved.MemoryOffset.ToString(CultureInfo.InvariantCulture);
            PowerLimit = saved.PowerLimitW ?? info.Power?.CurrentW ?? 0;
            FanPercent = Math.Clamp(saved.FanPercent, FanMin, FanMax);
        }
        else
        {
            // Нет сохранённых значений — показываются текущие значения драйвера.
            bool pstatesOnly = !info.HasNvmlOffsets && info.HasPstates;
            Extended = pstatesOnly && (info.Pstates!.CoreOffset != 0 || info.Pstates.MemoryOffset != 0);
            (int core, int memory) = Extended
                ? (info.Pstates!.CoreOffset, info.Pstates.MemoryOffset)
                : (info.NvmlCoreOffset, info.NvmlMemoryOffset);
            CoreText = core.ToString(CultureInfo.InvariantCulture);
            MemoryText = memory.ToString(CultureInfo.InvariantCulture);
            PowerLimit = info.Power?.CurrentW ?? 0;
            FanPercent = Math.Clamp(60, FanMin, FanMax);
        }

        FanManual = service.Gpu.ManualFanPercent != null;
        if (service.Gpu.ManualFanPercent is int manual)
        {
            FanPercent = manual;
        }

        try
        {
            LogonTaskStatus status = service.LogonStatus;
            ApplyAtLogon = status == LogonTaskStatus.Ready && service.Saved.ApplyAtLogon;
            LogonWarning = status switch
            {
                LogonTaskStatus.Different => "У задачи «Kalibr GPU» другая команда запуска. Проверьте путь к программе в Планировщике заданий. Новые значения будут действовать только в этом сеансе.",
                LogonTaskStatus.Disabled => "Задача «Kalibr GPU» отключена в Планировщике заданий.",
                LogonTaskStatus.Missing when service.Saved.ApplyAtLogon => "Задача «Kalibr GPU» отсутствует. Для автозапуска отметьте пункт и примените настройки.",
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ApplyAtLogon = false;
            LogonWarning = "Не удалось проверить автозапуск. Подробности в журнале.";
            log.Error(LogonWarning, ex);
        }
        OnPropertyChanged(nameof(OffsetsEnabled));
        OnPropertyChanged(nameof(CoreRangeText));
        OnPropertyChanged(nameof(MemoryRangeText));
        OnPropertyChanged(nameof(ShowMemoryOffset));
        OnPropertyChanged(nameof(OffsetsHint));
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (polling || monitor == null)
        {
            return;
        }

        polling = true;
        try
        {
            IGpuMonitor m = monitor;
            GpuSample sample = await Task.Run(m.Read);
            if (errors.Succeed())
            {
                log.Service("Мониторинг GPU: опрос восстановлен");
            }

            PollError = null;
            Show(sample);
            await GuardFansAsync(sample.TemperatureC);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (errors.Fail())
            {
                log.Service("Мониторинг GPU: ошибка опроса — " + ErrorText.ForUser(ex));
            }

            PollError = "Показания не читаются: " + ErrorText.ForUser(ex);
            await GuardFansAsync(null);
        }
        finally
        {
            polling = false;
        }

        if (!shown && !FansManualActive)
        {
            timer.Stop();
        }
    }

    private void Show(GpuSample s)
    {
        Temperature.Push(s.TemperatureC);
        Temperature.Level = GpuRules.Level(s.TemperatureC);
        Load.Push(s.LoadPercent);
        CoreClock.Push(s.CoreMHz);
        MemoryClock.Push(s.MemoryMHz);
        Power.Push(s.PowerW, s.PowerW?.ToString("0", CultureInfo.InvariantCulture));
        Fan.Push(s.FanPercent);
        double? vramPercent = s.VramUsedMb is double used && s.VramTotalMb is > 0 ? used / s.VramTotalMb * 100 : null;
        Vram.Maximum = 100;
        Vram.Push(s.VramUsedMb, s.VramUsedMb?.ToString("0", CultureInfo.InvariantCulture), vramPercent);
        Vram.Details = s.VramTotalMb is double total ? $"из {total:0} МБ" : null;

        var visible = Tiles.Where(t => t.IsVisible).ToList();
        if (!visible.SequenceEqual(VisibleTiles))
        {
            VisibleTiles.Clear();
            foreach (GpuTile t in visible)
            {
                VisibleTiles.Add(t);
            }

            // Ровные ряды: 6 плиток — 3 колонки, 7 — 4, 2 (AMD/Intel) — 2.
            TileColumns = visible.Count is 7 or 8 ? 4 : visible.Count <= 2 ? Math.Max(1, visible.Count) : 3;
        }
    }

    /// <summary>Защита: при 85 °C и выше (или если датчик перестал отвечать) ручные обороты возвращаются в автоматический режим.</summary>
    private async Task GuardFansAsync(double? temperature)
    {
        if (!GpuRules.MustReturnFansToAuto(FansManualActive, temperature))
        {
            return;
        }

        string reason = temperature is double t && double.IsFinite(t) ? $"температура {t:0} °C" : "датчик температуры не отвечает";
        try
        {
            await Task.Run(() => service.ReturnFansToAuto(reason));
            FanManual = false;
            Notice = $"Вентиляторы возвращены в автоматический режим: {reason}.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notice = "Не удалось вернуть автоматические обороты. Проверьте охлаждение видеокарты.";
            log.Error("Не удалось вернуть вентиляторы в автоматический режим", ex);
        }
    }

    [RelayCommand]
    private void OpenPanel()
    {
        if (gpu != null)
        {
            try
            {
                openVendorPanel(gpu.Vendor);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                dialogs.Error("Не удалось открыть панель", ErrorText.ForUser(ex));
            }
        }
    }

    [RelayCommand]
    private void Recommended()
    {
        if (info == null || gpu == null)
        {
            return;
        }

        GpuOcValues rec = GpuRules.Recommended(GpuCatalog.Classify(gpu.Name), gpu.IsLaptop, info, Collect() ?? service.Saved);
        Extended = rec.Extended;
        CoreText = rec.CoreOffset.ToString(CultureInfo.InvariantCulture);
        MemoryText = rec.MemoryOffset.ToString(CultureInfo.InvariantCulture);
        if (rec.PowerLimitW is double w)
        {
            PowerLimit = w;
        }

        Notice = "Рекомендованные значения подставлены. Чтобы они заработали, нажмите «Применить».";
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (info == null || !EnsureElevated())
        {
            return;
        }

        GpuOcValues? values = Collect();
        if (values == null)
        {
            return;
        }

        IReadOnlyList<string> invalid = GpuRules.Validate(values, info);
        if (invalid.Count > 0)
        {
            dialogs.Error("Проверьте значения", string.Join("\n", invalid));
            return;
        }

        bool includeFans = info.Fans != null;
        (bool ok, IReadOnlyList<ChangeResult>? preview) = await operations.RunAsync("Проверка изменений", _ => Task.FromResult(service.Preview(values, includeFans)));
        if (!ok || preview == null)
        {
            return;
        }

        var issues = preview.Where(r => r.Outcome is ChangeOutcome.Failed or ChangeOutcome.Skipped)
            .Select(r => new ConfirmItem($"{r.Change.Title} — {r.Message}", true)).ToList();
        if (issues.Count > 0)
        {
            dialogs.InfoList("Не удалось проверить настройки", "Изменения не внесены.", issues);
            return;
        }
        var items = preview
            .Where(r => r.Outcome == ChangeOutcome.Planned)
            .Select(r => new ConfirmItem($"{r.Change.Title}: {r.Current} → {r.Target}"))
            .ToList();
        bool removeTask = !values.ApplyAtLogon && service.CanRemoveLogonTask;
        if (removeTask)
        {
            items.Add(new ConfirmItem("Удалить задачу применения настроек при входе в Windows"));
        }
        else if (values.ApplyAtLogon != service.Saved.ApplyAtLogon && service.LogonStatus == LogonTaskStatus.Ready)
        {
            items.Add(new ConfirmItem(values.ApplyAtLogon ? "Включить применение настроек при входе в Windows" : "Выключить применение настроек при входе в Windows"));
        }
        else if (values.ApplyAtLogon && values != service.Saved)
        {
            items.Add(new ConfirmItem("Обновить сохранённые значения для входа в Windows"));
        }

        if (items.Count == 0)
        {
            dialogs.Info("Менять нечего", "Видеокарта уже работает с этими значениями.");
            return;
        }

        string warning = "При зависаниях, вылетах игр или артефактах на экране нажмите «Сбросить по умолчанию».";
        if (values.Extended)
        {
            warning += " Расширенный разгон использует недокументированную функцию драйвера, как MSI Afterburner.";
        }

        if (values.FanManual)
        {
            warning += " При 85 °C, потере показаний температуры или закрытии программы вентиляторы вернутся в автоматический режим.";
        }

        if (!dialogs.Confirm("Применить настройки видеокарты?", "Будет изменено:", items, "Применить", warning: warning))
        {
            return;
        }

        (bool done, IReadOnlyList<GpuReportLine>? report) = await operations.RunAsync("Применение настроек видеокарты", c => Task.FromResult(service.Apply(values, includeFans, c.Token)));
        await AfterChangeAsync(done, report, "Настройки видеокарты");
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (info == null || !EnsureElevated())
        {
            return;
        }

        var items = new List<ConfirmItem>();
        if (info.Power is { IsFixed: false } p)
        {
            items.Add(new ConfirmItem($"Лимит мощности: {p.DefaultW:0} Вт"));
        }

        if (info.HasNvmlOffsets || info.HasPstates)
        {
            items.Add(new ConfirmItem("Смещения частот ядра и памяти: 0 МГц"));
        }

        if (info.Fans != null)
        {
            items.Add(new ConfirmItem("Вентиляторы: автоматический режим"));
        }

        if (service.CanRemoveLogonTask)
        {
            items.Add(new ConfirmItem("Удалить задачу применения настроек при входе в Windows"));
        }

        if (!dialogs.Confirm("Сбросить настройки видеокарты?", "Значения драйвера по умолчанию:", items, "Сбросить"))
        {
            return;
        }

        (bool done, IReadOnlyList<GpuReportLine>? report) = await operations.RunAsync("Сброс настроек видеокарты", c => Task.FromResult(service.Reset(c.Token)));
        await AfterChangeAsync(done, report, "Сброс настроек видеокарты");
    }

    private async Task AfterChangeAsync(bool done, IReadOnlyList<GpuReportLine>? report, string heading)
    {
        if (done && report != null)
        {
            bool allOk = report.All(l => l.Ok);
            dialogs.InfoList(allOk ? heading + ": готово" : heading + ": не всё получилось", null,
                report.Select(l => new ConfirmItem($"{l.Title}: {l.Text}", !l.Ok)).ToList());
            Notice = null;
        }

        info = await Task.Run(service.Gpu.ReadInfo);
        ApplyInfo(useSaved: done && report != null && report.All(l => l.Ok));
        if (FansManualActive)
        {
            timer.Start();
        }
    }

    /// <summary>Значения из полей или null (ошибка уже показана).</summary>
    private GpuOcValues? Collect()
    {
        if (!int.TryParse(CoreText.Trim().TrimStart('+'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int core) ||
            !int.TryParse(MemoryText.Trim().TrimStart('+'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int memory))
        {
            dialogs.Error("Проверьте значения", "Смещения частот — целые числа в МГц, например 75 или -50.");
            return null;
        }

        if (!OffsetsEnabled)
        {
            core = 0;
            memory = 0;
        }

        if (!ShowMemoryOffset)
        {
            memory = 0;
        }

        return new GpuOcValues
        {
            PowerLimitW = ShowPower ? Math.Round(PowerLimit) : null,
            CoreOffset = core,
            MemoryOffset = memory,
            Extended = Extended && ShowExtended,
            FanManual = FanManual && ShowFans,
            FanPercent = FanPercent,
            ApplyAtLogon = ApplyAtLogon,
        };
    }

    private bool EnsureElevated()
    {
        if (isElevated)
        {
            return true;
        }

        dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
        return false;
    }

    private static string RangeText(OffsetRange? r) => r == null ? string.Empty : $"от {Signed(r.Min)} до {Signed(r.Max)} МГц";

    private static string Signed(int v) => v > 0 ? "+" + v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture).Replace('-', '−');
}
