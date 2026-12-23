using System.ComponentModel;
using System.Runtime.CompilerServices;
using Kalibr.Core.Changes;
using Kalibr.Core.Logging;

namespace Kalibr.Core.Operations;

/// <summary>Контекст фоновой операции: отмена и сообщение о ходе работы.</summary>
public sealed class OperationContext
{
    private readonly Action<string?, double?> report;

    internal OperationContext(CancellationToken token, Action<string?, double?> report)
    {
        Token = token;
        this.report = report;
    }

    public CancellationToken Token { get; }

    /// <summary>percent: 0–100 или null — неизвестно сколько осталось.</summary>
    public void Report(string? status, double? percent = null) => report(status, percent);
}

/// <summary>
/// Запускает системные операции в фоне: одна операция за раз, прогресс, отмена.
/// Исключения не роняют программу — пишутся в журнал и передаются в событие Failed.
/// </summary>
public sealed class OperationRunner : INotifyPropertyChanged
{
    private readonly IActionLog log;
    private readonly SynchronizationContext? ui;
    private CancellationTokenSource? cts;
    private bool isBusy;
    private string status = string.Empty;
    private double? percent;

    public OperationRunner(IActionLog log)
    {
        this.log = log;
        ui = SynchronizationContext.Current;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Заголовок операции и понятный текст ошибки.</summary>
    public event Action<string, string>? Failed;

    public bool IsBusy
    {
        get => isBusy;
        private set => Set(ref isBusy, value);
    }

    public string Status
    {
        get => status;
        private set => Set(ref status, value);
    }

    public double? Percent
    {
        get => percent;
        private set
        {
            if (Set(ref percent, value))
            {
                OnPropertyChanged(nameof(IsIndeterminate));
                OnPropertyChanged(nameof(PercentValue));
            }
        }
    }

    public bool IsIndeterminate => percent == null;

    public double PercentValue => percent ?? 0;

    public bool CanCancel => cts != null && !cts.IsCancellationRequested;

    public void Cancel()
    {
        cts?.Cancel();
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>Запускает работу в фоне. Возвращает false, если уже идёт другая операция, была ошибка или отмена.</summary>
    public async Task<bool> RunAsync(string title, Func<OperationContext, Task> work)
    {
        (bool ok, _) = await RunAsync<object?>(title, async ctx =>
        {
            await work(ctx).ConfigureAwait(false);
            return null;
        }).ConfigureAwait(true);
        return ok;
    }

    public Task<bool> RunAsync(string title, Action<OperationContext> work) =>
        RunAsync(title, ctx =>
        {
            work(ctx);
            return Task.CompletedTask;
        });

    public async Task<(bool Ok, T? Result)> RunAsync<T>(string title, Func<OperationContext, Task<T>> work)
    {
        if (IsBusy)
        {
            return (false, default);
        }

        using var source = new CancellationTokenSource();
        cts = source;
        IsBusy = true;
        Status = title;
        Percent = null;
        OnPropertyChanged(nameof(CanCancel));

        var context = new OperationContext(source.Token, (s, p) => Post(() =>
        {
            if (!ReferenceEquals(cts, source) || source.IsCancellationRequested)
            {
                return;
            }
            if (s != null)
            {
                Status = s;
            }

            Percent = p;
        }));

        string? failure = null;
        try
        {
            T result = await Task.Run(() => work(context), source.Token).ConfigureAwait(true);
            return (true, result);
        }
        catch (OperationCanceledException)
        {
            log.Action($"{title}: отменено");
            return (false, default);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error(title, ex);
            failure = ErrorText.ForUser(ex);
            return (false, default);
        }
        finally
        {
            cts = null;
            IsBusy = false;
            Status = string.Empty;
            Percent = null;
            OnPropertyChanged(nameof(CanCancel));

            // Сообщение — уже после того, как полоса хода операции скрыта.
            if (failure != null)
            {
                Failed?.Invoke(title, failure);
            }
        }
    }

    private void Post(Action action)
    {
        if (ui == null)
        {
            action();
        }
        else
        {
            ui.Post(_ => action(), null);
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
