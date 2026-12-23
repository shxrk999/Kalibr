using System.Security.Principal;
using Kalibr.Core.Autoruns;

namespace Kalibr.Platform.Autoruns;

/// <summary>Два независимых задания с фиксированными действиями. Путь к переносимому EXE не используется.</summary>
public sealed class WindowsEdgeStartupPolicy : IEdgeStartupPolicy
{
    private const int LogonS4U = 2;
    private const int CreateOnly = 2;
    private const int TimeTrigger = 1;
    private const int EventTrigger = 0;
    private const int Exec = 0;
    private const string Author = "Kalibr";
    private static readonly string Host = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    // В действие не подставляются данные журнала, строки из UI или текст из реестра.
    private const string ServiceCheck = """
        $ErrorActionPreference='Stop'
        if ([Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\edgeupdate','Start',0) -eq 2) {
            & ([IO.Path]::Combine([Environment]::SystemDirectory,'sc.exe')) config edgeupdate start= demand
            exit $LASTEXITCODE
        }
        """;

    // После обновления у MachineCore может измениться GUID. Задачи MachineUA не относятся к автозагрузке.
    private const string TaskCheck = """
        $ErrorActionPreference='Stop'
        $scheduler=[Activator]::CreateInstance([Type]::GetTypeFromProgID('Schedule.Service'))
        $scheduler.Connect()
        $list=$scheduler.GetFolder('\').GetTasks(1)
        for ($i=1; $i -le $list.Count; $i++) {
            $job=$list.Item($i)
            if (!$job.Enabled -or $job.Name -notmatch '^MicrosoftEdgeUpdateTaskMachineCore(\{[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\})?$') { continue }
            $def=$job.Definition
            if ($def.Actions.Count -ne 1 -or $def.Actions.Item(1).Type -ne 0) { continue }
            if ([IO.Path]::GetFileName($def.Actions.Item(1).Path.Trim([char]34)) -ne 'MicrosoftEdgeUpdate.exe') { continue }
            for ($n=1; $n -le $def.Triggers.Count; $n++) {
                if ($def.Triggers.Item($n).Type -in 8,9) { $job.Enabled=$false; break }
            }
        }
        """;

    public static string Arguments(EdgeStartupTarget target)
    {
        string check = target switch
        {
            EdgeStartupTarget.Service => ServiceCheck,
            EdgeStartupTarget.LogonTask => TaskCheck,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        return "-NoLogo -NoProfile -NonInteractive -Command \"" + check.ReplaceLineEndings("\r\n") + "\"";
    }

    private static dynamic Connect()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Планировщик заданий недоступен."))!;
        scheduler.Connect();
        return scheduler;
    }

    private static dynamic? Find(EdgeStartupTarget target)
    {
        string path = EdgeStartup.TaskPath(target);
        dynamic folder = Connect().GetFolder(@"\");
        dynamic task;
        try { task = folder.GetTask(path[1..]); }
        catch (FileNotFoundException) { return null; }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80070002)) { return null; }
        dynamic definition = task.Definition;
        if (definition.RegistrationInfo.Author != Author || definition.Actions.Count != 1 ||
            definition.Actions[1].Type != Exec ||
            !Host.Equals((string)definition.Actions[1].Path, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(((string)definition.Actions[1].Arguments).ReplaceLineEndings(), Arguments(target).ReplaceLineEndings(), StringComparison.Ordinal))
            throw new InvalidOperationException($"Задание {path} принадлежит другой программе или изменено. Проверьте его в Планировщике.");
        return task;
    }

    public bool Exists(EdgeStartupTarget target)
    {
        dynamic? job = Find(target);
        if (job == null) return false;
        if (!job.Enabled || job.Definition.Triggers.Count < 1 || !job.Definition.Triggers[1].Enabled)
            throw new InvalidOperationException($"Задание {EdgeStartup.TaskPath(target)} отключено в Планировщике.");
        return true;
    }

    public void Register(EdgeStartupTarget target)
    {
        dynamic scheduler = Connect();
        using var identity = WindowsIdentity.GetCurrent();
        dynamic definition = CreateDefinition(scheduler, target, identity.Name);
        scheduler.GetFolder(@"\").RegisterTaskDefinition(EdgeStartup.TaskPath(target)[1..], definition, CreateOnly,
            identity.Name, null, LogonS4U, null);
    }

    internal static dynamic CreateDefinition(dynamic scheduler, EdgeStartupTarget target, string user)
    {
        dynamic definition = scheduler.NewTask(0);
        definition.RegistrationInfo.Author = Author;
        definition.RegistrationInfo.Description = target == EdgeStartupTarget.Service
            ? "Калибр возвращает ручной запуск edgeupdate. Для отмены включите службу в разделе «Автозагрузка»."
            : "Калибр отключает автозапуск Microsoft Edge Update MachineCore. Для отмены включите задачу в разделе «Автозагрузка».";
        definition.Principal.UserId = user;
        definition.Principal.LogonType = LogonS4U;
        definition.Principal.RunLevel = 1;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.StartWhenAvailable = true;
        definition.Settings.ExecutionTimeLimit = "PT1M";
        dynamic timer = definition.Triggers.Create(TimeTrigger);
        timer.StartBoundary = DateTime.UtcNow.AddMinutes(5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        timer.Repetition.Interval = "PT5M";
        if (target == EdgeStartupTarget.Service)
        {
            dynamic trigger = definition.Triggers.Create(EventTrigger);
            trigger.Subscription = "<QueryList><Query Id='0' Path='System'><Select Path='System'>*[System[Provider[@Name='Service Control Manager'] and EventID=7040] and EventData[Data[@Name='param4']='edgeupdate']]</Select></Query></QueryList>";
        }
        dynamic action = definition.Actions.Create(Exec);
        action.Path = Host;
        action.WorkingDirectory = Environment.SystemDirectory;
        action.Arguments = Arguments(target);
        return definition;
    }

    public void Remove(EdgeStartupTarget target)
    {
        dynamic? job = Find(target);
        if (job == null) return;
        job.Enabled = false;
        if (job.State == 4) job.Stop(0);
        Connect().GetFolder(@"\").DeleteTask(EdgeStartup.TaskPath(target)[1..], 0);
    }
}
