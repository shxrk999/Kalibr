namespace Kalibr.Core.Registry;

/// <summary>
/// Доступ к реестру. Пути вида «HKLM\SOFTWARE\...», «HKCU\...», «HKU\...», «HKCR\...», всегда 64-битное представление.
/// Пустое имя — значение по умолчанию.
/// </summary>
public interface IRegistry
{
    RegValue? GetValue(string keyPath, string name);

    /// <summary>Создаёт раздел, если его нет. Если Windows не дала доступ — ChangeDeniedException.</summary>
    void SetValue(string keyPath, string name, RegValue value);

    bool DeleteValue(string keyPath, string name);

    bool KeyExists(string keyPath);

    /// <summary>Удаляет раздел, только если в нём нет ни значений, ни подразделов.</summary>
    bool DeleteKeyIfEmpty(string keyPath);

    IReadOnlyList<string> GetSubKeyNames(string keyPath);

    IReadOnlyList<string> GetValueNames(string keyPath);
}

public static class RegPath
{
    private static readonly (string Long, string Short)[] Hives =
    {
        ("HKEY_LOCAL_MACHINE", "HKLM"),
        ("HKEY_CURRENT_USER", "HKCU"),
        ("HKEY_USERS", "HKU"),
        ("HKEY_CLASSES_ROOT", "HKCR"),
    };

    /// <summary>Приводит путь к виду «HKLM\Sub\Key» без лишних разделителей.</summary>
    public static string Normalize(string keyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPath);
        string path = keyPath.Trim().Replace('/', '\\').Trim('\\');
        while (path.Contains(@"\\", StringComparison.Ordinal))
        {
            path = path.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        (string hive, string sub) = SplitRaw(path);
        foreach ((string longName, string shortName) in Hives)
        {
            if (hive.Equals(longName, StringComparison.OrdinalIgnoreCase) || hive.Equals(shortName, StringComparison.OrdinalIgnoreCase))
            {
                return sub.Length == 0 ? shortName : shortName + "\\" + sub;
            }
        }

        throw new ArgumentException($"Неизвестный корень реестра: {hive}", nameof(keyPath));
    }

    /// <summary>Разделяет нормализованный путь на корень (HKLM…) и подраздел.</summary>
    public static (string Hive, string SubKey) Split(string keyPath) => SplitRaw(Normalize(keyPath));

    public static string? Parent(string keyPath)
    {
        string path = Normalize(keyPath);
        int i = path.LastIndexOf('\\');
        return i < 0 ? null : path[..i];
    }

    /// <summary>Ключ записи для журнала отката: «раздел::имя».</summary>
    public static string ValueTarget(string keyPath, string name) => Normalize(keyPath) + "::" + name;

    public static (string KeyPath, string Name) ParseValueTarget(string target)
    {
        int i = target.LastIndexOf("::", StringComparison.Ordinal);
        if (i < 0)
        {
            throw new FormatException($"Неверная цель реестра: {target}");
        }

        return (target[..i], target[(i + 2)..]);
    }

    private static (string, string) SplitRaw(string path)
    {
        int i = path.IndexOf('\\');
        return i < 0 ? (path, string.Empty) : (path[..i], path[(i + 1)..]);
    }
}
