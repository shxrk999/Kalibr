using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.App.Services;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
using Kalibr.Core.Security;
using Kalibr.Core.Tweaks;
using Kalibr.Platform.Drivers;
using Kalibr.Platform.Security;
using Kalibr.Platform.SystemImpl;
using Microsoft.Win32;

namespace Kalibr.App.ViewModels;

public sealed partial class WuRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked = true;

    public WuRow(WuDriver driver)
    {
        Driver = driver;
    }

    public WuDriver Driver { get; }
}

/// <summary>Поиск драйверов. Загрузка и установка требуют подтверждения.</summary>
public sealed partial class DriversViewModel : PageViewModel
{
    private readonly AnalysisViewModel analysis;
    private readonly OperationRunner operations;
    private readonly IDialogService dialogs;
    private readonly IActionLog log;
    private readonly SystemApis apis;
    private readonly TweakRunner tweaks;
    private readonly string downloadDir;
    private readonly bool isElevated;
    private readonly NvidiaDriverService nvidia = new();
    private readonly WindowsUpdateDrivers windowsUpdate = new();
    private NvRelease? availableRelease;
    private NicInfo? nic;

    [ObservableProperty]
    private string gpuName = "Нет данных";

    [ObservableProperty]
    private string gpuDriver = string.Empty;

    [ObservableProperty]
    private string networkText = string.Empty;

    [ObservableProperty]
    private string? gpuCheckText;

    [ObservableProperty]
    private bool isNvidia;

    [ObservableProperty]
    private bool canInstallNvidia;

    [ObservableProperty]
    private bool cleanInstall;

    [ObservableProperty]
    private bool silentInstall;

    [ObservableProperty]
    private string? gpuVendorSite;

    [ObservableProperty]
    private bool wuSearched;

    [ObservableProperty]
    private string nicText = "Нет данных";

    [ObservableProperty]
    private string? nicSiteTitle;

    [ObservableProperty]
    private string boardText = "Нет данных";

    [ObservableProperty]
    private string? boardNote;

    [ObservableProperty]
    private string? boardButton;

    [ObservableProperty]
    private bool hasAnalysis;

    [ObservableProperty]
    private bool devicesLoaded;

    public DriversViewModel(AnalysisViewModel analysis, OperationRunner operations, IDialogService dialogs, IActionLog log, SystemApis apis, TweakRunner tweaks,
        string downloadDir, bool isElevated)
        : base("Драйверы")
    {
        this.analysis = analysis;
        this.operations = operations;
        this.dialogs = dialogs;
        this.log = log;
        this.apis = apis;
        this.tweaks = tweaks;
        this.downloadDir = downloadDir;
        this.isElevated = isElevated;
        analysis.Analyzed += _ => FillFromSnapshot();
        FillFromSnapshot();
    }

    public event Action<string>? NavigateRequested;

    public ObservableCollection<WuRow> WuRows { get; } = new();

    public ObservableCollection<DeviceRow> Devices { get; } = new();

    public IReadOnlyList<VendorSite> OfficialSites => VendorSites.Official;

    public bool HasWuRows => WuRows.Count > 0;

    private HardwareSnapshot? Snapshot => analysis.Snapshot;

    public override void OnShown()
    {
        if (!DevicesLoaded && !operations.IsBusy)
        {
            _ = LoadDevicesAsync();
        }
    }

    private void FillFromSnapshot()
    {
        availableRelease = null;
        CanInstallNvidia = false;
        GpuCheckText = null;
        GpuName = "Нет данных";
        GpuDriver = string.Empty;
        IsNvidia = false;
        GpuVendorSite = null;
        HasAnalysis = Snapshot != null;
        if (Snapshot is not { } s)
        {
            return;
        }

        if (s.PrimaryGpu is { } gpu)
        {
            GpuName = gpu.Name;
            string version = gpu.Vendor == GpuVendor.Nvidia ? HardwareText.NvidiaDriverVersion(gpu.DriverVersion) ?? gpu.DriverVersion ?? string.Empty : gpu.DriverVersion ?? string.Empty;
            GpuDriver = gpu.HasDriverProblem || version.Length == 0 ? "Драйвер не установлен" : $"Драйвер {version} от {HardwareText.Date(gpu.DriverDate)}";
            IsNvidia = gpu.Vendor == GpuVendor.Nvidia;
            GpuVendorSite = gpu.Vendor switch
            {
                GpuVendor.Amd => "Открыть сайт AMD (автоопределение)",
                GpuVendor.Intel => "Открыть сайт Intel",
                _ => null,
            };
        }

        NetworkInfo? net = s.Networks.Where(n => n.IsConnected).OrderBy(n => n.IsWireless).FirstOrDefault();
        NetworkText = net == null ? "Нет подключения к сети" : $"Сеть: {(net.IsWireless ? "Wi-Fi" : "кабель")}, {HardwareText.NetworkSpeed(net.SpeedBps)}";

        BoardSite site = Board(s);
        BoardText = s.IsLaptop
            ? $"{HardwareText.ShortVendor(s.Board.SystemManufacturer)} {s.Board.SystemModel}".Trim()
            : $"{HardwareText.ShortVendor(s.Board.Manufacturer)} {HardwareText.CleanBoardProduct(s.Board.Product)}".Trim();
        BoardNote = site.Note;
        BoardButton = site.Url != null || site.SearchUrl != null ? $"Открыть драйверы на сайте {site.Vendor}" : null;
    }

    private static BoardSite Board(HardwareSnapshot s) =>
        VendorSites.ForBoard(HardwareText.ShortVendor(s.Board.Manufacturer), HardwareText.CleanBoardProduct(s.Board.Product), s.IsLaptop,
            HardwareText.ShortVendor(s.Board.SystemManufacturer), s.Board.SystemModel);

    [RelayCommand]
    private void GoToAnalysis() => NavigateRequested?.Invoke("analysis");

    // Видеокарта

    [RelayCommand]
    private async Task CheckNvidiaAsync()
    {
        availableRelease = null;
        CanInstallNvidia = false;
        if (Snapshot?.PrimaryGpu is not { Vendor: GpuVendor.Nvidia } gpu)
        {
            return;
        }

        (bool ok, DriverCheck? check) = await operations.RunAsync("Проверка драйвера NVIDIA", c => nvidia.CheckAsync(gpu, Snapshot.IsLaptop, c.Token));
        if (!ok || check == null || !ReferenceEquals(Snapshot?.PrimaryGpu, gpu))
        {
            return;
        }

        availableRelease = check.Outcome is DriverCheckOutcome.UpdateAvailable or DriverCheckOutcome.DowngradeAvailable ? check.Release : null;
        CanInstallNvidia = availableRelease != null;
        GpuCheckText = check.Release is { Date.Length: > 0 } r && check.Outcome == DriverCheckOutcome.UpdateAvailable ? $"{check.Message}, {r.Date}" : check.Message;
        log.Action($"Проверка драйвера NVIDIA: {check.Message}");
    }

    [RelayCommand]
    private async Task InstallNvidiaAsync()
    {
        if (availableRelease is not { } release)
        {
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        var items = new List<ConfirmItem>
        {
            new($"Скачать драйвер {release.Version} с сервера NVIDIA"),
            new("Проверить цифровую подпись NVIDIA Corporation"),
            new(SilentInstall ? "Установить без окон установщика" : "Запустить установщик NVIDIA"),
        };
        if (CleanInstall)
        {
            items.Add(new ConfirmItem("Чистая установка: настройки панели NVIDIA сбросятся"));
        }

        if (Snapshot?.PrimaryGpu is { } gpu && NvidiaDriverCatalog.Compare(release, HardwareText.NvidiaDriverVersion(gpu.DriverVersion)).Outcome == DriverCheckOutcome.DowngradeAvailable)
        {
            items.Add(new ConfirmItem("Установленная версия новее. Пакет из списка может не содержать более поздних исправлений.", true));
        }

        if (!dialogs.Confirm("Скачать и установить драйвер?", release.Name, items, "Установить", warning: "Во время установки экран может мигать или гаснуть на несколько секунд."))
        {
            return;
        }

        (bool ok, int code) = await operations.RunAsync("Драйвер NVIDIA", c =>
            nvidia.DownloadAndInstallAsync(release, Path.Combine(downloadDir, "NVIDIA"), CleanInstall, SilentInstall, (s, p) => c.Report(s, p), c.Token));
        if (!ok)
        {
            return;
        }

        log.Action($"Установка драйвера NVIDIA {release.Version}: код {code}");
        dialogs.Info("Установка завершена", code == 0
            ? $"Драйвер {release.Version} установлен. Перезагрузите ПК, если установщик попросит."
            : $"Установщик завершился с кодом {code}. Если драйвер не установился — запустите установку без галочки «Без окон установщика».");
    }

    [RelayCommand]
    private void OpenGpuVendor()
    {
        GpuVendor? vendor = Snapshot?.PrimaryGpu?.Vendor;
        OpenUrl(vendor == GpuVendor.Amd ? VendorSites.Amd.Url : VendorSites.Intel.Url);
    }

    // Windows Update

    [RelayCommand]
    private async Task SearchWuAsync()
    {
        (bool ok, IReadOnlyList<WuDriver>? found) = await operations.RunAsync("Поиск драйверов в Windows Update (до нескольких минут)", c => Task.FromResult(windowsUpdate.Search()));
        if (!ok || found == null)
        {
            return;
        }

        WuRows.Clear();
        foreach (WuDriver d in found)
        {
            WuRows.Add(new WuRow(d));
        }

        WuSearched = true;
        OnPropertyChanged(nameof(HasWuRows));
        log.Action($"Поиск драйверов в Windows Update: найдено {found.Count}");
    }

    [RelayCommand]
    private async Task InstallWuAsync()
    {
        List<WuRow> selected = WuRows.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0)
        {
            dialogs.Info("Ничего не отмечено", "Отметьте драйверы для установки.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        if (!dialogs.Confirm("Установить драйверы?", "Из каталога Windows Update будут установлены:", selected.Select(r => new ConfirmItem(r.Driver.Title)).ToList(), "Установить"))
        {
            return;
        }

        (bool ok, (bool Ok, bool Reboot, string Message) result) = await operations.RunAsync("Установка драйверов Windows Update", c =>
            Task.FromResult(windowsUpdate.Install(selected.Select(r => r.Driver), s => c.Report(s))));
        if (!ok)
        {
            return;
        }

        log.Action($"Windows Update: {result.Message} ({selected.Count})");
        dialogs.Info(result.Ok ? "Готово" : "Не всё установлено", result.Message + (result.Reboot ? ". Нужна перезагрузка." : "."));
        await SearchWuAsync();
    }

    // Сетевая карта

    private async Task LoadNicAsync()
    {
        (bool ok, NicInfo? info) = await operations.RunAsync("Сетевая карта", c => Task.FromResult(NicDriverInstaller.WiredAdapter()));
        if (!ok)
        {
            return;
        }

        nic = info;
        NicText = info == null ? "Проводная сетевая карта не найдена" : $"{info.Name} ({info.VenDev})";
        NicSiteTitle = VendorSites.ForNic(info?.VenDev, info?.Name) is { } site ? $"Открыть сайт драйвера {site.Title}" : null;
    }

    [RelayCommand]
    private void OpenNicSite()
    {
        if (VendorSites.ForNic(nic?.VenDev, nic?.Name) is { } site)
        {
            OpenUrl(site.Url);
        }
    }

    [RelayCommand]
    private Task InstallNicFileAsync()
    {
        var dialog = new OpenFileDialog { Title = "Скачанный драйвер сетевой карты", Filter = "Драйвер (*.zip;*.inf;*.exe)|*.zip;*.inf;*.exe" };
        return dialog.ShowDialog() == true ? InstallNicAsync(dialog.FileName) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task InstallNicFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Папка с драйвером сетевой карты" };
        return dialog.ShowDialog() == true ? InstallNicAsync(dialog.FolderName) : Task.CompletedTask;
    }

    private async Task InstallNicAsync(string path)
    {
        if (nic is not { } card)
        {
            dialogs.Error("Нет сетевой карты", "Проводная сетевая карта не найдена.");
            return;
        }

        if (!isElevated)
        {
            dialogs.Error("Нужны права администратора", "Перезапустите программу от имени администратора.");
            return;
        }

        bool win11 = apis.CreateContext(Snapshot).IsWindows11;
        (bool prepared, NicPackage? package) = await operations.RunAsync("Разбор драйвера", c => Task.FromResult(NicDriverInstaller.Prepare(path, card, downloadDir, win11)));
        if (!prepared || package == null)
        {
            return;
        }

        if (package.ExePath != null)
        {
            SignatureInfo signature = Authenticode.Verify(package.ExePath);
            if (!signature.Valid)
            {
                dialogs.Error("Установщик не подписан", $"У файла нет действительной цифровой подписи ({signature.Message}). Скачайте драйвер с официального сайта.");
                return;
            }

            if (dialogs.Confirm("Запустить установщик?", $"Издатель: {signature.Organization}", new[] { new ConfirmItem(Path.GetFileName(package.ExePath)) }, "Запустить"))
            {
                if (ShellLauncher.Open(package.ExePath))
                {
                    log.Action($"Запущен установщик драйвера сетевой карты: {package.ExePath} ({signature.Organization})");
                }
                else
                {
                    log.Error($"Не удалось запустить установщик драйвера сетевой карты: {package.ExePath}");
                    dialogs.Error("Установщик не запущен", "Проверьте доступ к выбранному файлу.");
                }
            }

            return;
        }

        if (package.InfPath == null)
        {
            dialogs.Error("Драйвер не подходит", package.Message);
            return;
        }

        if (!dialogs.Confirm("Установить драйвер сетевой карты?", card.Name,
                new[]
                {
                    new ConfirmItem($"Установить {Path.GetFileName(package.InfPath)} «как с диска»"),
                    new ConfirmItem("Выключить энергосбережение сетевой карты (можно откатить)"),
                    new ConfirmItem("Перезапустить сетевую карту"),
                },
                "Установить", warning: "Интернет пропадёт на несколько секунд."))
        {
            return;
        }

        (bool ok, bool reboot) = await operations.RunAsync("Установка драйвера сетевой карты", c =>
        {
            c.Report("Установка драйвера сетевой карты");
            bool needReboot = NicDriverInstaller.InstallInf(package.InfPath, card);
            c.Report("Энергосбережение сетевой карты");
            if (TweakCatalog.Find("nic-power") is { } tweak)
            {
                tweaks.Apply(tweak, apis.CreateContext(Snapshot), c.Token);
            }

            c.Report("Перезапуск сетевой карты");
            NicDriverInstaller.RestartAdapter(card);
            return Task.FromResult(needReboot);
        });
        if (ok)
        {
            log.Action($"Драйвер сетевой карты установлен: {package.InfPath}");
            dialogs.Info("Драйвер установлен", reboot ? "Перезагрузите ПК, чтобы закончить установку." : "Сетевая карта перезапущена.");
            await LoadDevicesAsync();
        }
    }

    // Плата и устройства

    [RelayCommand]
    private async Task OpenBoardSiteAsync()
    {
        if (Snapshot is not { } s)
        {
            return;
        }

        BoardSite site = Board(s);
        int? status = site.Url == null ? null : await Platform.Drivers.Web.StatusAsync(site.Url, CancellationToken.None);
        if (site.Choose(status) is { } url)
        {
            OpenUrl(url);
        }
    }

    [RelayCommand]
    private async Task LoadDevicesAsync()
    {
        (bool ok, IReadOnlyList<DeviceRow>? rows) = await operations.RunAsync("Список устройств", c => Task.FromResult(DeviceInventory.List()));
        if (ok && rows != null)
        {
            Devices.Clear();
            foreach (DeviceRow r in rows)
            {
                Devices.Add(r);
            }

            DevicesLoaded = true;
        }

        if (nic == null)
        {
            await LoadNicAsync();
        }
    }

    [RelayCommand]
    private void OpenDeviceManager() => ShellLauncher.Open("devmgmt.msc");

    // Официальные сайты

    [RelayCommand]
    private void OpenSite(VendorSite? site)
    {
        if (site != null)
        {
            OpenUrl(site.Url);
        }
    }

    private void OpenUrl(string url)
    {
        if (!ShellLauncher.Open(url))
        {
            dialogs.Error("Не удалось открыть", url);
        }
    }
}
