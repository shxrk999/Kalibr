using System.Diagnostics;
using System.Runtime.InteropServices;
using Kalibr.Core.Autoruns;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;

namespace Kalibr.Platform.Autoruns;

/// <summary>
/// Сбор записей автозагрузки: Run и Run32 (StartupApproved), папки автозагрузки, задачи с триггерами
/// «при входе» и «при запуске» (кроме \Microsoft\Windows\), автоматические службы сторонних программ, фоновая работа Edge.
/// Только чтение.
/// </summary>
public sealed class AutorunScanner
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private const int TaskTriggerBoot = 8;
    private const int TaskTriggerLogon = 9;
    private const int TaskActionExec = 0;

    private readonly IRegistry registry;
    private readonly IServiceManager services;

    public AutorunScanner(IRegistry registry, IServiceManager services)
    {
        this.registry = registry;
        this.services = services;
    }

    /// <summary>Видимые записи; extraServices — службы, которые программа сама перевела в «Вручную».</summary>
    public IReadOnlyList<AutorunEntry> Scan(IEnumerable<string> extraServices, List<string>? warnings = null)
    {
        var list = new List<AutorunEntry>();
        void Safe(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warnings?.Add($"{what}: {ex.Message}");
            }
        }

        Safe("Реестр", () => list.AddRange(RunEntries()));
        Safe("Папки автозагрузки", () => list.AddRange(FolderEntries()));
        Safe("Задачи", () => list.AddRange(TaskEntries()));
        Safe("Службы", () => list.AddRange(ServiceEntries(extraServices)));
        Safe("Microsoft Edge", () => list.AddRange(EdgeEntries()));
        return list.Where(e => !AutorunRules.IsHidden(e)).OrderBy(e => e.Kind).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private IEnumerable<AutorunEntry> RunEntries()
    {
        (string Run, string Approved, string Scope)[] sources =
        {
            (@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", $@"HKCU\{Approved}\Run", "HKCU"),
            (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", $@"HKLM\{Approved}\Run", "HKLM"),
            (@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", $@"HKLM\{Approved}\Run32", "HKLM 32"),
            (@"HKCU\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", $@"HKCU\{Approved}\Run32", "HKCU 32"),
        };
        foreach ((string run, string approved, string scope) in sources)
        {
            foreach (string name in registry.GetValueNames(run).Where(n => n.Length > 0))
            {
                string command = registry.GetValue(run, name)?.Data as string ?? string.Empty;
                (string program, string company) = Describe(command, name);
                yield return new AutorunEntry
                {
                    Id = $"reg:{run}::{name}",
                    Kind = AutorunKind.Registry,
                    Name = program,
                    Command = command,
                    IsEnabled = AutorunRules.IsApprovedEnabled(registry.GetValue(approved, name)?.Data as byte[]),
                    IsMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),
                    Location = $"{run} ({scope})",
                    Key = run,
                    ValueName = name,
                    ApprovedKey = approved,
                    Company = company,
                };
            }
        }
    }

    private IEnumerable<AutorunEntry> FolderEntries()
    {
        (string Folder, string Approved)[] sources =
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), $@"HKCU\{Approved}\StartupFolder"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), $@"HKLM\{Approved}\StartupFolder"),
        };
        foreach ((string folder, string approved) in sources)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            foreach (string file in Directory.GetFiles(folder).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                string fileName = Path.GetFileName(file);
                string command = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) ?? file : file;
                (string program, string company) = Describe(command, Path.GetFileNameWithoutExtension(file));
                yield return new AutorunEntry
                {
                    Id = $"folder:{approved}::{fileName}",
                    Kind = AutorunKind.StartupFolder,
                    Name = program,
                    Command = command,
                    IsEnabled = AutorunRules.IsApprovedEnabled(registry.GetValue(approved, fileName)?.Data as byte[]),
                    IsMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),
                    Location = file,
                    Key = folder,
                    ValueName = fileName,
                    ApprovedKey = approved,
                    Company = company,
                };
            }
        }
    }

    internal static IEnumerable<AutorunEntry> TaskEntries()
    {
        Type type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Планировщик недоступен");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        var result = new List<AutorunEntry>();
        Walk(service.GetFolder("\\"), result);
        return result;
    }

    private static void Walk(dynamic folder, List<AutorunEntry> result)
    {
        string path = (string)folder.Path;
        if (path.StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (dynamic task in folder.GetTasks(1))
        {
            try
            {
                dynamic definition = task.Definition;
                bool startup = false;
                foreach (dynamic trigger in definition.Triggers)
                {
                    int t = (int)trigger.Type;
                    startup |= t is TaskTriggerBoot or TaskTriggerLogon;
                }

                if (!startup)
                {
                    continue;
                }

                string command = string.Empty;
                foreach (dynamic action in definition.Actions)
                {
                    if ((int)action.Type == TaskActionExec)
                    {
                        string exe = (string)action.Path;
                        string args = (string?)action.Arguments ?? string.Empty;
                        command = (exe.Contains(' ') && !exe.StartsWith('"') ? $"\"{exe}\"" : exe) + (args.Length > 0 ? " " + args : string.Empty);
                        break;
                    }
                }

                string taskPath = (string)task.Path;
                (string program, string company) = Describe(command, (string)task.Name);
                string author = string.Empty;
                try
                {
                    author = (string?)definition.RegistrationInfo.Author ?? string.Empty;
                }
                catch (COMException)
                {
                }

                result.Add(new AutorunEntry
                {
                    Id = "task:" + taskPath,
                    Kind = AutorunKind.Task,
                    Name = TaskName((string)task.Name, program),
                    Command = command,
                    IsEnabled = (bool)task.Enabled,
                    IsMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || author.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),
                    Location = taskPath,
                    Key = taskPath,
                    ValueName = (string)task.Name,
                    Company = company,
                });
            }
            catch (COMException)
            {
                // Задачу нельзя прочитать — пропускаем.
            }
        }

        foreach (dynamic sub in folder.GetFolders(0))
        {
            Walk(sub, result);
        }
    }

    private IEnumerable<AutorunEntry> ServiceEntries(IEnumerable<string> extraServices)
    {
        const string root = @"HKLM\SYSTEM\CurrentControlSet\Services";
        var extra = new HashSet<string>(extraServices, StringComparer.OrdinalIgnoreCase);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string name in registry.GetSubKeyNames(root))
        {
            string key = root + "\\" + name;
            int start = registry.GetValue(key, "Start")?.Data is int s ? s : -1;
            int svcType = registry.GetValue(key, "Type")?.Data is int t ? t : 0;
            bool ourDisabled = extra.Contains(name);
            bool edge = EdgeStartup.IsUpdateService(name);
            if ((start != (int)ServiceStart.Automatic && !ourDisabled && !edge) || (svcType & 0x30) == 0 || (svcType & 0x40) != 0)
            {
                continue; // Службы Edge Update также видны в ручном и отключённом режиме.
            }

            string imagePath = registry.GetValue(key, "ImagePath")?.Data as string ?? string.Empty;
            string? exe = AutorunRules.ExecutableOf(imagePath);
            if (exe == null || exe.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ||
                exe.StartsWith(@"\SystemRoot", StringComparison.OrdinalIgnoreCase) || exe.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ServiceState? state = services.Get(name);
            if (state == null)
            {
                continue;
            }

            (_, string company) = Describe(imagePath, name);
            yield return new AutorunEntry
            {
                Id = "svc:" + name,
                Kind = AutorunKind.Service,
                Name = edge && !state.DisplayName.Contains($"({name})", StringComparison.OrdinalIgnoreCase)
                    ? $"{state.DisplayName} ({name})" : state.DisplayName,
                Command = imagePath,
                StartType = state.Start,
                IsEnabled = edge ? state.Start != ServiceStart.Disabled || state.Running || state.PausedOrPending
                    : state.Start == ServiceStart.Automatic,
                IsMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),
                Location = $"Служба {name}",
                Key = name,
                ValueName = name,
                Company = company,
            };
        }
    }

    private IEnumerable<AutorunEntry> EdgeEntries()
    {
        string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
        if (!File.Exists(edge))
        {
            yield break;
        }

        foreach ((string policy, string title) in new[] { ("StartupBoostEnabled", "Microsoft Edge — ускорение запуска"), ("BackgroundModeEnabled", "Microsoft Edge — работа в фоне после закрытия") })
        {
            bool enabled = registry.GetValue(AutorunChanges.EdgePolicyKey, policy)?.Data is not int v || v != 0;
            yield return new AutorunEntry
            {
                Id = "edge:" + policy,
                Kind = AutorunKind.Edge,
                Name = title,
                Command = edge,
                IsEnabled = enabled,
                IsMicrosoft = true,
                Location = $@"{AutorunChanges.EdgePolicyKey}\{policy}",
                Key = AutorunChanges.EdgePolicyKey,
                ValueName = policy,
                Company = "Microsoft Corporation",
            };
        }
    }

    /// <summary>Описание и издатель файла из ресурсов версии.</summary>
    private static (string Program, string Company) Describe(string command, string fallback)
    {
        string? exe = AutorunRules.ExecutableOf(command);
        if (exe != null && File.Exists(exe))
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
                string description = info.FileDescription?.Trim() ?? string.Empty;
                return (description.Length > 0 ? description : fallback, info.CompanyName?.Trim() ?? string.Empty);
            }
            catch (FileNotFoundException)
            {
            }
        }

        return (fallback, string.Empty);
    }

    /// <summary>Описание программы задачи; если его нет — имя задачи без GUID в фигурных скобках.</summary>
    private static string TaskName(string taskName, string program)
    {
        if (!program.Equals(taskName, StringComparison.Ordinal) && program.Length > 0)
        {
            return program;
        }

        string clean = System.Text.RegularExpressions.Regex.Replace(taskName, @"\{[0-9A-Fa-f-]{36}\}", string.Empty).Trim();
        return clean.Length > 0 ? clean : taskName;
    }

    /// <summary>Цель ярлыка через WScript.Shell.</summary>
    private static string? ShortcutTarget(string lnk)
    {
        try
        {
            Type? type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null)
            {
                return null;
            }

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic link = shell.CreateShortcut(lnk);
            string target = (string)link.TargetPath;
            string args = (string)link.Arguments;
            if (string.IsNullOrEmpty(target))
            {
                return null;
            }

            return (target.Contains(' ') ? $"\"{target}\"" : target) + (args.Length > 0 ? " " + args : string.Empty);
        }
        catch (COMException)
        {
            return null;
        }
    }
}
