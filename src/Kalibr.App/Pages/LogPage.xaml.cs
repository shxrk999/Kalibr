using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kalibr.App.ViewModels;

namespace Kalibr.App.Pages;

public partial class LogPage : UserControl
{
    public LogPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ScrollToEnd();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LogViewModel oldVm)
        {
            oldVm.Lines.CollectionChanged -= OnLinesChanged;
        }

        if (e.NewValue is LogViewModel newVm)
        {
            newVm.Lines.CollectionChanged += OnLinesChanged;
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (IsVisible)
        {
            ScrollToEnd();
        }
    }

    /// <summary>При открытии вкладки журнал прокручивается к концу.</summary>
    private void ScrollToEnd()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (Lines.Items.Count > 0)
            {
                Lines.ScrollIntoView(Lines.Items[^1]);
            }
        });
    }
}
