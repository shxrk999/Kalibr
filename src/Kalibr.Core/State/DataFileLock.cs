using System.Security.Cryptography;
using System.Text;

namespace Kalibr.Core.State;

/// <summary>Синхронная блокировка файла между запусками программы. Освобождать в том же потоке.</summary>
internal sealed class DataFileLock : IDisposable
{
    private readonly Mutex mutex;

    public DataFileLock(string path)
    {
        byte[] key = Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant());
        mutex = new Mutex(false, @"Global\Kalibr.Data." + Convert.ToHexString(SHA256.HashData(key)));
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(15)))
            {
                throw new TimeoutException("Файл данных занят другим экземпляром программы. Повторите операцию позже.");
            }
        }
        catch (AbandonedMutexException)
        {
            // Предыдущий процесс завершился. Блокировка получена, состояние будет заново прочитано с диска.
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
