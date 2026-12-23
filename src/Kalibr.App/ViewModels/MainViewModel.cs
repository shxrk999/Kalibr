using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using Kalibr.App.Dialogs;
using Kalibr.Core.Operations;

namespace Kalibr.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private NavItem? selected;

    private PageViewModel? waitingForIdle;

    public MainViewModel(OperationRunner operations, IDialogService dialogs, AnalysisViewModel analysis, OptimizationViewModel optimization,
        AutorunsViewModel autoruns, DriverRemovalViewModel driverRemoval, DriversViewModel drivers, GpuViewModel gpu, LogViewModel log, GalleryViewModel? gallery, bool isElevated)
    {
        Operations = operations;
        operations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(operations.IsBusy) && !operations.IsBusy && waitingForIdle != null)
            {
                // Дать завершиться текущему обработчику и его следующим шагам до загрузки новой страницы.
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(LoadPendingPage,
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        };
        IsElevated = isElevated;
        operations.Failed += (title, message) => dialogs.Error(title, message);
        analysis.NavigateRequested += Navigate;
        optimization.NavigateRequested += Navigate;
        drivers.NavigateRequested += Navigate;

        var items = new List<NavItem>
        {
            new("analysis", "Анализ ПК", "", analysis),
            new("optimization", "Оптимизация", "", optimization),
            new("startup", "Автозагрузка", "", autoruns),
            new("ddu", "Удаление драйвера", "", driverRemoval),
            new("drivers", "Драйверы", "", drivers),
            new("gpu", "Видеокарта", "", gpu),
            new("log", "Журнал", "", log),
        };
        if (gallery != null)
        {
            items.Add(new NavItem("gallery", "Образцы", "", gallery));
        }

        NavItems = items;
        Selected = items[0];
    }

    public OperationRunner Operations { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    public bool IsElevated { get; }

    public string Version { get; } = "Версия " + (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0");

    public void Navigate(string key)
    {
        NavItem? item = NavItems.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (item != null)
        {
            Selected = item;
        }
    }

    partial void OnSelectedChanged(NavItem? oldValue, NavItem? newValue)
    {
        oldValue?.Page.OnHidden();
        waitingForIdle = null;
        if (Operations.IsBusy && newValue?.Page is OptimizationViewModel or AutorunsViewModel or DriversViewModel)
        {
            waitingForIdle = newValue.Page;
            return;
        }
        newValue?.Page.OnShown();
    }

    private void LoadPendingPage()
    {
        if (!Operations.IsBusy && waitingForIdle is { } page && Selected?.Page == page)
        {
            waitingForIdle = null;
            page.OnShown();
        }
    }
}
