using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using Kalibr.Core.Changes;
using Kalibr.Core.Gpu;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

/// <summary>Задачи планировщика через COM Task Scheduler 2.0 (Schedule.Service).</summary>
public sealed class WindowsScheduledTasks : IScheduledTasks, Kalibr.Core.Gpu.ILogonTasks, Core.Autoruns.IEdgeTaskLookup
{
    // Константы Task Scheduler 2.0 (taskschd.h): TASK_TRIGGER_LOGON = 9, TASK_ACTION_EXEC = 0,
    // TASK_CREATE = 2, TASK_LOGON_INTERACTIVE_TOKEN = 3, TASK_RUNLEVEL_HIGHEST = 1.
    private const int TriggerLogon = 9;
    private const int ActionExec = 0;
    private const int CreateOnly = 2;
    private const int LogonInteractiveToken = 3;
    private const int RunLevelHighest = 1;

    public bool Exists(string path) => Find(path) != null;

    public string? FindCurrentLogonTask() => Autoruns.AutorunScanner.TaskEntries()
        .SingleOrDefault(e => e.EdgeTarget == Core.Autoruns.EdgeStartupTarget.LogonTask)?.Key;

    public LogonTaskStatus Check(string path, string executable, string arguments)
    {
        dynamic? task = Find(path);
        if (task == null)
        {
            return LogonTaskStatus.Missing;
        }
        dynamic definition = task.Definition;
        if (definition.Actions.Count != 1 || definition.Triggers.Count != 1)
        {
            return LogonTaskStatus.Different;
        }
        dynamic action = definition.Actions[1];
        dynamic trigger = definition.Triggers[1];
        if (action.Type != ActionExec || trigger.Type != TriggerLogon ||
            !string.Equals(((string)action.Path).Trim('"'), executable, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(((string?)action.Arguments)?.Trim(), arguments.Trim(), StringComparison.Ordinal))
        {
            return LogonTaskStatus.Different;
        }
        return task.Enabled && trigger.Enabled ? LogonTaskStatus.Ready : LogonTaskStatus.Disabled;
    }

    /// <summary>Задача при входе текущего пользователя, с наивысшими правами (программе нужны права администратора).</summary>
    public void RegisterAtLogon(string path, string executable, string arguments, string description)
    {
        try
        {
            dynamic service = Connect();
            int slash = path.LastIndexOf('\\');
            dynamic folder = service.GetFolder(slash <= 0 ? "\\" : path[..slash]);
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;

            dynamic definition = service.NewTask(0);
            definition.RegistrationInfo.Description = description;
            definition.RegistrationInfo.Author = "Калибр";
            definition.Principal.UserId = user;
            definition.Principal.LogonType = LogonInteractiveToken;
            definition.Principal.RunLevel = RunLevelHighest;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT2M";
            definition.Settings.StartWhenAvailable = true;

            dynamic trigger = definition.Triggers.Create(TriggerLogon);
            trigger.UserId = user;
            trigger.Delay = "PT20S"; // драйвер видеокарты успевает запуститься

            dynamic action = definition.Actions.Create(ActionExec);
            action.Path = executable;
            action.Arguments = arguments;

            folder.RegisterTaskDefinition(path[(slash + 1)..], definition, CreateOnly, null, null, LogonInteractiveToken, null);
        }
        catch (COMException ex) when (ex.HResult == ErrorAccessDenied)
        {
            throw new ChangeDeniedException($"Windows не даёт создать задачу {path}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт создать задачу {path}", ex);
        }
    }

    public void Delete(string path)
    {
        dynamic service = Connect();
        int slash = path.LastIndexOf('\\');
        dynamic folder = service.GetFolder(slash <= 0 ? "\\" : path[..slash]);
        folder.DeleteTask(path[(slash + 1)..], 0);
    }

    private static dynamic Connect()
    {
        Type type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Планировщик заданий недоступен");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    private const int ErrorFileNotFound = unchecked((int)0x80070002);
    private const int ErrorPathNotFound = unchecked((int)0x80070003);
    private const int ErrorAccessDenied = unchecked((int)0x80070005);

    public bool? GetEnabled(string path)
    {
        try
        {
            dynamic? task = Find(path);
            return task == null ? null : (bool)task.Enabled;
        }
        catch (COMException ex) when (ex.HResult == ErrorAccessDenied)
        {
            throw new ChangeDeniedException($"Windows не даёт прочитать задачу {path}", ex);
        }
    }

    public void SetEnabled(string path, bool enabled)
    {
        try
        {
            dynamic task = Find(path) ?? throw new InvalidOperationException($"Задача {path} не найдена");
            task.Enabled = enabled;
        }
        catch (COMException ex) when (ex.HResult == ErrorAccessDenied)
        {
            throw new ChangeDeniedException($"Windows не даёт изменить задачу {path}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт изменить задачу {path}", ex);
        }
    }

    private static dynamic? Find(string path)
    {
        dynamic service = Connect();
        int slash = path.LastIndexOf('\\');
        string folderPath = slash <= 0 ? "\\" : path[..slash];
        string name = path[(slash + 1)..];
        try
        {
            dynamic folder = service.GetFolder(folderPath);
            return folder.GetTask(name);
        }
        catch (COMException ex) when (ex.HResult is ErrorFileNotFound or ErrorPathNotFound)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }
}

/// <summary>Журналы событий через EventLogConfiguration.</summary>
public sealed class WindowsEventLogs : IEventLogs
{
    public bool? GetEnabled(string name)
    {
        try
        {
            using var config = new EventLogConfiguration(name);
            return config.IsEnabled;
        }
        catch (EventLogNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт прочитать журнал {name}", ex);
        }
    }

    public void SetEnabled(string name, bool enabled)
    {
        try
        {
            using var config = new EventLogConfiguration(name);
            config.IsEnabled = enabled;
            config.SaveChanges();
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт изменить журнал {name}", ex);
        }
    }
}
