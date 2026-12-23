using System.Globalization;
using System.Text;

namespace Kalibr.Core.Logging;

/// <summary>Вид записи журнала.</summary>
public enum LogKind
{
    /// <summary>Действие программы (видно пользователю).</summary>
    Action,

    /// <summary>Ошибка (видна пользователю).</summary>
    Error,

    /// <summary>Служебная запись: «Запуск программы», «Мониторинг GPU» и т. п. Действием не считается.</summary>
    Service,
}

public sealed record LogEntry(DateTime Time, LogKind Kind, string Text)
{
    /// <summary>Считается ли запись действием (служебные — нет).</summary>
    public bool IsAction => Kind != LogKind.Service;
}

public interface IActionLog
{
    void Action(string text);

    void Service(string text);

    void Error(string text, Exception? exception = null);
}

/// <summary>
/// Журнал действий программы: файл в папке данных и список в памяти для страницы «Журнал».
/// Потокобезопасен; ошибки записи файла не роняют программу.
/// </summary>
public sealed class ActionLog : IActionLog
{
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    private const int MaxLines = 5000;

    private static readonly Dictionary<LogKind, string> KindNames = new()
    {
        [LogKind.Action] = "Действие",
        [LogKind.Error] = "Ошибка",
        [LogKind.Service] = "Служебное",
    };

    private readonly object sync = new();
    private readonly List<LogEntry> entries = new();
    private readonly string? filePath;
    private readonly Func<DateTime> clock;

    public ActionLog(string? filePath, Func<DateTime>? clock = null)
    {
        this.filePath = filePath;
        this.clock = clock ?? (() => DateTime.Now);
        Load();
    }

    /// <summary>Новая запись (вызывается из потока, который её добавил).</summary>
    public event EventHandler<LogEntry>? EntryAdded;

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (sync)
            {
                return entries.ToArray();
            }
        }
    }

    /// <summary>Есть ли хотя бы одно действие, включая прошлые запуски.</summary>
    public bool HasActions
    {
        get
        {
            lock (sync)
            {
                return entries.Any(e => e.IsAction);
            }
        }
    }

    public void Action(string text) => Add(LogKind.Action, text);

    public void Service(string text) => Add(LogKind.Service, text);

    public void Error(string text, Exception? exception = null)
    {
        string message = exception == null ? text : $"{text}: {exception.Message}";
        Add(LogKind.Error, message);
    }

    public static string Format(LogEntry entry)
    {
        string text = OneLine(entry.Text);
        return $"{entry.Time.ToString(TimeFormat, CultureInfo.InvariantCulture)}\t{KindNames[entry.Kind]}\t{text}";
    }

    public static LogEntry? Parse(string line)
    {
        string[] parts = line.Split('\t', 3);
        if (parts.Length != 3)
        {
            return null;
        }

        if (!DateTime.TryParseExact(parts[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time))
        {
            return null;
        }

        foreach (KeyValuePair<LogKind, string> pair in KindNames)
        {
            if (pair.Value == parts[1])
            {
                return new LogEntry(time, pair.Key, parts[2]);
            }
        }

        return null;
    }

    private static string OneLine(string text)
    {
        return text.Replace("\r\n", " | ", StringComparison.Ordinal)
                   .Replace('\n', ' ')
                   .Replace('\r', ' ')
                   .Replace('\t', ' ');
    }

    private void Add(LogKind kind, string text)
    {
        var entry = new LogEntry(clock(), kind, OneLine(text));
        lock (sync)
        {
            entries.Add(entry);
            if (filePath != null)
            {
                try
                {
                    File.AppendAllText(filePath, Format(entry) + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException)
                {
                    // Журнал не должен ронять программу: запись останется в памяти.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        EntryAdded?.Invoke(this, entry);
    }

    private void Load()
    {
        if (filePath == null || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
            foreach (string line in lines.Skip(Math.Max(0, lines.Length - MaxLines)))
            {
                LogEntry? entry = Parse(line);
                if (entry != null)
                {
                    entries.Add(entry);
                }
            }

            if (lines.Length > MaxLines)
            {
                File.WriteAllLines(filePath, entries.Select(Format), Encoding.UTF8);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
