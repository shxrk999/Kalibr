using System.Globalization;
using System.IO;

namespace Kalibr.App;

/// <summary>
/// Ключи запуска. Служебные ключи для проверки интерфейса: --page &lt;раздел&gt;, --size &lt;Ш&gt;x&lt;В&gt;, --maximized, --gallery.
/// </summary>
public sealed class StartupOptions
{
    public string? Page { get; private set; }

    public int? Width { get; private set; }

    public int? Height { get; private set; }

    public bool Maximized { get; private set; }

    public bool Gallery { get; private set; }

    /// <summary>Другая папка данных (для проверочных запусков, чтобы не трогать настоящий журнал).</summary>
    public string? DataDirectory { get; private set; }

    /// <summary>Запуск после перезагрузки в безопасный режим: удаление драйвера этого производителя.</summary>
    public string? DriverRemovalSafeMode { get; private set; }

    public bool BlockDriversOnResume { get; private set; }

    /// <summary>Запуск задачей при входе в Windows: применить сохранённые настройки видеокарты без окна и выйти.</summary>
    public bool ApplyGpu { get; private set; }

    /// <summary>Записать предпросмотр всех пунктов в файл и выйти (проверка без изменений в системе).</summary>
    public string? PreviewAllPath { get; private set; }

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var options = new StartupOptions();
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i].ToLowerInvariant();
            string? next = i + 1 < args.Count ? args[i + 1] : null;
            switch (arg)
            {
                case "--page" when next != null:
                    options.Page = next;
                    i++;
                    break;
                case "--size" when next != null:
                    string[] parts = next.Split('x', 'X', '×');
                    if (parts.Length == 2 &&
                        int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
                    {
                        options.Width = w;
                        options.Height = h;
                    }

                    i++;
                    break;
                case "--maximized":
                    options.Maximized = true;
                    break;
                case "--apply-gpu":
                    options.ApplyGpu = true;
                    break;
                case "--gallery":
                    options.Gallery = true;
                    break;
                case "--ddu-safe" when next != null:
                    options.DriverRemovalSafeMode = next;
                    i++;
                    break;
                case "--block-wu":
                    options.BlockDriversOnResume = true;
                    break;
                case "--preview-all" when next != null:
                    options.PreviewAllPath = Path.GetFullPath(next);
                    i++;
                    break;
                case "--data" when next != null:
                    options.DataDirectory = Path.GetFullPath(next);
                    i++;
                    break;
            }
        }

        return options;
    }
}
