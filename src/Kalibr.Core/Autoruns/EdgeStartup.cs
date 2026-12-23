using Kalibr.Core.Rollback;

namespace Kalibr.Core.Autoruns;

public enum EdgeStartupTarget { Service, LogonTask }

/// <summary>Только удаление заданий, созданных версией 0.9.2.</summary>
public interface ILegacyEdgeTasks
{
    bool Exists(EdgeStartupTarget target);
    void Remove(EdgeStartupTarget target);
}

public interface IEdgeTaskLookup
{
    string? FindCurrentLogonTask();
}

public static class EdgeStartup
{
    public const string CoreTask = @"\MicrosoftEdgeUpdateTaskMachineCore";

    public static bool IsUpdateService(string name) =>
        name.Equals("edgeupdate", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("edgeupdatem", StringComparison.OrdinalIgnoreCase);

    public static bool IsCoreTask(string path) =>
        path.Equals(CoreTask, StringComparison.OrdinalIgnoreCase) ||
        (path.StartsWith(CoreTask, StringComparison.OrdinalIgnoreCase) &&
         path.Length == CoreTask.Length + 38 && Guid.TryParseExact(path.AsSpan(CoreTask.Length), "B", out _));

    public static EdgeStartupTarget? Target(AutorunEntry entry)
    {
        if (entry.Kind == AutorunKind.Service && IsUpdateService(entry.Key))
            return EdgeStartupTarget.Service;
        if (entry.Kind == AutorunKind.Task && IsCoreTask(entry.Key) &&
            string.Equals(Path.GetFileName(AutorunRules.ExecutableOf(entry.Command)), "MicrosoftEdgeUpdate.exe", StringComparison.OrdinalIgnoreCase))
            return EdgeStartupTarget.LogonTask;
        return null;
    }

    public static string TaskPath(EdgeStartupTarget target) => target switch
    {
        EdgeStartupTarget.Service => @"\Kalibr - Edge Update service",
        EdgeStartupTarget.LogonTask => @"\Kalibr - Edge Update logon",
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

}

public sealed class LegacyEdgeTaskRestorer(ILegacyEdgeTasks tasks) : IRestorer
{
    public const string KindName = "edge-startup";
    public string Kind => KindName;
    public void Restore(RollbackEntry entry)
    {
        var target = Enum.Parse<EdgeStartupTarget>(entry.Target);
        tasks.Remove(target);
        if (tasks.Exists(target))
            throw new InvalidOperationException("Не удалось удалить прежнее задание Калибра для Edge Update.");
    }
}
