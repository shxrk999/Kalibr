using System.Windows;
using System.Windows.Threading;
using Kalibr.App.Interop;

namespace Kalibr.App.Dialogs;

/// <summary>Подтверждение с обратным отсчётом: если не нажать «Оставить», изменение вернётся.</summary>
public partial class CountdownWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int left;

    public CountdownWindow()
    {
        InitializeComponent();
        DarkWindow.Attach(this);
        timer.Tick += (_, _) =>
        {
            left--;
            Update();
            if (left <= 0)
            {
                timer.Stop();
                DialogResult = false;
            }
        };
        Closed += (_, _) => timer.Stop();
    }

    internal static bool Show(Window? owner, string heading, string message, int seconds)
    {
        var dialog = new CountdownWindow { left = seconds };
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message;
        dialog.Update();
        dialog.timer.Start();
        return dialog.ShowDialog() == true;
    }

    private void Update() => CountText.Text = $"Вернётся через {left} с";

    private void OnKeep(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnRevert(object sender, RoutedEventArgs e) => DialogResult = false;
}
