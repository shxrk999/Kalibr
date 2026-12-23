using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.Core.Logging;

namespace Kalibr.App.ViewModels;

public sealed record LogLine(string Time, string Text, bool IsError);

/// <summary>Страница «Журнал»: только действия и ошибки, служебные записи остаются в файле.</summary>
public sealed partial class LogViewModel : PageViewModel
{
    private readonly string? filePath;

    [ObservableProperty]
    private bool hasActions;

    public LogViewModel(ActionLog log, string? filePath, Dispatcher dispatcher)
        : base("Журнал")
    {
        this.filePath = filePath;
        foreach (LogEntry entry in log.Entries.Where(e => e.IsAction))
        {
            Lines.Add(ToLine(entry));
        }

        HasActions = Lines.Count > 0;
        log.EntryAdded += (_, entry) =>
        {
            if (!entry.IsAction)
            {
                return;
            }

            dispatcher.BeginInvoke(() =>
            {
                Lines.Add(ToLine(entry));
                HasActions = true;
            });
        };
    }

    public ObservableCollection<LogLine> Lines { get; } = new();

    [RelayCommand]
    private void OpenFile()
    {
        if (filePath == null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
    }

    private static LogLine ToLine(LogEntry entry) =>
        new(entry.Time.ToString("dd.MM.yyyy  HH:mm:ss", CultureInfo.InvariantCulture), entry.Text, entry.Kind == LogKind.Error);
}
