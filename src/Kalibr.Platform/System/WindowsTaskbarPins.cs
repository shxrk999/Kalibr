using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

/// <summary>
/// Закреплённые значки панели задач. Открепление — глагол «Открепить от панели задач» через Shell.Application
/// для элементов AppsFolder и удаление ярлыков в «User Pinned\TaskBar». Перед этим ярлыки и раздел Taskband
/// копируются в папку данных программы для отката.
/// </summary>
public sealed class WindowsTaskbarPins : ITaskbarPins
{
    private const string TaskbandKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    private const string AppsFolder = "shell:::{4234d49b-0245-4df3-b780-3893943456e1}";
    private static readonly string[] UnpinVerbs = { "Открепить от панели задач", "Unpin from taskbar" };

    private readonly IRegistry registry;
    private readonly string backupRoot;

    public WindowsTaskbarPins(IRegistry registry, string backupRoot)
    {
        this.registry = registry;
        this.backupRoot = backupRoot;
    }

    public static string PinnedFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    public IReadOnlyList<PinnedItem> Pinned()
    {
        if (!Directory.Exists(PinnedFolder))
        {
            return Array.Empty<PinnedItem>();
        }

        return Directory.GetFiles(PinnedFolder, "*.lnk").Select(f => new PinnedItem(Path.GetFileNameWithoutExtension(f))).ToArray();
    }

    public Dictionary<string, string?> Backup()
    {
        string dir = Path.Combine(backupRoot, "taskbar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (Directory.Exists(PinnedFolder))
        {
            foreach (string file in Directory.GetFiles(PinnedFolder))
            {
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), overwrite: true);
            }
        }

        var data = new Dictionary<string, string?> { ["folder"] = dir };
        foreach (string name in registry.GetValueNames(TaskbandKey))
        {
            var value = new Dictionary<string, string?>();
            RegValueCodec.Encode(registry.GetValue(TaskbandKey, name), value);
            data["reg:" + name] = value[RegValueCodec.KindKey] + "|" + value[RegValueCodec.ValueKey];
        }

        return data;
    }

    public int UnpinAllExceptExplorer()
    {
        int count = 0;
        RunSta(() =>
        {
            Type type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell.Application недоступен");
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.Namespace(AppsFolder);
            foreach (dynamic item in folder.Items())
            {
                string name = (string)item.Name;
                if (TaskbarNames.IsExplorer(name))
                {
                    continue;
                }

                foreach (dynamic verb in item.Verbs())
                {
                    string verbName = ((string)verb.Name).Replace("&", string.Empty, StringComparison.Ordinal);
                    if (UnpinVerbs.Any(v => v.Equals(verbName, StringComparison.OrdinalIgnoreCase)))
                    {
                        verb.DoIt();
                        count++;
                        break;
                    }
                }
            }
        });

        // Ярлыки, которые остались в папке закреплённых, удаляются (кроме проводника).
        if (Directory.Exists(PinnedFolder))
        {
            foreach (string file in Directory.GetFiles(PinnedFolder, "*.lnk"))
            {
                if (!TaskbarNames.IsExplorer(Path.GetFileNameWithoutExtension(file)))
                {
                    File.Delete(file);
                    count++;
                }
            }
        }

        return count;
    }

    public void Restore(IReadOnlyDictionary<string, string?> backup)
    {
        if (backup.GetValueOrDefault("folder") is string dir && Directory.Exists(dir))
        {
            Directory.CreateDirectory(PinnedFolder);
            foreach (string file in Directory.GetFiles(dir))
            {
                File.Copy(file, Path.Combine(PinnedFolder, Path.GetFileName(file)), overwrite: true);
            }
        }

        var saved = backup.Where(p => p.Key.StartsWith("reg:", StringComparison.Ordinal)).ToDictionary(p => p.Key[4..], p => p.Value);
        foreach (string name in registry.GetValueNames(TaskbandKey).Where(n => !saved.ContainsKey(n)))
        {
            registry.DeleteValue(TaskbandKey, name);
        }

        foreach ((string name, string? encoded) in saved)
        {
            string[] parts = (encoded ?? string.Empty).Split('|', 2);
            RegValue? value = RegValueCodec.Decode(new Dictionary<string, string?>
            {
                [RegValueCodec.KindKey] = parts[0],
                [RegValueCodec.ValueKey] = parts.Length > 1 ? parts[1] : null,
            });
            if (value != null)
            {
                registry.SetValue(TaskbandKey, name, value);
            }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
        {
            throw new InvalidOperationException("Не удалось открепить значки: " + error.Message, error);
        }
    }
}
