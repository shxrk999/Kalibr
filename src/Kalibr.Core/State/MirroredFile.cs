namespace Kalibr.Core.State;

/// <summary>Обе копии содержат последний сохранённый снимок. Вызывается под DataFileLock.</summary>
internal static class MirroredFile
{
    public static void Write(string path, byte[] contents)
    {
        string backup = path + ".bak";
        string primaryTemp = path + ".tmp";
        string backupTemp = backup + ".tmp";
        WriteTemp(primaryTemp, contents);
        WriteTemp(backupTemp, contents);

        // Пока основной файл цел, читатели используют именно его. Сбой резервирования
        // должен остановить запись до публикации основного файла и изменения Windows.
        string? previous = File.Exists(backup) ? backup + ".previous" : null;
        if (previous != null)
        {
            File.Replace(backupTemp, backup, previous);
        }
        else
        {
            File.Move(backupTemp, backup);
        }
        try
        {
            Publish(primaryTemp, path);
        }
        catch
        {
            // Например, файл открыт другой программой без разрешения на замену.
            // Не оставляем в .bak запись о несостоявшемся изменении.
            if (previous != null) File.Replace(previous, backup, null);
            else File.Delete(backup);
            throw;
        }
        if (previous != null)
        {
            // Оба снимка уже сохранены. Занятый временный файл не отменяет запись.
            try { File.Delete(previous); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void WriteTemp(string path, byte[] contents)
    {
        // Не пишем по оставшейся после сбоя ссылке.
        if (File.Exists(path)) File.Delete(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(contents);
        stream.Flush(flushToDisk: true);
    }

    private static void Publish(string source, string destination)
    {
        if (File.Exists(destination))
        {
            File.Replace(source, destination, null);
        }
        else
        {
            File.Move(source, destination);
        }
    }
}
