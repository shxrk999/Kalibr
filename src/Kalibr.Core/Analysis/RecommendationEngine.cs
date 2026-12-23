using Kalibr.Core.Hardware;
using Kalibr.Core.Model;

namespace Kalibr.Core.Analysis;

/// <summary>Действие по кнопке в карточке рекомендации.</summary>
public enum RecommendationAction
{
    None,
    OpenCoreIsolation,
    GoToOptimization,
    GoToDrivers,
    OpenDisplaySettings,
    OpenGraphicsSettings,
    OpenDefender,
    OpenEncryption,
}

public sealed record Recommendation(Severity Severity, string Title, string Text, RecommendationAction Action = RecommendationAction.None, string? ActionText = null)
{
    /// <summary>Ключ правила (для тестов и проверки после обновлений).</summary>
    public string Key { get; init; } = string.Empty;
}

/// <summary>Рекомендации по сохранённой конфигурации ПК без повторного опроса устройств.</summary>
public static class RecommendationEngine
{
    private const long Gb = 1024L * 1024 * 1024;

    public static IReadOnlyList<Recommendation> Build(HardwareSnapshot s, DateTime now)
    {
        var list = new List<Recommendation>();
        CpuModel cpu = CpuModel.Parse(s.Cpu.Name);

        AddMemory(s, cpu, list);
        AddGpu(s, cpu, now, list);
        AddMonitor(s, list);
        AddDisks(s, list);
        AddNetwork(s, list);
        AddSystem(s, cpu, list);
        AddProtection(s, list);

        if (s.Warnings.Count > 0)
        {
            list.Add(new Recommendation(Severity.Info, "Анализ выполнен частично",
                "Не удалось проверить " + string.Join(". ", s.Warnings)) { Key = "incomplete" });
        }
        else if (list.All(r => r.Severity < Severity.Desirable))
        {
            list.Add(new Recommendation(Severity.Ok, "Серьёзных проблем не найдено", "Проверенные параметры производительности в норме.") { Key = "ok" });
        }

        return list.OrderByDescending(r => r.Severity).ToList();
    }

    private static void AddProtection(HardwareSnapshot s, List<Recommendation> list)
    {
        var limits = new List<string>();
        if (s.Cpu.Threads is > 0 and <= 4)
        {
            limits.Add($"потоков процессора — {s.Cpu.Threads}");
        }

        if (s.TotalMemoryBytes is > 0 and <= 8 * Gb)
        {
            limits.Add($"ОЗУ — {HardwareText.BinarySize(s.TotalMemoryBytes)}");
        }

        bool hdd = s.SystemDisk?.Media == DiskMedia.Hdd;
        if (hdd)
        {
            limits.Add("Windows установлена на HDD");
        }

        if (limits.Count > 0 && s.DefenderRealtimeOn == true)
        {
            list.Add(new Recommendation(Severity.Info, "Сравните работу игры с временно отключённой защитой",
                $"По данным анализа: {string.Join(", ", limits)}. Если игра тормозит во время проверки Defender, сравните один и тот же эпизод " +
                "в доверенной игре без подключения к сети. Сразу после замера включите защиту в реальном времени.",
                RecommendationAction.OpenDefender, "Настройки Defender") { Key = "defender-comparison" });
        }

        if (s.SystemVolumeEncryption == VolumeEncryptionState.Encrypted)
        {
            bool review = hdd && !s.IsLaptop && (s.Cpu.Threads is > 0 and <= 4 || s.TotalMemoryBytes is > 0 and <= 8 * Gb);
            string text = review
                ? $"По данным анализа: {string.Join(", ", limits)}. Если замеры подтвердили, что шифрование ограничивает скорость диска, " +
                  "можно рассмотреть отключение BitLocker для диска Windows. Расшифровка занимает время и снимает защиту данных при физическом доступе."
                : "Системный диск зашифрован. По результатам анализа рекомендуется сохранить шифрование.";
            list.Add(new Recommendation(Severity.Info, "BitLocker на диске Windows", text,
                RecommendationAction.OpenEncryption, "Управление BitLocker") { Key = review ? "bitlocker-review" : "bitlocker-keep" });
        }
    }

    private static void AddMemory(HardwareSnapshot s, CpuModel cpu, List<Recommendation> list)
    {
        if (s.Memory.Count == 0)
        {
            return;
        }

        long total = s.TotalMemoryBytes;
        int gb = (int)Math.Round(total / (double)Gb);
        if (total < 7.5 * Gb)
        {
            list.Add(new Recommendation(Severity.Important, $"Мало оперативной памяти: {gb} ГБ",
                "Современным играм нужно 16 ГБ. Добавьте модуль такого же объёма и частоты.") { Key = "ram-low" });
        }
        else if (total < 15 * Gb)
        {
            list.Add(new Recommendation(Severity.Desirable, $"Оперативной памяти {gb} ГБ",
                "Для современных игр желательно 16 ГБ: при 8 ГБ возможны подтормаживания. Добавьте модуль такого же объёма и частоты.") { Key = "ram-low" });
        }

        ChannelMode channels = MemoryInfo.DetectChannels(s.Memory);
        if (channels == ChannelMode.Single)
        {
            string text = s.Memory.Count == 1
                ? "Установлен один модуль — память работает вдвое медленнее. Добавьте второй такой же модуль."
                : "Модули стоят в слотах одного канала. Переставьте их в слоты, указанные в инструкции к плате (обычно A2 и B2).";
            list.Add(new Recommendation(Severity.Important, "Память работает в одноканальном режиме", text) { Key = "ram-single" });
        }

        // XMP/EXPO: не на ноутбуке и не на Xeon.
        int rated = s.Memory.Max(MemoryInfo.RatedSpeed);
        int configured = s.Memory.Where(m => m.ConfiguredMHz > 0).Select(m => m.ConfiguredMHz).DefaultIfEmpty(0).Min();
        string? chipset = PlatformRules.ChipsetFromBoard(s.Board.Product);
        (int LimitMHz, string Reason)? limit = PlatformRules.MemoryLimit(cpu, s.Cpu.Name, chipset);

        if (cpu.IsXeon)
        {
            if (limit is { } x && rated > x.LimitMHz)
            {
                list.Add(new Recommendation(Severity.Info, $"Частота памяти ограничена процессором: {x.LimitMHz} МГц",
                    $"{x.Reason}. Модули рассчитаны на {rated} МГц, но быстрее работать не будут — это нормально.") { Key = "ram-limit" });
            }

            return;
        }

        if (s.IsLaptop || rated <= 0 || configured <= 0)
        {
            return;
        }

        int expected = limit is { } l ? Math.Min(rated, l.LimitMHz) : rated;
        if (configured < expected * 0.97)
        {
            Severity severity = configured <= expected * 0.8 ? Severity.Important : Severity.Desirable;
            list.Add(new Recommendation(severity, $"Память работает на {configured} МГц вместо {expected}",
                "Вероятно, выключен XMP/EXPO. Включите в BIOS профиль XMP (Intel) или EXPO/DOCP (AMD) и сохраните настройки.") { Key = "ram-xmp" });
        }
        else if (limit is { } pl && rated > pl.LimitMHz)
        {
            list.Add(new Recommendation(Severity.Info, $"Частота памяти ограничена платформой: {pl.LimitMHz} МГц",
                $"{pl.Reason}. Модули рассчитаны на {rated} МГц — включать XMP не нужно.") { Key = "ram-limit" });
        }
    }

    private static void AddGpu(HardwareSnapshot s, CpuModel cpu, DateTime now, List<Recommendation> list)
    {
        GpuInfo? gpu = s.PrimaryGpu;
        if (gpu == null)
        {
            return;
        }

        if (gpu.HasDriverProblem || string.IsNullOrEmpty(gpu.DriverVersion))
        {
            list.Add(new Recommendation(Severity.Important, "Не установлен драйвер видеокарты",
                "Видеокарта работает на стандартном драйвере Windows: игры будут работать плохо или не запустятся.",
                RecommendationAction.GoToDrivers, "Драйверы") { Key = "gpu-no-driver" });
        }
        else if (gpu.DriverDate is DateTime date && (now - date).TotalDays > 365)
        {
            list.Add(new Recommendation(Severity.Desirable, "Драйвер видеокарты устарел",
                $"Установлен драйвер от {HardwareText.Date(date)}. Новые драйверы исправляют ошибки и ускоряют новые игры.",
                RecommendationAction.GoToDrivers, "Драйверы") { Key = "gpu-old-driver" });
        }

        GpuFamily family = GpuCatalog.Classify(gpu.Name);
        bool? rebar = PlatformRules.ResizableBarEnabled(gpu);
        if (rebar == false && GpuCatalog.SupportsResizableBar(family, gpu.Name) && PlatformRules.PlatformSupportsResizableBar(cpu))
        {
            list.Add(new Recommendation(Severity.Desirable, "Выключен Resizable BAR",
                "Видеокарта и платформа его поддерживают. В BIOS включите Above 4G Decoding и Re-Size BAR Support, выключите CSM. " +
                "Если Windows установлена в режиме Legacy, сначала нужно перейти на UEFI.") { Key = "gpu-rebar" });
        }

        if (gpu.PcieCurrentWidth is int cur && gpu.PcieMaxWidth is int max && cur > 0 && cur < max)
        {
            list.Add(new Recommendation(Severity.Desirable, $"Видеокарта работает на шине x{cur} вместо x{max}",
                "Проверьте, что карта стоит в верхнем длинном слоте и вставлена до щелчка. На некоторых платах слот делит линии с NVMe-диском — см. инструкцию к плате.") { Key = "gpu-pcie" });
        }
    }

    private static void AddMonitor(HardwareSnapshot s, List<Recommendation> list)
    {
        foreach (MonitorInfo m in s.Monitors.Where(m => m.MaxHz > m.CurrentHz && m.CurrentHz > 0))
        {
            list.Add(new Recommendation(Severity.Desirable, $"Монитор работает на {m.CurrentHz} Гц из {m.MaxHz}",
                $"{m.Name}: включите максимальную частоту — изображение станет плавнее. Это можно сделать в разделе «Оптимизация».",
                RecommendationAction.GoToOptimization, "Оптимизация") { Key = "monitor-hz" });
        }
    }

    private static void AddDisks(HardwareSnapshot s, List<Recommendation> list)
    {
        if (s.SystemDisk is { Media: DiskMedia.Hdd })
        {
            list.Add(new Recommendation(Severity.Important, "Windows установлена на жёсткий диск (HDD)",
                "Загрузка Windows и игр будет медленной. Установите Windows на SSD — даже недорогой SATA SSD ускорит работу в разы.") { Key = "disk-hdd" });
        }

        if (s.SystemDriveSizeBytes > 0)
        {
            double free = s.SystemDriveFreeBytes / (double)s.SystemDriveSizeBytes;
            if (free < 0.15)
            {
                list.Add(new Recommendation(free < 0.05 ? Severity.Important : Severity.Desirable,
                    $"Мало места на системном диске: свободно {Math.Round(free * 100)} %",
                    "Windows и обновлениям нужно место. Удалите ненужное или запустите «Очистку системы» в разделе «Оптимизация».",
                    RecommendationAction.GoToOptimization, "Оптимизация") { Key = "disk-space" });
            }
        }
    }

    private static void AddNetwork(HardwareSnapshot s, List<Recommendation> list)
    {
        NetworkInfo? wired = s.Networks.FirstOrDefault(n => n.IsConnected && !n.IsWireless);
        if (wired != null && wired.SpeedBps > 0 && wired.SpeedBps <= 100_000_000)
        {
            list.Add(new Recommendation(Severity.Desirable, "Сеть работает на 100 Мбит/с",
                "Сетевая карта поддерживает больше. Обычно виноват кабель (нужен Cat5e или лучше, все 8 жил) или порт роутера на 100 Мбит/с.") { Key = "net-100" });
        }
        else if (wired == null && s.Networks.Any(n => n.IsConnected && n.IsWireless))
        {
            list.Add(new Recommendation(Severity.Info, "Подключение по Wi-Fi",
                "Для онлайн-игр кабель стабильнее: меньше задержка и нет внезапных скачков пинга.") { Key = "net-wifi" });
        }
    }

    private static void AddSystem(HardwareSnapshot s, CpuModel cpu, List<Recommendation> list)
    {
        if (s.MemoryIntegrityOn == true)
        {
            list.Add(new Recommendation(Severity.Info, "Включена «Целостность памяти»",
                "Она защищает Windows, но в некоторых играх снижает производительность на несколько процентов. Программа её не выключает — решать вам.",
                RecommendationAction.OpenCoreIsolation, "Изоляция ядра") { Key = "hvci" });
        }

        if (cpu.IsX99Xeon)
        {
            list.Add(new Recommendation(s.Os.IsWindows11 ? Severity.Important : Severity.Desirable, "Отключите C-States в BIOS",
                "На платах X99 с Xeon E5 v3/v4 это частая причина намертво зависаний в играх (Kernel-Power 41 с кодом 0). " +
                "В BIOS: IntelRCSetup → Processor Configuration → Advanced Power Management Configuration → CPU C State Control: " +
                "Package C State Limit = C0/C1, CPU C3 report = Disable, CPU C6 report = Disable, C1E = Disable. Сохраните настройки (F4).") { Key = "x99-cstates" });
        }

        GpuInfo? gpu = s.PrimaryGpu;
        if (gpu != null && s.Os.IsWindows11 && GpuCatalog.IsOldRadeon(GpuCatalog.Classify(gpu.Name)) && s.WindowedGameOptimization != false)
        {
            list.Add(new Recommendation(Severity.Desirable, "Выключите «Оптимизацию для игр в оконном режиме»",
                "С видеокартами Radeon этого поколения она может вызывать зависания в играх. " +
                "Параметры → Система → Дисплей → Графика → Изменить параметры графики по умолчанию.",
                RecommendationAction.OpenGraphicsSettings, "Настройки графики") { Key = "old-radeon-windowed" });
        }

        if (s.IsLaptop)
        {
            list.Add(new Recommendation(Severity.Info, "Ноутбук",
                "Советы про XMP и план питания «Максимальная производительность» для ноутбуков не даются: они сокращают время работы от батареи и повышают нагрев.") { Key = "laptop" });
        }
    }
}
