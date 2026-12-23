using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Kalibr.Core.Autoruns;

namespace Kalibr.Platform.Autoruns;

/// <summary>Удаление двух заданий 0.9.2 без запуска команд из Планировщика.</summary>
public sealed class WindowsLegacyEdgeTasks : ILegacyEdgeTasks
{
    private static readonly string Host = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    // SHA-256 аргументов версии 0.9.2 в UTF-8 после нормализации переводов строк.
    internal static bool Matches(EdgeStartupTarget target, string? author, string? path, string? arguments)
    {
        if (author != "Kalibr" || !Host.Equals(path, StringComparison.OrdinalIgnoreCase) || arguments == null)
            return false;
        string expected = target switch
        {
            EdgeStartupTarget.Service => "E86E23AF042D740D8DA564A604157B419E6D1CBF4DEAAA16551E377279D46C67",
            EdgeStartupTarget.LogonTask => "F005AFC5DCC1BF1A1C597D76C31EDB0B7275347ABFE3AC7E1DCA466EF7BD4E60",
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(arguments.ReplaceLineEndings("\n")))) == expected;
    }

    private static dynamic Root()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Планировщик заданий недоступен."))!;
        scheduler.Connect();
        return scheduler.GetFolder(@"\");
    }

    private static dynamic? Find(dynamic folder, EdgeStartupTarget target)
    {
        string path = EdgeStartup.TaskPath(target);
        dynamic task;
        try { task = folder.GetTask(path[1..]); }
        catch (FileNotFoundException) { return null; }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002)) { return null; }
        dynamic definition = task.Definition;
        if (definition.Actions.Count != 1 || definition.Actions[1].Type != 0 ||
            !Matches(target, (string?)definition.RegistrationInfo.Author, (string?)definition.Actions[1].Path,
                (string?)definition.Actions[1].Arguments))
            throw new InvalidOperationException($"Задание {path} отличается от задания Калибра 0.9.2 и оставлено без изменений.");
        return task;
    }

    public bool Exists(EdgeStartupTarget target) => Find(Root(), target) != null;

    public void Remove(EdgeStartupTarget target)
    {
        dynamic folder = Root();
        dynamic? job = Find(folder, target);
        if (job == null) return;
        job.Enabled = false;
        if (job.State == 4) job.Stop(0);
        folder.DeleteTask(EdgeStartup.TaskPath(target)[1..], 0);
    }
}
