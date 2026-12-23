using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kalibr.Core.Logging;
using Kalibr.Core.State;

namespace Kalibr.Core.Rollback;

/// <summary>Запись журнала отката: что было до первого изменения.</summary>
public sealed class RollbackEntry
{
    /// <summary>Вид записи: registry, service, powerplan, task, nvidia, wallpaper, taskbar…</summary>
    public required string Kind { get; init; }

    /// <summary>Что именно изменено (уникально в пределах вида).</summary>
    public required string Target { get; init; }

    /// <summary>Понятное описание для журнала и отката.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Настройки программы, которые сделали это изменение.</summary>
    public List<string> Owners { get; init; } = new();

    /// <summary>Исходное состояние (формат зависит от вида).</summary>
    public Dictionary<string, string?> Data { get; init; } = new();

    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;

    public bool Matches(string kind, string target) =>
        Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && Target.Equals(target, StringComparison.OrdinalIgnoreCase);

    internal bool SameData(RollbackEntry other) => Matches(other.Kind, other.Target) &&
        Data.Count == other.Data.Count && Data.All(p => other.Data.TryGetValue(p.Key, out string? value) && p.Value == value);

    internal bool SameRecord(RollbackEntry other) => CreatedUtc == other.CreatedUtc && SameData(other) &&
        Owners.SequenceEqual(other.Owners, StringComparer.OrdinalIgnoreCase);
}

public enum RecordResult
{
    /// <summary>Исходное значение записано впервые.</summary>
    Added,

    /// <summary>Запись уже была — исходное значение не перезаписано.</summary>
    Existing,
}

/// <summary>
/// Журнал отката. Исходное значение записывается только при первом изменении.
/// После успешной записи основной файл и резервная копия содержат один и тот же снимок.
/// </summary>
public sealed class RollbackJournal
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly string filePath;
    private readonly IActionLog log;

    public RollbackJournal(string filePath, IActionLog log)
    {
        this.filePath = Path.GetFullPath(filePath);
        this.log = log;
    }

    public string FilePath => filePath;
    public int Count => Snapshot().Count;

    internal IDisposable AcquireLock() => new DataFileLock(filePath);

    public IReadOnlyList<RollbackEntry> Snapshot()
    {
        using var guard = AcquireLock();
        return Load();
    }

    public RollbackEntry? Find(string kind, string target) =>
        Snapshot().FirstOrDefault(e => e.Matches(kind, target));

    public IReadOnlyList<RollbackEntry> ForOwner(string owner) =>
        Snapshot().Where(e => e.Owners.Contains(owner, StringComparer.OrdinalIgnoreCase)).ToArray();

    public RecordResult Record(RollbackEntry original, string owner) => Record(original, owner, out _);

    internal RecordResult Record(RollbackEntry original, string owner, out bool newOwner)
    {
        using var guard = AcquireLock();
        var entries = Load();
        var existing = entries.FirstOrDefault(e => e.Matches(original.Kind, original.Target));
        if (existing != null)
        {
            newOwner = AddOwner(entries, existing, owner);
            return RecordResult.Existing;
        }

        entries.Add(new RollbackEntry
        {
            Kind = original.Kind,
            Target = original.Target,
            Title = original.Title,
            Owners = new List<string> { owner },
            Data = new Dictionary<string, string?>(original.Data),
            CreatedUtc = original.CreatedUtc,
        });
        Save(entries);
        newOwner = true;
        return RecordResult.Added;
    }

    public void AddOwner(string kind, string target, string owner)
    {
        using var guard = AcquireLock();
        var entries = Load();
        var existing = entries.FirstOrDefault(e => e.Matches(kind, target));
        if (existing != null)
        {
            AddOwner(entries, existing, owner);
        }
    }

    private bool AddOwner(List<RollbackEntry> entries, RollbackEntry entry, string owner)
    {
        if (!entry.Owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
        {
            entry.Owners.Add(owner);
            Save(entries);
            return true;
        }
        return false;
    }

    public bool Remove(string kind, string target)
    {
        using var guard = AcquireLock();
        var entries = Load();
        if (entries.RemoveAll(e => e.Matches(kind, target)) == 0)
        {
            return false;
        }
        Save(entries);
        return true;
    }

    public int RemoveOwner(string kind, string target, string owner)
    {
        using var guard = AcquireLock();
        var entries = Load();
        var existing = entries.FirstOrDefault(e => e.Matches(kind, target));
        if (existing == null)
        {
            return 0;
        }
        if (existing.Owners.RemoveAll(o => o.Equals(owner, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            Save(entries);
        }
        return existing.Owners.Count;
    }

    private void Save(List<RollbackEntry> entries)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var document = new JournalDocument { Version = FormatVersion, Entries = entries };
        MirroredFile.Write(filePath, JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions));
    }

    private List<RollbackEntry> Load()
    {
        if (TryRead(filePath, out List<RollbackEntry>? loaded))
        {
            return loaded;
        }

        string backup = filePath + ".bak";
        if (TryRead(backup, out loaded))
        {
            if (File.Exists(filePath))
            {
                KeepCorrupted(filePath);
            }

            Save(loaded);
            log.Error("Журнал отката был повреждён, восстановлен из резервной копии");
            return loaded;
        }

        if (File.Exists(filePath) || File.Exists(backup))
        {
            throw new InvalidDataException("Журнал отката повреждён. Восстановите файл из исправной копии перед изменениями.");
        }

        return new List<RollbackEntry>();
    }

    private static bool TryRead(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out List<RollbackEntry>? result)
    {
        result = null;
        try
        {
            using FileStream stream = File.OpenRead(path);
            JournalDocument? document = JsonSerializer.Deserialize<JournalDocument>(stream, JsonOptions);
            if (document?.Version > FormatVersion)
            {
                throw new InvalidDataException("Журнал отката создан более новой версией Калибра. Обновите программу.");
            }
            if (document?.Version != FormatVersion || document.Entries == null ||
                document.Entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Kind) ||
                    string.IsNullOrWhiteSpace(e.Target) || e.Data == null || e.Owners == null || e.Owners.Any(string.IsNullOrWhiteSpace)))
            {
                return false;
            }

            result = document.Entries;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static void KeepCorrupted(string path)
    {
        File.Move(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class JournalDocument
    {
        public int Version { get; set; }

        public required List<RollbackEntry> Entries { get; set; }
    }
}
