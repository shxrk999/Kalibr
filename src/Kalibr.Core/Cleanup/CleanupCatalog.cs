using Kalibr.Core.Safety;

namespace Kalibr.Core.Cleanup;

/// <summary>Пункт очистки системы.</summary>
public sealed record CleanupItem(string Id, string Title, string Description, bool DefaultChecked, bool Dangerous, string? Warning = null);

/// <summary>Пункты очистки: безопасные отмечены, опасные выделены и не отмечены.</summary>
public static class CleanupCatalog
{
    public const string Temp = "temp";
    public const string Reports = "reports";
    public const string UpdateCache = "update-cache";
    public const string Caches = "caches";
    public const string RecycleBin = "recycle-bin";
    public const string StoreCache = "store-cache";
    public const string ComponentStore = "component-store";
    public const string ResetBase = "reset-base";
    public const string Prefetch = "prefetch";
    public const string WindowsOld = "windows-old";
    public const string RestorePoints = "restore-points";
    public const string Hibernation = "hibernation";
    public const string Downloads = "downloads";

    public static IReadOnlyList<CleanupItem> All { get; } = new CleanupItem[]
    {
        new(Temp, "Временные файлы пользователя и Windows", "Папки TEMP пользователя и Windows. Занятые файлы пропускаются.", true, false),
        new(Reports, "Отчёты об ошибках, дампы и журналы", "Отчёты об ошибках, дампы памяти, LiveKernelReports, журналы Windows\\Logs.", true, false),
        new(UpdateCache, "Кэш загрузок Центра обновления", "SoftwareDistribution\\Download. Служба обновлений останавливается на время очистки; Windows запустит её сама, когда понадобится.", true, false),
        new(Caches, "Кэши шейдеров, Chrome и Steam", "Кэши шейдеров NVIDIA, AMD, DirectX и Steam, кэш Chrome, htmlcache Steam. Steam перед этим закрывается. Первые запуски игр могут подтормаживать, пока кэш создаётся заново.", true, false),
        new(RecycleBin, "Корзина", "Очистить корзину на всех дисках.", true, false),
        new(StoreCache, "Кэш Microsoft Store", "Сброс кэша Store (wsreset). После него откроется окно Store.", true, false),
        new(ComponentStore, "Очистка хранилища компонентов", "DISM /StartComponentCleanup — удаляет старые версии обновлённых компонентов. Может занять до 30 минут.", true, false),
        new(ResetBase, "Окончательная очистка компонентов (/ResetBase)", "После неё нельзя удалить уже установленные обновления.", false, true, "Установленные обновления нельзя будет удалить."),
        new(Prefetch, "Prefetch", "Первые запуски программ после очистки будут чуть дольше.", false, true),
        new(WindowsOld, "Windows.old", "Папка предыдущей версии Windows.", false, true, "Вернуться к прошлой версии Windows будет нельзя."),
        new(RestorePoints, "Все точки восстановления", "Удаляет все теневые копии (vssadmin delete shadows /all).", false, true, "Откатить Windows к точке восстановления будет нельзя."),
        new(Hibernation, "Отключить гибернацию", "powercfg -h off: удаляет файл hiberfil.sys. Быстрый запуск тоже перестанет работать.", false, true),
        new(Downloads, "Всё содержимое папки «Загрузки»", "Удаляет все файлы и папки в «Загрузках».", false, true, "Все файлы из «Загрузок» будут удалены безвозвратно, без корзины."),
    };

    public static CleanupItem Get(string id) => All.First(i => i.Id == id);
}

/// <summary>Папка для очистки содержимого (сама папка остаётся).</summary>
public sealed record CleanupFolder(string ItemId, string Path);

/// <summary>Пути папок для очистки. Каждая папка проверяется: пустая переменная окружения не должна дать корень диска.</summary>
public static class CleanupPaths
{
    /// <summary>
    /// folder(name): известные папки и переменные — TEMP, LOCALAPPDATA, PROGRAMDATA, WINDIR, DOWNLOADS, STEAM.
    /// Пустые и небезопасные пути пропускаются.
    /// </summary>
    public static IReadOnlyList<CleanupFolder> Resolve(IEnumerable<string> itemIds, Func<string, string?> folder, IEnumerable<string>? forbidden = null)
    {
        var result = new List<CleanupFolder>();
        IEnumerable<string> blocked = forbidden?.ToArray() ?? Array.Empty<string>();

        void Add(string id, string? baseDir, params string[] parts)
        {
            string? path = SafePath.Combine(baseDir, parts);
            bool safe = forbidden == null ? SafePath.IsSafeToClean(path, out _) : SafePath.IsSafeToClean(path, blocked, out _);
            if (path != null && safe && !result.Any(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(new CleanupFolder(id, path));
            }
        }

        foreach (string id in itemIds)
        {
            string? local = folder("LOCALAPPDATA");
            string? programData = folder("PROGRAMDATA");
            string? windir = folder("WINDIR");
            switch (id)
            {
                case CleanupCatalog.Temp:
                    Add(id, folder("TEMP"));
                    Add(id, windir, "Temp");
                    break;
                case CleanupCatalog.Reports:
                    Add(id, programData, "Microsoft", "Windows", "WER", "ReportArchive");
                    Add(id, programData, "Microsoft", "Windows", "WER", "ReportQueue");
                    Add(id, local, "CrashDumps");
                    Add(id, windir, "Minidump");
                    Add(id, windir, "LiveKernelReports");
                    Add(id, windir, "Logs");
                    break;
                case CleanupCatalog.UpdateCache:
                    Add(id, windir, "SoftwareDistribution", "Download");
                    break;
                case CleanupCatalog.Caches:
                    Add(id, local, "NVIDIA", "DXCache");
                    Add(id, local, "NVIDIA", "GLCache");
                    Add(id, folder("LOCALAPPDATALOW"), "NVIDIA", "PerDriverVersion", "DXCache");
                    Add(id, programData, "NVIDIA Corporation", "NV_Cache");
                    Add(id, local, "AMD", "DxCache");
                    Add(id, local, "AMD", "DxcCache");
                    Add(id, local, "AMD", "GLCache");
                    Add(id, local, "AMD", "VkCache");
                    Add(id, local, "D3DSCache");
                    Add(id, folder("STEAM"), "steamapps", "shadercache");
                    Add(id, local, "Steam", "htmlcache");
                    foreach (string profile in ChromeProfiles(local, folder))
                    {
                        Add(id, profile, "Cache");
                        Add(id, profile, "Code Cache");
                        Add(id, profile, "GPUCache");
                    }

                    break;
                case CleanupCatalog.Prefetch:
                    Add(id, windir, "Prefetch");
                    break;
                case CleanupCatalog.Downloads:
                    Add(id, folder("DOWNLOADS"));
                    break;
            }
        }

        return result;
    }

    /// <summary>Папки профилей Chrome (Default, Profile 1…) — их передаёт folder("CHROME_PROFILES"), разделённые «|».</summary>
    private static IEnumerable<string> ChromeProfiles(string? local, Func<string, string?> folder)
    {
        string? list = folder("CHROME_PROFILES");
        if (string.IsNullOrEmpty(list))
        {
            yield break;
        }

        foreach (string p in list.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            yield return p;
        }
    }
}
