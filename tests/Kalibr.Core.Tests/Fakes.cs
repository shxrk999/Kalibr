using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;

namespace Kalibr.Core.Tests;

internal sealed class FakeLog : IActionLog
{
    public List<string> Actions { get; } = new();

    public List<string> Errors { get; } = new();

    public void Action(string text) => Actions.Add(text);

    public void Service(string text)
    {
    }

    public void Error(string text, Exception? exception = null) => Errors.Add(exception == null ? text : $"{text}: {exception.Message}");
}

/// <summary>Реестр в памяти; можно закрыть раздел, как это делает Windows с разделами SYSTEM.</summary>
internal sealed class FakeRegistry : IRegistry
{
    private readonly Dictionary<string, Dictionary<string, RegValue>> keys = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> DeniedKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Exception? ReadFailure { get; set; }
    public bool IgnoreWrites { get; set; }

    public int Writes { get; private set; }

    public void AddKey(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        for (string? k = key; k != null && k.Contains('\\'); k = RegPath.Parent(k))
        {
            keys.TryAdd(k, new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase));
        }
    }

    public RegValue? GetValue(string keyPath, string name)
    {
        if (ReadFailure != null)
        {
            throw ReadFailure;
        }
        return keys.TryGetValue(RegPath.Normalize(keyPath), out var values) && values.TryGetValue(name, out RegValue? v) ? v : null;
    }

    public void SetValue(string keyPath, string name, RegValue value)
    {
        if (IgnoreWrites) return;
        string key = RegPath.Normalize(keyPath);
        if (DeniedKeys.Contains(key))
        {
            throw new ChangeDeniedException($"Windows не даёт изменить раздел {key}");
        }

        AddKey(key);
        keys[key][name] = value;
        Writes++;
    }

    public bool DeleteValue(string keyPath, string name)
    {
        if (IgnoreWrites) return false;
        Writes++;
        return keys.TryGetValue(RegPath.Normalize(keyPath), out var values) && values.Remove(name);
    }

    public bool KeyExists(string keyPath) => keys.ContainsKey(RegPath.Normalize(keyPath));

    public bool DeleteKeyIfEmpty(string keyPath)
    {
        string key = RegPath.Normalize(keyPath);
        if (!keys.TryGetValue(key, out var values) || values.Count > 0 || GetSubKeyNames(key).Count > 0)
        {
            return false;
        }

        keys.Remove(key);
        return true;
    }

    public IReadOnlyList<string> GetSubKeyNames(string keyPath)
    {
        string prefix = RegPath.Normalize(keyPath) + "\\";
        return keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !k[prefix.Length..].Contains('\\'))
                   .Select(k => k[prefix.Length..]).ToArray();
    }

    public IReadOnlyList<string> GetValueNames(string keyPath) =>
        keys.TryGetValue(RegPath.Normalize(keyPath), out var values) ? values.Keys.ToArray() : Array.Empty<string>();
}

internal sealed class FakeServices : IServiceManager
{
    public Dictionary<string, ServiceState> States { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Denied { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ServiceState? Get(string name) => States.TryGetValue(name, out ServiceState? s) ? s : null;

    public void SetStart(string name, ServiceStart start, bool delayedAutoStart)
    {
        if (Denied.Contains(name))
        {
            throw new ChangeDeniedException($"Нет доступа к службе {name}");
        }

        States[name] = States[name] with { Start = start, DelayedAutoStart = delayedAutoStart };
    }

    public void Stop(string name, TimeSpan timeout) => States[name] = States[name] with { Running = false };

    public void Start(string name, TimeSpan timeout) => States[name] = States[name] with { Running = true };
}

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kalibr-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
