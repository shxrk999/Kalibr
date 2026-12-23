using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Kalibr.App.Dialogs;
using Kalibr.App.Shell;
using Kalibr.App.ViewModels;
using Kalibr.Core.Analysis;
using Kalibr.Core.Changes;
using Kalibr.Core.Drivers;
using Kalibr.Core.Gpu;
using Kalibr.Platform.Gpu;
using Kalibr.Platform.Stability;
using Kalibr.Platform.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Logging;
using Kalibr.Core.Model;
using Kalibr.Core.Operations;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Core.State;
using Kalibr.Core.Tweaks;
using Kalibr.Core.Autoruns;
using Kalibr.Platform.Apps;
using Kalibr.Platform.Autoruns;
using Kalibr.Platform.Cleanup;
using Kalibr.Platform.Hardware;
using Kalibr.Platform.Registry;
using Kalibr.Platform.Runtime;
using Kalibr.Platform.Services;
using Kalibr.Platform.SystemImpl;
using Microsoft.Extensions.DependencyInjection;

namespace Kalibr.App;

public partial class App : Application
{
    private ActionLog? log;
    private ServiceProvider? services;

    public static string DataDirectory { get; private set; } = string.Empty;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SynchronizationContext.Current == null)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
        }

        StartupOptions options = StartupOptions.Parse(e.Args);
        bool elevated = AppEnvironment.IsElevated;
        DataDirectory = options.DataDirectory ?? AppEnvironment.ResolveDataDirectory();
        Directory.CreateDirectory(DataDirectory);
        string logPath = Path.Combine(DataDirectory, "log.txt");
        log = new ActionLog(logPath);
        string version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        log.Service($"Запуск программы, версия {version}" + (elevated ? string.Empty : ", без прав администратора"));

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        services = ConfigureServices(log, logPath, options, elevated);

        if (options.ApplyGpu)
        {
            // Задача при входе в Windows: сохранённые настройки видеокарты без окна, затем выход.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await Task.Run(() => services.GetRequiredService<GpuService>().ApplySavedAtLogon());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Error("Применение настроек видеокарты при входе", ex);
            }

            Shutdown();
            return;
        }

        if (options.PreviewAllPath != null)
        {
            // Служебный режим проверки: состояние и предпросмотр всех пунктов в файл, без окна и без изменений.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await Task.Run(() => WritePreviewReport(options.PreviewAllPath));
                Shutdown();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Error("Не удалось сохранить предпросмотр", ex);
                Shutdown(1);
            }
            return;
        }

        var viewModel = services.GetRequiredService<MainViewModel>();
        var window = new MainWindow { DataContext = viewModel };
        if (options.Width is int width && options.Height is int height)
        {
            window.Width = width;
            window.Height = height;
        }

        if (options.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }

        if (options.Page != null)
        {
            viewModel.Navigate(options.Page);
        }

        MainWindow = window;
        window.Show();

        // Удаление драйвера в безопасном режиме: первым делом возвращается обычная загрузка.
        if (DriverRemovalRules.ParseVendor(options.DriverRemovalSafeMode) is GpuVendor vendor)
        {
            viewModel.Navigate("ddu");
            if (!elevated || !SafeModeRunner.InSafeMode)
            {
                log.Error("Служебное удаление драйвера отклонено. Нужен безопасный режим и права администратора.");
                services.GetRequiredService<IDialogService>().Error("Удаление драйвера не запущено",
                    "Для продолжения требуется запланированный запуск в безопасном режиме от имени администратора.");
                return;
            }
            await services.GetRequiredService<DriverRemovalViewModel>().RunSafeModePassAsync(vendor, options.BlockDriversOnResume);
            return;
        }

        if (services.GetRequiredService<DriverRemovalViewModel>().HasPendingRemoval)
        {
            viewModel.Navigate("ddu");
            log.Service("Обнаружена незавершённая подготовка безопасного режима. Проверьте обычную загрузку.");
            return;
        }
        await CheckWindowsUpdateAsync(viewModel);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (services != null && MainWindow != null)
        {
            services.GetRequiredService<GpuViewModel>().OnExit();
        }

        log?.Service("Завершение программы");
        services?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Проверяет, какие настройки сбросились после обновления Windows.</summary>
    private async Task CheckWindowsUpdateAsync(MainViewModel main)
    {
        if (services == null)
        {
            return;
        }

        var state = services.GetRequiredService<AppStateStore>();
        string build = services.GetRequiredService<SystemApis>().BuildText;
        if (state.Current.LastBuild == null || state.Current.AppliedTweaks.Count == 0)
        {
            state.Update(s => s.LastBuild = build);
            return;
        }

        if (state.Current.LastBuild == build)
        {
            return;
        }

        await services.GetRequiredService<OptimizationViewModel>().CheckAfterUpdateAsync();
        main.Navigate("optimization");
    }

    private ServiceProvider ConfigureServices(ActionLog actionLog, string logPath, StartupOptions options, bool elevated)
    {
        var collection = new ServiceCollection();
        collection.AddSingleton(actionLog);
        collection.AddSingleton<IActionLog>(actionLog);
        collection.AddSingleton<IDialogService, DialogService>();
        collection.AddSingleton(new OperationRunner(actionLog));

        // Система
        collection.AddSingleton<IRegistry, WindowsRegistry>();
        collection.AddSingleton<IServiceManager, WindowsServiceManager>();
        collection.AddSingleton(sp => new SystemApis(sp.GetRequiredService<IRegistry>(), sp.GetRequiredService<IServiceManager>(), DataDirectory));
        collection.AddSingleton(sp => new RollbackJournal(Path.Combine(DataDirectory, "rollback.json"), actionLog));
        collection.AddSingleton(sp => new RollbackService(sp.GetRequiredService<RollbackJournal>(), sp.GetRequiredService<SystemApis>().Restorers(), actionLog));
        var stateStore = new AppStateStore(Path.Combine(DataDirectory, "settings.json"));
        if (stateStore.RecoveryMessage is { } message)
        {
            actionLog.Error(message);
        }
        collection.AddSingleton(stateStore);
        collection.AddSingleton(sp => new TweakRunner(sp.GetRequiredService<RollbackJournal>(), sp.GetRequiredService<RollbackService>(), sp.GetRequiredService<AppStateStore>(), actionLog));
        collection.AddSingleton(sp => new HardwareCollector(sp.GetRequiredService<IRegistry>()));
        collection.AddSingleton(new AnalysisStore(Path.Combine(DataDirectory, "analysis.json")));

        // Страницы
        collection.AddSingleton(sp => new AnalysisViewModel(
            sp.GetRequiredService<HardwareCollector>(),
            sp.GetRequiredService<AnalysisStore>(),
            sp.GetRequiredService<OperationRunner>(),
            actionLog,
            sp.GetRequiredService<IDialogService>(),
            (progress, token) => StabilityReader.Check(progress, token),
            StabilityReader.StartMemoryDiagnostics,
            sp.GetRequiredService<SystemApis>().DefenderFiles,
            new Kalibr.Core.Changes.ChangeExecutor(Kalibr.Core.Changes.ExecutionMode.Live, sp.GetRequiredService<RollbackJournal>(), actionLog), elevated));
        collection.AddSingleton(sp => new OptimizationViewModel(
            sp.GetRequiredService<SystemApis>(),
            sp.GetRequiredService<TweakRunner>(),
            sp.GetRequiredService<RollbackJournal>(),
            sp.GetRequiredService<AnalysisViewModel>(),
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IDialogService>(),
            actionLog,
            sp.GetRequiredService<AppStateStore>(),
            elevated)
        {
            Apps = new AppsViewModel(new AppxManager(), sp.GetRequiredService<OperationRunner>(), sp.GetRequiredService<IDialogService>(), actionLog, elevated),
            Cleanup = new CleanupViewModel(new SystemCleaner(sp.GetRequiredService<IServiceManager>()), sp.GetRequiredService<OperationRunner>(), sp.GetRequiredService<IDialogService>(), actionLog, elevated),
            Chrome = new ChromeViewModel(new ChromeInstaller(), sp.GetRequiredService<OperationRunner>(), sp.GetRequiredService<IDialogService>(), actionLog, Path.Combine(DataDirectory, "Downloads"), elevated),
        });
        collection.AddSingleton(sp =>
        {
            SystemApis apis = sp.GetRequiredService<SystemApis>();
            var service = new AutorunService(sp.GetRequiredService<RollbackJournal>(), sp.GetRequiredService<RollbackService>(), actionLog, apis.Registry, apis.Tasks, apis.Services, apis.LegacyEdgeTasks);
            return new AutorunsViewModel(new AutorunScanner(apis.Registry, apis.Services), service, sp.GetRequiredService<OperationRunner>(),
                sp.GetRequiredService<IDialogService>(), actionLog, elevated);
        });
        collection.AddSingleton(sp => new DriversViewModel(
            sp.GetRequiredService<AnalysisViewModel>(),
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IDialogService>(),
            actionLog,
            sp.GetRequiredService<SystemApis>(),
            sp.GetRequiredService<TweakRunner>(),
            Path.Combine(DataDirectory, "Downloads"),
            elevated));
        collection.AddSingleton(sp => new DriverRemovalViewModel(
            new DriverRemover(sp.GetRequiredService<RollbackJournal>(), sp.GetRequiredService<RollbackService>(), actionLog, sp.GetRequiredService<IRegistry>(), Path.Combine(DataDirectory, "backup")),
            sp.GetRequiredService<AnalysisViewModel>(),
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IDialogService>(),
            actionLog,
            Dispatcher,
            elevated));
        collection.AddSingleton(sp =>
        {
            SystemApis apis = sp.GetRequiredService<SystemApis>();
            (string exe, string args) = GpuTaskCommand(options);
            return new GpuService(apis.NvidiaGpu, apis.LogonTasks, sp.GetRequiredService<RollbackJournal>(), sp.GetRequiredService<RollbackService>(),
                actionLog, sp.GetRequiredService<AppStateStore>(), exe, args);
        });
        collection.AddSingleton(sp =>
        {
            SystemApis apis = sp.GetRequiredService<SystemApis>();
            return new GpuViewModel(
                sp.GetRequiredService<GpuService>(),
                GpuDetector.Detect,
                d => GpuDetector.OpenMonitor(d, apis.NvidiaGpu),
                GpuDetector.OpenVendorPanel,
                sp.GetRequiredService<OperationRunner>(),
                sp.GetRequiredService<IDialogService>(),
                actionLog,
                Dispatcher,
                elevated);
        });
        collection.AddSingleton(sp => new LogViewModel(actionLog, logPath, Dispatcher));
        collection.AddSingleton(sp => new GalleryViewModel(sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<OperationRunner>()));
        collection.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<AnalysisViewModel>(),
            sp.GetRequiredService<OptimizationViewModel>(),
            sp.GetRequiredService<AutorunsViewModel>(),
            sp.GetRequiredService<DriverRemovalViewModel>(),
            sp.GetRequiredService<DriversViewModel>(),
            sp.GetRequiredService<GpuViewModel>(),
            sp.GetRequiredService<LogViewModel>(),
            options.Gallery ? sp.GetRequiredService<GalleryViewModel>() : null,
            elevated));

        return collection.BuildServiceProvider();
    }

    /// <summary>Команда задачи «при входе в Windows»: этот exe с ключом --apply-gpu (при запуске через dotnet — с путём к dll).</summary>
    private static (string Exe, string Args) GpuTaskCommand(StartupOptions options)
    {
        string exe = Environment.ProcessPath ?? "Kalibr.exe";
        string args = GpuService.ApplyArgument;
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string dll = Path.Combine(AppContext.BaseDirectory, (Assembly.GetEntryAssembly()?.GetName().Name ?? "Kalibr") + ".dll");
            args = $"\"{dll}\" {args}";
        }

        if (options.DataDirectory != null)
        {
            args += $" --data \"{options.DataDirectory}\"";
        }

        return (exe, args);
    }

    /// <summary>Отчёт для проверки на этом ПК: состояние каждого пункта и все изменения «было → станет».</summary>
    private void WritePreviewReport(string path)
    {
        if (services == null)
        {
            return;
        }

        var apis = services.GetRequiredService<SystemApis>();
        var runner = services.GetRequiredService<TweakRunner>();
        HardwareSnapshot? snapshot = services.GetRequiredService<AnalysisStore>().Load();
        TweakContext ctx = apis.CreateContext(snapshot);
        var sb = new StringBuilder();
        sb.AppendLine($"Предпросмотр всех пунктов, {DateTime.Now:dd.MM.yyyy HH:mm}, анализ: {(snapshot == null ? "нет" : "есть")}, сборка {apis.BuildText}");
        foreach (Tweak tweak in TweakCatalog.All)
        {
            TweakState st = runner.Evaluate(tweak, ctx);
            bool rec = st.Status == TweakStatus.NotApplied && tweak.IsRecommended(ctx);
            sb.AppendLine();
            sb.AppendLine($"== {tweak.Title} [{Labels.Of(st.Status)}{(st.Reason != null ? ": " + st.Reason : string.Empty)}]{(rec ? " — галочка" : string.Empty)}");
            if (st.Status is TweakStatus.Unsupported or TweakStatus.Unverified)
            {
                continue;
            }

            foreach (ChangeResult r in runner.Preview(tweak, ctx, CancellationToken.None))
            {
                string mark = r.Outcome switch
                {
                    ChangeOutcome.Planned => "ИЗМЕНИТСЯ",
                    ChangeOutcome.AlreadyApplied => "уже так  ",
                    ChangeOutcome.Skipped => "пропуск  ",
                    _ => "ОШИБКА   ",
                };
                sb.AppendLine($"  {mark} {r.Change.Kind,-14} {r.Change.Title}: {r.Current ?? r.Message}{(r.Outcome == ChangeOutcome.Planned ? " → " + r.Target : string.Empty)}");
                sb.AppendLine($"            {r.Change.Target}");
            }
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        log?.Error("Непредвиденная ошибка", e.Exception);
        e.Handled = true;
        try
        {
            new DialogService().Error("Что-то пошло не так", ErrorText.ForUser(e.Exception) + "\n\nОшибка записана в журнал, программа продолжает работу.");
        }
        catch (InvalidOperationException)
        {
            // Окно ещё не готово — запись в журнале уже есть.
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            log?.Error("Критическая ошибка", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        log?.Error("Ошибка фоновой задачи", e.Exception.GetBaseException());
        e.SetObserved();
    }
}
