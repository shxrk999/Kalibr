using System.Globalization;
using System.Text;
using Kalibr.Core.Hardware;
using Kalibr.Core.Model;

namespace Kalibr.Core.Analysis;

/// <summary>Карточка анализа: заголовок, главное значение и подпись.</summary>
public sealed record AnalysisCard(string Title, string Value, string Details);

public static class AnalysisCards
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static IReadOnlyList<AnalysisCard> Build(HardwareSnapshot s)
    {
        return new[]
        {
            Cpu(s),
            Gpu(s),
            Ram(s),
            SystemDisk(s),
            Monitor(s),
            Network(s),
            SystemCard(s),
            Board(s),
            Disks(s),
            Protection(s),
        };
    }

    /// <summary>Отчёт в текстовом файле.</summary>
    public static string Report(HardwareSnapshot s, IReadOnlyList<Recommendation> recommendations, string version)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Калибр {version} — отчёт об анализе ПК");
        sb.AppendLine($"Дата: {s.TakenAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}");
        sb.AppendLine();
        foreach (AnalysisCard card in Build(s))
        {
            sb.AppendLine(card.Title.ToUpper(Ru));
            sb.AppendLine("  " + card.Value);
            foreach (string line in card.Details.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                sb.AppendLine("  " + line);
            }

            sb.AppendLine();
        }

        sb.AppendLine("РЕКОМЕНДАЦИИ");
        foreach (Recommendation r in recommendations)
        {
            sb.AppendLine($"  [{Labels.Of(r.Severity)}] {r.Title}");
            sb.AppendLine($"    {r.Text}");
        }

        return sb.ToString();
    }

    private static AnalysisCard Protection(HardwareSnapshot s)
    {
        string defender = s.DefenderRealtimeOn switch { true => "включена", false => "выключена", null => "нет данных" };
        string volume = s.SystemVolumeEncryption switch
        {
            VolumeEncryptionState.Decrypted => "диск расшифрован",
            VolumeEncryptionState.Encrypted => "диск зашифрован",
            VolumeEncryptionState.Encrypting => "идёт шифрование",
            VolumeEncryptionState.Decrypting => "идёт расшифровка",
            VolumeEncryptionState.EncryptionPaused => "шифрование приостановлено",
            VolumeEncryptionState.DecryptionPaused => "расшифровка приостановлена",
            _ => "нет данных",
        };
        return new AnalysisCard("Защита Windows", "Defender и BitLocker", $"Защита в реальном времени: {defender}\nBitLocker (диск Windows): {volume}");
    }

    private static AnalysisCard Cpu(HardwareSnapshot s)
    {
        CpuInfo c = s.Cpu;
        var parts = new List<string>
        {
            $"{c.Cores} {HardwareText.Plural(c.Cores, "ядро", "ядра", "ядер")}",
            $"{c.Threads} {HardwareText.Plural(c.Threads, "поток", "потока", "потоков")}",
        };
        if (c.BaseClockMHz > 0)
        {
            parts.Add($"{(c.BaseClockMHz / 1000d).ToString("0.0#", Ru)} ГГц");
        }

        if (c.Sockets > 1)
        {
            parts.Insert(0, $"{c.Sockets} процессора");
        }

        return new AnalysisCard("Процессор", Or(HardwareText.CleanCpuName(c.Name)), string.Join(" · ", parts));
    }

    private static AnalysisCard Gpu(HardwareSnapshot s)
    {
        GpuInfo? g = s.PrimaryGpu;
        if (g == null)
        {
            return new AnalysisCard("Видеокарта", "Нет данных", string.Empty);
        }

        var lines = new List<string>();
        if (g.VramBytes > 0)
        {
            lines.Add($"Видеопамять {HardwareText.BinarySize(g.VramBytes)}");
        }

        if (g.HasDriverProblem || string.IsNullOrEmpty(g.DriverVersion))
        {
            lines.Add("Драйвер не установлен");
        }
        else
        {
            string version = g.Vendor == GpuVendor.Nvidia ? HardwareText.NvidiaDriverVersion(g.DriverVersion) ?? g.DriverVersion : g.DriverVersion;
            lines.Add($"Драйвер {version} от {HardwareText.Date(g.DriverDate)}");
        }

        if (g.PcieCurrentWidth is int cw && g.PcieMaxWidth is int mw)
        {
            string gen = g.PcieMaxGen is int mg
                ? (g.PcieCurrentGen is int cg && cg < mg ? $" · PCIe {PcieGen(cg)} из {PcieGen(mg)} в простое" : $" · PCIe {PcieGen(mg)}")
                : string.Empty;
            lines.Add($"Шина x{cw} из x{mw}{gen}");
        }

        bool? rebar = PlatformRules.ResizableBarEnabled(g);
        if (rebar != null)
        {
            lines.Add("Resizable BAR " + (rebar.Value ? "включён" : "выключен"));
        }

        foreach (GpuInfo other in s.Gpus.Where(x => !ReferenceEquals(x, g)))
        {
            lines.Add("Также: " + other.Name);
        }

        return new AnalysisCard("Видеокарта", g.Name, string.Join('\n', lines));
    }

    private static AnalysisCard Ram(HardwareSnapshot s)
    {
        if (s.Memory.Count == 0)
        {
            return new AnalysisCard("ОЗУ", "Нет данных", string.Empty);
        }

        string type = s.Memory.Select(m => m.Type).FirstOrDefault(t => t.Length > 0) ?? string.Empty;
        int count = s.Memory.Count;
        int configured = s.Memory.Max(m => m.ConfiguredMHz);
        int rated = s.Memory.Max(MemoryInfo.RatedSpeed);
        string speed = rated > configured ? $"{configured} МГц (паспорт {rated})" : $"{configured} МГц";
        string modules = string.Join(" + ", s.Memory.Select(m => HardwareText.BinarySize(m.CapacityBytes)));
        string details = $"{count} {HardwareText.Plural(count, "модуль", "модуля", "модулей")}: {modules}\n{speed}\n{MemoryInfo.ChannelText(MemoryInfo.DetectChannels(s.Memory))}";
        return new AnalysisCard("ОЗУ", $"{HardwareText.BinarySize(s.TotalMemoryBytes)} {type}".Trim(), details);
    }

    private static AnalysisCard SystemDisk(HardwareSnapshot s)
    {
        DiskInfo? d = s.SystemDisk;
        string free = s.SystemDriveSizeBytes > 0
            ? $"Свободно {HardwareText.DecimalSize(s.SystemDriveFreeBytes)} из {HardwareText.DecimalSize(s.SystemDriveSizeBytes)} ({Math.Round(100d * s.SystemDriveFreeBytes / s.SystemDriveSizeBytes)} %)"
            : string.Empty;
        if (d == null)
        {
            return new AnalysisCard("Системный диск", "Нет данных", free);
        }

        return new AnalysisCard("Системный диск", $"{MediaText(d.Media)} · {HardwareText.DecimalSize(d.SizeBytes)}", $"{d.Model}\n{free}".Trim());
    }

    private static AnalysisCard Monitor(HardwareSnapshot s)
    {
        if (s.Monitors.Count == 0)
        {
            return new AnalysisCard("Монитор", "Нет данных", string.Empty);
        }

        MonitorInfo first = s.Monitors[0];
        var lines = s.Monitors.Select(m =>
            $"{(s.Monitors.Count > 1 ? m.Name + ": " : string.Empty)}{m.Width}×{m.Height} · {m.CurrentHz} Гц" + (m.MaxHz > m.CurrentHz ? $" (макс. {m.MaxHz} Гц)" : " (максимум)"));
        return new AnalysisCard("Монитор", s.Monitors.Count > 1 ? $"{s.Monitors.Count} монитора" : first.Name, string.Join('\n', lines));
    }

    private static AnalysisCard Network(HardwareSnapshot s)
    {
        NetworkInfo? n = s.Networks.Where(x => x.IsConnected).OrderBy(x => x.IsWireless).FirstOrDefault();
        if (n == null)
        {
            return new AnalysisCard("Сеть", "Нет подключения", string.Join('\n', s.Networks.Select(x => x.Name)));
        }

        string kind = n.IsWireless ? "Wi-Fi" : "Кабель";
        string speed = n.SpeedBps > 0 ? " · " + HardwareText.NetworkSpeed(n.SpeedBps) : string.Empty;
        return new AnalysisCard("Сеть", kind + speed, n.Name);
    }

    private static AnalysisCard SystemCard(HardwareSnapshot s) =>
        new("Система", Or(s.Os.ProductName), $"{s.Os.DisplayVersion} · сборка {s.Os.BuildText}".TrimStart(' ', '·'));

    private static AnalysisCard Board(HardwareSnapshot s)
    {
        BoardInfo b = s.Board;
        string vendor = HardwareText.ShortVendor(b.Manufacturer);
        string model = HardwareText.CleanBoardProduct(b.Product);
        string value = $"{vendor} {model}".Trim();
        string bios = string.IsNullOrEmpty(b.BiosVersion) ? string.Empty : $"BIOS {b.BiosVersion} от {HardwareText.Date(b.BiosDate)}";
        if (s.IsLaptop && !string.IsNullOrWhiteSpace(b.SystemModel))
        {
            value = $"{HardwareText.ShortVendor(b.SystemManufacturer)} {b.SystemModel}".Trim();
        }

        return new AnalysisCard(s.IsLaptop ? "Ноутбук" : "Материнская плата", Or(value), bios);
    }

    private static AnalysisCard Disks(HardwareSnapshot s)
    {
        int n = s.Disks.Count;
        string lines = string.Join('\n', s.Disks.Select(d => $"{d.Model} — {MediaText(d.Media)}{(d.Bus.Length > 0 ? " " + d.Bus : string.Empty)}, {HardwareText.DecimalSize(d.SizeBytes)}"));
        return new AnalysisCard("Накопители", n == 0 ? "Нет данных" : $"{n} {HardwareText.Plural(n, "диск", "диска", "дисков")}", lines);
    }

    private static string MediaText(DiskMedia media) => media switch
    {
        DiskMedia.Nvme => "NVMe SSD",
        DiskMedia.Ssd => "SSD",
        DiskMedia.Hdd => "HDD",
        _ => "Диск",
    };

    private static string PcieGen(int gen) => gen switch
    {
        1 => "1.1",
        2 => "2.0",
        3 => "3.0",
        4 => "4.0",
        5 => "5.0",
        _ => gen.ToString(CultureInfo.InvariantCulture),
    };

    private static string Or(string value) => string.IsNullOrWhiteSpace(value) ? "Нет данных" : value;
}
