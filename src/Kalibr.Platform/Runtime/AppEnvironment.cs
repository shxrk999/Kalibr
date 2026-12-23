using System.Security.Principal;

namespace Kalibr.Platform.Runtime;

/// <summary>Папка данных программы и права процесса.</summary>
public static class AppEnvironment
{
    public const string AppFolderName = "Kalibr";

    /// <summary>Запущена ли программа с правами администратора.</summary>
    public static bool IsElevated
    {
        get
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// %ProgramData%\Kalibr. Если туда нельзя писать (запуск без прав администратора) —
    /// %LocalAppData%\Kalibr, чтобы журнал не пропал.
    /// </summary>
    public static string ResolveDataDirectory()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppFolderName);
        if (IsWritable(common))
        {
            return common;
        }

        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName);
        Directory.CreateDirectory(local);
        return local;
    }

    private static bool IsWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
