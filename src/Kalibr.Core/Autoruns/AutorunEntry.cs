using System.Text.RegularExpressions;
using Kalibr.Core.Safety;

namespace Kalibr.Core.Autoruns;

public enum AutorunKind
{
    Registry,
    StartupFolder,
    Task,
    Service,
    Edge,
}

/// <summary>Запись автозагрузки.</summary>
public sealed record AutorunEntry
{
    /// <summary>Уникальный ключ (по нему ведётся журнал отката: владелец «startup:{Id}»).</summary>
    public required string Id { get; init; }

    public required AutorunKind Kind { get; init; }

    /// <summary>Программа (описание файла или имя записи).</summary>
    public required string Name { get; init; }

    public string Command { get; init; } = string.Empty;

    public bool IsEnabled { get; init; }

    public bool KeepDisabled { get; init; }

    public bool CanPin { get; init; }

    public bool Missing { get; init; }

    public EdgeStartupTarget? EdgeTarget => EdgeStartup.Target(this);

    public bool IsMicrosoft { get; init; }

    /// <summary>Где записано: раздел реестра, папка, путь задачи, имя службы.</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>Для реестра: раздел Run и имя значения; для папки — имя файла; для задачи — путь; для службы — имя.</summary>
    public string Key { get; init; } = string.Empty;

    public string ValueName { get; init; } = string.Empty;

    /// <summary>Раздел StartupApproved для реестра и папок автозагрузки.</summary>
    public string ApprovedKey { get; init; } = string.Empty;

    /// <summary>Описание файла, издатель — для фильтров и подсказок.</summary>
    public string Company { get; init; } = string.Empty;

    public string TypeText => Kind switch
    {
        AutorunKind.Registry => "Реестр",
        AutorunKind.StartupFolder => "Папка автозагрузки",
        AutorunKind.Task => "Задача",
        AutorunKind.Service => "Служба",
        _ => "Microsoft Edge",
    };

    public string Owner => "startup:" + Id;

    /// <summary>Подсказка для служб, которые обычно нужны своей программе.</summary>
    public string? Hint => AutorunRules.Hint(this);
}

/// <summary>Фильтры и предупреждения для записей автозагрузки.</summary>
public static partial class AutorunRules
{
    private static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth", "ctfmon", "WinDefend", "MDCoreSvc", "WdNisSvc", "Sense", "SecurityHealthService",
        "NVDisplay.ContainerLocalSystem", "AMD External Events Utility", "RtkAudioUniversalService", "RtkAudUService",
        "DolbyDAXAPI", "WavesSysSvc", "WavesAudioService", "NahimicService",
    };

    /// <summary>Производители драйверов видеокарты, звука и чипсета: их службы и задачи не показываются.</summary>
    private static readonly string[] DriverVendors =
    {
        "NVIDIA", "Advanced Micro Devices", "AMD ", "Realtek", "Dolby", "Waves Audio", "Nahimic", "A-Volute", "Intel Corporation", "Intel(R)",
    };

    /// <summary>Антивирусы: их записи не показываются.</summary>
    private static readonly string[] Antivirus =
    {
        "Kaspersky", "ESET", "Avast", "AVG", "Avira", "Bitdefender", "Norton", "NortonLifeLock", "Gen Digital", "McAfee", "Doctor Web", "Dr.Web",
        "Malwarebytes", "Sophos", "Trend Micro", "Panda", "Qihoo", "Comodo", "F-Secure", "G DATA", "Webroot",
    };

    public static bool IsHidden(AutorunEntry e)
    {
        if (HiddenNames.Contains(e.ValueName) || HiddenNames.Contains(e.Key) || HiddenNames.Contains(Path.GetFileNameWithoutExtension(ExecutableOf(e.Command) ?? string.Empty)))
        {
            return true;
        }

        if (e.Kind == AutorunKind.Service && ProtectedItems.IsProtectedService(e.Key))
        {
            return true;
        }

        if (Antivirus.Any(a => e.Company.Contains(a, StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith(a, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Службы драйверов видеокарты, звука, Bluetooth, печати и Intel.
        if (e.Kind == AutorunKind.Service &&
            (DriverVendors.Any(v => e.Company.StartsWith(v, StringComparison.OrdinalIgnoreCase)) || BluetoothOrPrint().IsMatch(e.Name)))
        {
            return true;
        }

        return false;
    }

    /// <summary>Предупреждения о зависимостях программ и фоновых задачах.</summary>
    public static string? Hint(AutorunEntry e)
    {
        string text = $"{e.Name} {e.Key} {e.Command}";
        if (e.EdgeTarget is { } target)
        {
            string item = target == EdgeStartupTarget.Service
                ? "Служба переводится в ручной режим. Запуск по запросу остаётся доступен."
                : "Отключается задание MachineCore. Периодическое задание MachineUA не меняется.";
            return $"{item} Проверка автозагрузки каждые 5 минут через {EdgeStartup.TaskPath(target)}. Обновления Edge и WebView2 могут задержаться.";
        }

        if (e.Kind == AutorunKind.Service && (VpnOrProxy().IsMatch(text) || e.Key.Equals("CoworkVMService", StringComparison.OrdinalIgnoreCase)))
        {
            return "Служба нужна своей программе — отключение может помешать её работе.";
        }

        if (e.Kind == AutorunKind.Task && GpuTask().IsMatch(text))
        {
            return "Задача применяет настройки видеокарты — отключение может помешать работе программы.";
        }

        return null;
    }

    /// <summary>Путь к исполняемому файлу из командной строки: «"C:\a b\x.exe" -arg» → «C:\a b\x.exe».</summary>
    public static string? ExecutableOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        string c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }

        Match m = ExePath().Match(c);
        if (m.Success)
        {
            return m.Value;
        }

        int space = c.IndexOf(' ');
        return space > 0 ? c[..space] : c;
    }

    /// <summary>StartupApproved: нечётный первый байт (03, 07…) — отключено; нет значения или чётный — включено.</summary>
    public static bool IsApprovedEnabled(byte[]? value) => value == null || value.Length == 0 || (value[0] & 1) == 0;

    /// <summary>Значение «отключено», как пишет Диспетчер задач: 03 00 00 00 + FILETIME.</summary>
    public static byte[] DisabledValue(DateTime utcNow)
    {
        var bytes = new byte[12];
        bytes[0] = 0x03;
        BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }

    /// <summary>Значение «включено»: 02 00 00 00 + нули.</summary>
    public static byte[] EnabledValue() => new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    [GeneratedRegex(@"\bVPN\b|Proxy|Прокси|WireGuard|OpenVPN|Outline|Hiddify|v2ray|Xray|Clash|sing-box|Psiphon|Tunnel|Happ", RegexOptions.IgnoreCase)]
    private static partial Regex VpnOrProxy();

    [GeneratedRegex(@"Kalibr|Калибр|PCForge.*GPU|--apply-gpu", RegexOptions.IgnoreCase)]
    private static partial Regex GpuTask();

    [GeneratedRegex(@"Bluetooth|Print|Печат|Spooler", RegexOptions.IgnoreCase)]
    private static partial Regex BluetoothOrPrint();

    [GeneratedRegex(@"^[A-Za-z]:\\.*?\.(exe|cmd|bat|com|lnk)(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExePath();
}
