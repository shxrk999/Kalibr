namespace Kalibr.Core.Safety;

/// <summary>
/// Проверка путей перед удалением: пустая переменная окружения не должна превратить путь в корень диска
/// или в системную папку.
/// </summary>
public static class SafePath
{
    /// <summary>
    /// Склеивает базовую папку и части пути. Возвращает null, если база пустая или не абсолютная,
    /// или если результат выходит за пределы базы.
    /// </summary>
    public static string? Combine(string? baseDir, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathFullyQualified(baseDir))
        {
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));
        string combined = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(new[] { root }.Concat(parts).ToArray())));
        bool inside = combined.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                      combined.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + "\\", StringComparison.OrdinalIgnoreCase);
        return inside ? combined : null;
    }

    /// <summary>Можно ли очищать эту папку (не корень диска, не системная папка, не профиль целиком).</summary>
    public static bool IsSafeToClean(string? path, out string reason) =>
        IsSafeToClean(path, DefaultForbidden(), out reason);

    /// <summary>Перед обходом и изменением прав проверяем сам объект и каждую папку до корня.</summary>
    public static bool IsDirectPath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            for (string? part = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); part != null; part = Path.GetDirectoryName(part))
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Рекурсивное изменение прав допустимо только для полностью проверенного дерева без ссылок.</summary>
    public static bool CanChangeTreePermissions(string path)
    {
        if (!IsSafeToClean(path, out _) || !IsDirectPath(path))
        {
            return false;
        }
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
            return !new DirectoryInfo(path).EnumerateFileSystemInfos("*", options)
                .Any(item => item.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool IsSafeToClean(string? path, IEnumerable<string> forbidden, out string reason)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Пустой путь";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            reason = "Путь не абсолютный";
            return false;
        }

        string full = Path.GetFullPath(path).TrimEnd('\\');
        string root = (Path.GetPathRoot(full) ?? string.Empty).TrimEnd('\\');
        if (full.Length <= root.Length)
        {
            reason = "Корень диска";
            return false;
        }

        foreach (string f in forbidden)
        {
            if (string.IsNullOrWhiteSpace(f))
            {
                continue;
            }

            if (full.Equals(Path.GetFullPath(f).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                reason = "Системная папка";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    private static IEnumerable<string> DefaultForbidden()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return windows;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.System);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        yield return profile;
        if (!string.IsNullOrEmpty(profile))
        {
            string? users = Path.GetDirectoryName(profile);
            if (users != null)
            {
                yield return users;
            }
        }

        if (!string.IsNullOrEmpty(windows))
        {
            yield return Path.Combine(windows, "WinSxS");
            yield return Path.Combine(windows, "System32", "drivers");
        }
    }
}
