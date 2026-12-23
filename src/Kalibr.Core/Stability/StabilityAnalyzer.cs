using System.Globalization;
using System.Text.RegularExpressions;
using Kalibr.Core.Hardware;
using Kalibr.Core.Model;

namespace Kalibr.Core.Stability;

/// <summary>
/// Группировка событий за последние 14 дней с учётом подключённых дисков.
/// </summary>
public static partial class StabilityAnalyzer
{
    public const int Days = 14;

    public const string KernelPower = "Microsoft-Windows-Kernel-Power";
    public const string WerSystem = "Microsoft-Windows-WER-SystemErrorReporting";
    public const string BugCheck = "BugCheck";
    public const string Whea = "Microsoft-Windows-WHEA-Logger";
    public const string MemoryDiagnostics = "Microsoft-Windows-MemoryDiagnostics-Results";

    /// <summary>Источники, которые читаются из журнала System.</summary>
    public static readonly string[] Providers =
    {
        KernelPower, WerSystem, BugCheck, Whea, MemoryDiagnostics,
        "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn",
        "disk", "Ntfs", "Microsoft-Windows-Ntfs", "stornvme", "storahci", "iaStorA", "iaStorAC", "iaStorAVC", "iaStorV", "iaStorVD",
    };

    /// <summary>Записи одного сбоя видеодрайвера или диска с разницей меньше минуты — один сбой.</summary>
    public static readonly TimeSpan SameIncident = TimeSpan.FromMinutes(1);

    /// <summary>Kernel-Power 41 и BugCheck 1001 одного синего экрана пишутся при следующей загрузке с разницей в несколько минут.</summary>
    private static readonly TimeSpan SameCrash = TimeSpan.FromMinutes(10);

    private static readonly int[] WheaFatal = { 1, 18, 20, 46 };
    private static readonly int[] WheaCorrected = { 19, 47, 48 };

    public static StabilityReport Analyze(IEnumerable<StabilityEvent> events, IReadOnlyList<DiskHealth> disks, bool isX99Xeon, DateTime now, IReadOnlyList<string>? warnings = null)
    {
        var list = events.OrderBy(e => e.Time).ToList();
        var since = now.AddDays(-Days);
        var recent = list.Where(e => e.Time >= since).ToList();
        var groups = new List<StabilityGroup>();

        AddFreezes(groups, recent, isX99Xeon);
        AddBlueScreens(groups, recent);
        AddWhea(groups, recent);
        AddVideo(groups, recent);
        AddDisks(groups, recent, disks);
        AddMemoryDiagnostics(groups, list);

        if (!groups.Any(g => g.Severity >= Severity.Info))
        {
            groups.Add(new StabilityGroup
            {
                Key = "clean",
                Severity = Severity.Ok,
                Title = $"За {Days} дней сбоев не найдено",
                Count = 0,
                Conclusion = "В системном журнале нет зависаний, синих экранов, аппаратных ошибок, сбоев видеодрайвера и ошибок дисков.",
            });
        }

        return new StabilityReport
        {
            CheckedAt = now,
            Days = Days,
            Groups = groups.OrderByDescending(g => g.Severity).ThenByDescending(g => g.Last ?? DateTime.MinValue).ToList(),
            Disks = disks.Select(Judge).ToList(),
            Warnings = warnings ?? Array.Empty<string>(),
        };
    }

    // Kernel-Power 41 с кодом 0

    private static void AddFreezes(List<StabilityGroup> groups, List<StabilityEvent> events, bool isX99Xeon)
    {
        var freezes = events.Where(e => Is(e, KernelPower, 41) && BugcheckCodeOf(e) == 0).ToList();
        if (freezes.Count == 0)
        {
            return;
        }

        int button = freezes.Count(e => long.TryParse(e.Get("PowerButtonTimestamp"), out long t) && t != 0);
        string text = "Вероятная причина — процессор или питание: C-States, разгон или андервольт, перегрев цепей питания (VRM), блок питания.";
        if (isX99Xeon)
        {
            text += " На X99 с Xeon E5 v3/v4 отключите C-States в BIOS: IntelRCSetup → Processor Configuration → Advanced Power Management Configuration → " +
                    "CPU C State Control: Package C State Limit = C0/C1, CPU C3 report = Disable, CPU C6 report = Disable, C1E = Disable, сохранить (F4).";
        }

        text += " Такая запись появляется и после выключения ПК кнопкой питания или из розетки" +
                (button > 0 ? $": {button} из {freezes.Count} — после удержания кнопки питания." : ".");
        groups.Add(new StabilityGroup
        {
            Key = "kp41",
            Severity = Severity.Important,
            Title = "Зависание или внезапное выключение",
            Count = freezes.Count,
            Last = freezes[^1].Time,
            Conclusion = text,
            Details = Dates(freezes.Select(e => e.Time)),
        });
    }

    // Синие экраны

    private static void AddBlueScreens(List<StabilityGroup> groups, List<StabilityEvent> events)
    {
        var crashes = new List<(DateTime Time, uint Code)>();
        foreach (StabilityEvent e in events)
        {
            uint? code = Is(e, KernelPower, 41) ? BugcheckCodeOf(e)
                : Is(e, WerSystem, 1001) || Is(e, BugCheck, 1001) ? BugcheckFromText(e)
                : null;
            if (code is not uint c || c == 0)
            {
                continue;
            }

            // Одна и та же авария: Kernel-Power 41 и BugCheck 1001 с одним кодом рядом по времени.
            if (!crashes.Any(x => x.Code == c && (e.Time - x.Time).Duration() < SameCrash))
            {
                crashes.Add((e.Time, c));
            }
        }

        foreach (var byCode in crashes.GroupBy(c => c.Code))
        {
            uint code = byCode.Key;
            var times = byCode.Select(c => c.Time).OrderBy(t => t).ToList();
            string? name = BugcheckNames.GetValueOrDefault(code);
            groups.Add(new StabilityGroup
            {
                Key = "bsod-" + code.ToString("X", CultureInfo.InvariantCulture),
                Severity = Severity.Important,
                Title = $"Синий экран {FormatCode(code)}" + (name != null ? " " + name : string.Empty),
                Count = times.Count,
                Last = times[^1],
                Conclusion = BugcheckConclusion(code),
                Details = Dates(times),
            });
        }
    }

    /// <summary>Вероятная причина по коду синего экрана.</summary>
    public static string BugcheckConclusion(uint code) => code switch
    {
        0x124 or 0x101 => "Процессор или питание: снимите разгон и андервольт процессора, проверьте температуру, цепи питания платы и блок питания.",
        0x116 or 0x117 or 0x119 or 0x10E => "Видеодрайвер или разгон видеокарты: снимите разгон, переустановите драйвер начисто (раздел «Удаление драйвера»), проверьте температуру.",
        0x1A or 0x50 or 0x109 => "Память: отключите XMP/EXPO, запустите «Проверку памяти Windows», проверьте модули по одному.",
        0x7A or 0xF4 or 0xEF or 0x154 => "Диск: проверьте состояние диска ниже, кабель SATA и питание, запустите chkdsk.",
        0x133 or 0x9F => "Драйвер или прошивка SSD: обновите прошивку SSD, драйверы чипсета и контроллера накопителей.",
        _ => "Чаще всего — драйвер устройства или память: обновите драйверы, снимите разгон, запустите «Проверку памяти Windows».",
    };

    /// <summary>Названия кодов (learn.microsoft.com, Bug Check Code Reference).</summary>
    public static readonly IReadOnlyDictionary<uint, string> BugcheckNames = new Dictionary<uint, string>
    {
        [0x0A] = "IRQL_NOT_LESS_OR_EQUAL",
        [0x18] = "REFERENCE_BY_POINTER",
        [0x19] = "BAD_POOL_HEADER",
        [0x1A] = "MEMORY_MANAGEMENT",
        [0x1E] = "KMODE_EXCEPTION_NOT_HANDLED",
        [0x3B] = "SYSTEM_SERVICE_EXCEPTION",
        [0x4E] = "PFN_LIST_CORRUPT",
        [0x50] = "PAGE_FAULT_IN_NONPAGED_AREA",
        [0x7A] = "KERNEL_DATA_INPAGE_ERROR",
        [0x7E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
        [0x7F] = "UNEXPECTED_KERNEL_MODE_TRAP",
        [0x9F] = "DRIVER_POWER_STATE_FAILURE",
        [0xC2] = "BAD_POOL_CALLER",
        [0xD1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        [0xEA] = "THREAD_STUCK_IN_DEVICE_DRIVER",
        [0xEF] = "CRITICAL_PROCESS_DIED",
        [0xF4] = "CRITICAL_OBJECT_TERMINATION",
        [0x101] = "CLOCK_WATCHDOG_TIMEOUT",
        [0x109] = "CRITICAL_STRUCTURE_CORRUPTION",
        [0x10E] = "VIDEO_MEMORY_MANAGEMENT_INTERNAL",
        [0x116] = "VIDEO_TDR_FAILURE",
        [0x117] = "VIDEO_TDR_TIMEOUT_DETECTED",
        [0x119] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        [0x124] = "WHEA_UNCORRECTABLE_ERROR",
        [0x133] = "DPC_WATCHDOG_VIOLATION",
        [0x139] = "KERNEL_SECURITY_CHECK_FAILURE",
        [0x154] = "UNEXPECTED_STORE_EXCEPTION",
    };

    public static string FormatCode(uint code) => "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Kernel-Power 41: BugcheckCode (десятичное число в данных события).</summary>
    public static uint? BugcheckCodeOf(StabilityEvent e)
    {
        string? raw = e.Get("BugcheckCode");
        if (raw == null)
        {
            return null;
        }

        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h) ? h : null;
        }

        return ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong d) ? (uint)(d & 0xFFFFFFFF) : null;
    }

    /// <summary>BugCheck 1001: «0x0000009f (0x…, …)» в первом параметре или в тексте.</summary>
    public static uint? BugcheckFromText(StabilityEvent e)
    {
        IEnumerable<string> texts = e.Data.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value);
        if (e.Message != null)
        {
            texts = texts.Append(e.Message);
        }

        foreach (string text in texts)
        {
            Match m = HexCode().Match(text);
            if (m.Success && ulong.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong code) && code != 0)
            {
                return (uint)(code & 0xFFFFFFFF);
            }
        }

        return null;
    }

    // WHEA

    private static void AddWhea(List<StabilityGroup> groups, List<StabilityEvent> events)
    {
        var whea = events.Where(e => e.Provider.Equals(Whea, StringComparison.OrdinalIgnoreCase)).ToList();
        AddSimple(groups, "whea-fatal", whea.Where(e => WheaFatal.Contains(e.Id)).ToList(), Severity.Important,
            "Фатальные аппаратные ошибки (WHEA)",
            "Процессор, память, видеокарта или шина сообщили о неисправимой ошибке. Снимите разгон процессора, памяти (XMP) и видеокарты, проверьте температуру и блок питания.");
        AddSimple(groups, "whea-corrected", whea.Where(e => WheaCorrected.Contains(e.Id)).ToList(), Severity.Desirable,
            "Исправленные ошибки процессора или памяти (WHEA)",
            "Система справилась с ошибкой, но это признак нестабильности: разгон или андервольт, XMP, перегрев.");

        var pcie = whea.Where(e => e.Id == 17).ToList();
        AddSimple(groups, "whea-pcie", pcie, pcie.Count >= 20 ? Severity.Desirable : Severity.Info,
            "Исправленные ошибки шины PCIe (WHEA)",
            "Часто безвредны и связаны с энергосбережением ASPM. Если их много — переставьте видеокарту или NVMe-диск в слоте, обновите BIOS, отключите ASPM в BIOS.");
    }

    // Видеодрайвер

    private static void AddVideo(List<StabilityGroup> groups, List<StabilityEvent> events)
    {
        var video = events.Where(IsVideoCrash).ToList();
        if (video.Count == 0)
        {
            return;
        }

        List<DateTime> incidents = Incidents(video.Select(e => e.Time));
        string sources = string.Join(", ", video.Select(e => $"{e.Provider} {e.Id}").Distinct());
        groups.Add(new StabilityGroup
        {
            Key = "video",
            Severity = incidents.Count >= 3 ? Severity.Important : Severity.Desirable,
            Title = "Сбои видеодрайвера",
            Count = incidents.Count,
            Last = incidents[^1],
            Conclusion = "Видеодрайвер перестал отвечать и был перезапущен. Снимите разгон видеокарты, переустановите драйвер начисто (раздел «Удаление драйвера»), проверьте температуру и питание видеокарты.",
            Details = Dates(incidents).Append("Записи: " + sources).ToList(),
        });
    }

    public static bool IsVideoCrash(StabilityEvent e)
    {
        if (Is(e, "Display", 4101))
        {
            return true;
        }

        if (e.Provider.Equals("nvlddmkm", StringComparison.OrdinalIgnoreCase))
        {
            return e.Id is 13 or 14 or 153;
        }

        bool error = e.Level is 1 or 2;
        return error && (e.Provider.Equals("amdkmdag", StringComparison.OrdinalIgnoreCase) ||
                         e.Provider.Equals("amdwddmg", StringComparison.OrdinalIgnoreCase) ||
                         e.Provider.StartsWith("igfx", StringComparison.OrdinalIgnoreCase));
    }

    // Диски

    private static void AddDisks(List<StabilityGroup> groups, List<StabilityEvent> events, IReadOnlyList<DiskHealth> disks)
    {
        var errors = events.Where(e => e.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase) && e.Id is 7 or 11 or 51).ToList();
        foreach (var byDisk in errors.GroupBy(e => DiskNumber(e)))
        {
            DiskHealth? disk = byDisk.Key is int n ? disks.FirstOrDefault(d => d.Number == n) : null;
            bool absent = byDisk.Key != null && disk == null;
            List<DateTime> incidents = Incidents(byDisk.Select(e => e.Time));
            string what = string.Join(", ", byDisk.Select(e => e.Id).Distinct().OrderBy(i => i).Select(DiskErrorText));
            string name = byDisk.Key is int num ? $"диска {num}" + (disk != null ? $" ({disk.Name})" : string.Empty) : "диска";
            string conclusion = $"Windows сообщила: {what}. Скопируйте важные данные, проверьте состояние диска ниже, кабель SATA и питание.";
            if (absent)
            {
                conclusion = $"Windows сообщила: {what}. Диск {byDisk.Key} сейчас не подключён: если это флешка или внешний диск, ошибки могли появиться при извлечении без «Безопасного извлечения». Если диск снова появится с ошибками — замените его.";
            }

            groups.Add(new StabilityGroup
            {
                Key = "disk-" + (byDisk.Key?.ToString(CultureInfo.InvariantCulture) ?? "x"),
                Severity = absent ? Severity.Desirable : Severity.Important,
                Title = $"Ошибки {name}",
                Count = incidents.Count,
                Last = incidents[^1],
                Conclusion = conclusion,
                Details = Dates(incidents).Append($"Записей в журнале: {byDisk.Count()}").ToList(),
            });
        }

        AddSimple(groups, "ntfs", events.Where(e => e.Id == 55 && (e.Provider.Equals("Ntfs", StringComparison.OrdinalIgnoreCase) || e.Provider.Equals("Microsoft-Windows-Ntfs", StringComparison.OrdinalIgnoreCase))).ToList(),
            Severity.Important, "Повреждение файловой системы (Ntfs 55)",
            "Запустите проверку диска: в командной строке от имени администратора — chkdsk C: /f, затем перезагрузите ПК. Проверьте состояние диска ниже.");

        var delays = events.Where(e => Is(e, "disk", 153) ||
                                       (e.Id == 129 && (e.Provider.Equals("stornvme", StringComparison.OrdinalIgnoreCase) ||
                                                        e.Provider.Equals("storahci", StringComparison.OrdinalIgnoreCase) ||
                                                        e.Provider.StartsWith("iaStor", StringComparison.OrdinalIgnoreCase)))).ToList();
        if (delays.Count > 0)
        {
            List<DateTime> incidents = Incidents(delays.Select(e => e.Time));
            groups.Add(new StabilityGroup
            {
                Key = "disk-delays",
                Severity = Severity.Desirable,
                Title = "Задержки диска",
                Count = incidents.Count,
                Last = incidents[^1],
                Conclusion = "Windows повторяла или сбрасывала запросы к диску — отсюда подвисания. Проверьте кабель SATA и питание, обновите прошивку SSD и драйвер контроллера, проверьте состояние диска ниже.",
                Details = Dates(incidents).Append("Записи: " + string.Join(", ", delays.Select(e => $"{e.Provider} {e.Id}").Distinct())).ToList(),
            });
        }
    }

    /// <summary>Номер диска из «\Device\Harddisk1\DR3».</summary>
    public static int? DiskNumber(StabilityEvent e)
    {
        foreach (string text in e.Data.Values.Append(e.Message ?? string.Empty))
        {
            Match m = HarddiskNumber().Match(text);
            if (m.Success)
            {
                return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static string DiskErrorText(int id) => id switch
    {
        7 => "повреждённый блок (disk 7)",
        11 => "ошибка контроллера (disk 11)",
        _ => "ошибка при страничном обмене (disk 51)",
    };

    // Проверка памяти Windows

    private static void AddMemoryDiagnostics(List<StabilityGroup> groups, List<StabilityEvent> all)
    {
        StabilityEvent? last = all.LastOrDefault(e => e.Provider.Equals(MemoryDiagnostics, StringComparison.OrdinalIgnoreCase) && e.Id is 1201 or 1202);
        if (last == null)
        {
            return;
        }

        bool failed = last.Id == 1202;
        groups.Add(new StabilityGroup
        {
            Key = "mdsched",
            Severity = failed ? Severity.Important : Severity.Ok,
            Title = failed ? "Проверка памяти Windows нашла ошибки" : "Проверка памяти Windows: ошибок нет",
            Count = 1,
            Last = last.Time,
            Conclusion = failed
                ? "Отключите XMP/EXPO и проверьте снова. Если ошибки остаются — проверьте модули по одному и замените неисправный."
                : "Последняя проверка оперативной памяти прошла без ошибок.",
        });
    }

    // Состояние дисков

    public static DiskVerdict Judge(DiskHealth d)
    {
        var facts = new List<string>();
        string kind = string.Join(" · ", new[] { d.MediaType, d.BusType, d.SizeBytes > 0 ? HardwareText.DecimalSize(d.SizeBytes) : null }
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != "Unspecified"));
        if (kind.Length > 0)
        {
            facts.Add(kind);
        }

        bool ssd = d.MediaType?.Equals("SSD", StringComparison.OrdinalIgnoreCase) == true || d.BusType?.Equals("NVMe", StringComparison.OrdinalIgnoreCase) == true;
        if (d.WearPercent is int wear && ssd)
        {
            facts.Add($"износ {wear} %");
        }

        if (d.TemperatureC is int t and > 0)
        {
            facts.Add($"{t} °C");
        }

        if (d.PowerOnHours is int h and > 0)
        {
            facts.Add($"наработка {h.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"))} ч");
        }

        long uncorrected = (d.ReadErrorsUncorrected ?? 0) + (d.WriteErrorsUncorrected ?? 0);
        if (d.ReadErrors != null || d.ReadErrorsUncorrected != null)
        {
            facts.Add(uncorrected > 0 ? $"неисправленных ошибок: {uncorrected}" : "ошибок чтения нет");
        }

        string health = d.HealthStatus?.Trim() ?? string.Empty;
        var problems = new List<(Severity Severity, string Text)>();
        if (d.PredictFailure == true)
        {
            problems.Add((Severity.Important, "SMART предупреждает о скором отказе — скопируйте данные и замените диск"));
        }

        if (health is "Unhealthy" or "2")
        {
            problems.Add((Severity.Important, "Windows считает диск неисправным — скопируйте данные"));
        }
        else if (health is "Warning" or "1")
        {
            problems.Add((Severity.Desirable, "Windows предупреждает о состоянии диска"));
        }

        if (uncorrected > 0)
        {
            problems.Add((Severity.Desirable, "есть неисправленные ошибки чтения или записи"));
        }

        if (ssd && d.WearPercent is int w)
        {
            if (w >= 90)
            {
                problems.Add((Severity.Important, $"ресурс SSD почти исчерпан ({w} %)"));
            }
            else if (w >= 70)
            {
                problems.Add((Severity.Desirable, $"ресурс SSD израсходован на {w} %"));
            }
        }

        if (d.TemperatureC is int temp && temp >= (ssd ? 70 : 55))
        {
            problems.Add((Severity.Desirable, $"горячий: {temp} °C — улучшите обдув"));
        }

        if (problems.Count == 0)
        {
            return new DiskVerdict(d, Severity.Ok, "Исправен", facts);
        }

        Severity worst = problems.Max(p => p.Severity);
        string summary = string.Join("; ", problems.OrderByDescending(p => p.Severity).Select(p => p.Text));
        return new DiskVerdict(d, worst, char.ToUpper(summary[0], CultureInfo.CurrentCulture) + summary[1..], facts);
    }

    // Общее

    /// <summary>Склейка: записи с разницей меньше минуты — один случай (время — первая запись).</summary>
    public static List<DateTime> Incidents(IEnumerable<DateTime> times)
    {
        var result = new List<DateTime>();
        DateTime? previous = null;
        foreach (DateTime t in times.OrderBy(t => t))
        {
            if (previous == null || t - previous.Value >= SameIncident)
            {
                result.Add(t);
            }

            previous = t;
        }

        return result;
    }

    private static void AddSimple(List<StabilityGroup> groups, string key, List<StabilityEvent> events, Severity severity, string title, string conclusion)
    {
        if (events.Count == 0)
        {
            return;
        }

        groups.Add(new StabilityGroup
        {
            Key = key,
            Severity = severity,
            Title = title,
            Count = events.Count,
            Last = events[^1].Time,
            Conclusion = conclusion,
            Details = Dates(events.Select(e => e.Time)).Append("Коды событий: " + string.Join(", ", events.Select(e => e.Id).Distinct().OrderBy(i => i))).ToList(),
        });
    }

    private static List<string> Dates(IEnumerable<DateTime> times)
    {
        var all = times.OrderByDescending(t => t).ToList();
        var lines = all.Take(10).Select(t => t.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)).ToList();
        if (all.Count > 10)
        {
            lines.Add($"и ещё {all.Count - 10}");
        }

        return lines;
    }

    private static bool Is(StabilityEvent e, string provider, int id) => e.Id == id && e.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"0x([0-9a-fA-F]{1,16})")]
    private static partial Regex HexCode();

    [GeneratedRegex(@"\\Device\\Harddisk(\d+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex HarddiskNumber();
}
