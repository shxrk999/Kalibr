using System.Windows;
using Kalibr.App.Interop;

namespace Kalibr.App.Dialogs;

/// <summary>Пункт списка «что произойдёт» в подтверждении.</summary>
public sealed record ConfirmItem(string Text, bool IsDanger = false);

/// <summary>Своё тёмное окно подтверждения и сообщений.</summary>
public partial class DialogWindow : Window
{
    public DialogWindow()
    {
        InitializeComponent();
        DarkWindow.Attach(this);
    }

    internal static bool Show(Window? owner, string heading, string? message, IReadOnlyList<ConfirmItem>? items,
        string confirmText, string? cancelText, bool danger, string? warning)
    {
        var dialog = new DialogWindow();
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message ?? string.Empty;
        dialog.MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        dialog.ItemsList.ItemsSource = items;
        dialog.ItemsScroll.Visibility = items is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        dialog.WarningText.Text = warning ?? string.Empty;
        dialog.WarningText.Visibility = string.IsNullOrEmpty(warning) ? Visibility.Collapsed : Visibility.Visible;
        dialog.ConfirmButton.Content = confirmText;
        if (danger)
        {
            dialog.ConfirmButton.Style = (Style)dialog.FindResource("Btn.Danger");
        }

        if (cancelText == null)
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
            dialog.CancelButton.IsCancel = false;
            dialog.ConfirmButton.Margin = new Thickness(0);
            dialog.ConfirmButton.IsDefault = true;
            dialog.ConfirmButton.IsCancel = true;
        }
        else
        {
            dialog.CancelButton.Content = cancelText;

            // Опасное действие не подтверждается случайным нажатием Enter: фокус — на «Отмене».
            dialog.Loaded += (_, _) => dialog.CancelButton.Focus();
        }

        return dialog.ShowDialog() == true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
