using System.Windows;

namespace Kalibr.App.Dialogs;

public interface IDialogService
{
    /// <summary>Подтверждение со списком того, что произойдёт. true — пользователь согласился.</summary>
    bool Confirm(string heading, string? message, IReadOnlyList<ConfirmItem> items, string confirmText, bool danger = false, string? warning = null);

    /// <summary>Простой вопрос «да / нет» (без списка).</summary>
    bool Ask(string heading, string message, string confirmText, string cancelText = "Не сейчас");

    void Info(string heading, string message);

    /// <summary>Сообщение со списком (результат применения, предпросмотр).</summary>
    void InfoList(string heading, string? message, IReadOnlyList<ConfirmItem> items);

    void Error(string heading, string message);

    /// <summary>Подтверждение с обратным отсчётом; false — не подтвердили вовремя.</summary>
    bool Countdown(string heading, string message, int seconds);
}

public sealed class DialogService : IDialogService
{
    private static Window? Owner => Application.Current?.MainWindow;

    public bool Confirm(string heading, string? message, IReadOnlyList<ConfirmItem> items, string confirmText, bool danger = false, string? warning = null) =>
        OnUi(() => DialogWindow.Show(Owner, heading, message, items, confirmText, "Отмена", danger, warning));

    public bool Ask(string heading, string message, string confirmText, string cancelText = "Не сейчас") =>
        OnUi(() => DialogWindow.Show(Owner, heading, message, null, confirmText, cancelText, false, null));

    public void Info(string heading, string message) =>
        OnUi(() => DialogWindow.Show(Owner, heading, message, null, "Понятно", null, false, null));

    public void InfoList(string heading, string? message, IReadOnlyList<ConfirmItem> items) =>
        OnUi(() => DialogWindow.Show(Owner, heading, message, items, "Понятно", null, false, null));

    public void Error(string heading, string message) =>
        OnUi(() => DialogWindow.Show(Owner, heading, message, null, "Закрыть", null, false, null));

    public bool Countdown(string heading, string message, int seconds) =>
        OnUi(() => CountdownWindow.Show(Owner, heading, message, seconds));

    private static bool OnUi(Func<bool> show)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            return show();
        }

        return dispatcher.Invoke(show);
    }
}
