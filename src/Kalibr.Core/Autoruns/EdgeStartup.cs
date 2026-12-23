using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;

namespace Kalibr.Core.Autoruns;

public enum EdgeStartupTarget { Service, LogonTask }

public interface IEdgeStartupPolicy
{
    bool Exists(EdgeStartupTarget target);
    void Register(EdgeStartupTarget target);
    void Remove(EdgeStartupTarget target);
}

public interface IEdgeTaskLookup
{
    string? FindCurrentLogonTask();
}

public static class EdgeStartup
{
    public const string CoreTask = @"\MicrosoftEdgeUpdateTaskMachineCore";

    public static bool IsCoreTask(string path) =>
        path.Equals(CoreTask, StringComparison.OrdinalIgnoreCase) ||
        (path.StartsWith(CoreTask, StringComparison.OrdinalIgnoreCase) &&
         path.Length == CoreTask.Length + 38 && Guid.TryParseExact(path.AsSpan(CoreTask.Length), "B", out _));

    public static EdgeStartupTarget? Target(AutorunEntry entry)
    {
        if (entry.Kind == AutorunKind.Service && entry.Key.Equals("edgeupdate", StringComparison.OrdinalIgnoreCase))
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

    public static bool WasEnabled(RollbackEntry saved) => saved.Kind switch
    {
        ServiceDisableChange.KindName => saved.Data["start"] == "2",
        TaskDisableChange.KindName => saved.Data["enabled"] == "1",
        _ => throw new InvalidOperationException("Неизвестный тип записи автозагрузки."),
    };
}

public sealed class EdgePolicyChange(IEdgeStartupPolicy policy, EdgeStartupTarget target) : IChange
{
    public const string KindName = "edge-startup";
    public string Kind => KindName;
    public string Target => target.ToString();
    public string Title => $"Сохранение настроек автозагрузки Edge Update ({EdgeStartup.TaskPath(target)})";
    public bool IsApplied() => policy.Exists(target);
    public RollbackEntry Capture() => new() { Kind = Kind, Target = Target, Title = Title };
    public bool IsUnchanged(RollbackEntry before) => !policy.Exists(target);
    public void Apply()
    {
        policy.Register(target);
        if (!policy.Exists(target))
            throw new InvalidOperationException("Планировщик не подтвердил создание задания Kalibr.");
    }
    public string DescribeCurrent() => IsApplied() ? "включено" : "выключено";
    public string DescribeTarget() => "включено";
}

public sealed class EdgePolicyRestorer(IEdgeStartupPolicy policy) : IRestorer
{
    public string Kind => EdgePolicyChange.KindName;
    public void Restore(RollbackEntry entry)
    {
        var target = Enum.Parse<EdgeStartupTarget>(entry.Target);
        policy.Remove(target);
        if (policy.Exists(target))
            throw new InvalidOperationException("Не удалось отменить сохранение настроек Edge Update.");
    }
}
