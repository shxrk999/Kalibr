using Kalibr.Core.Model;

namespace Kalibr.Core.Stability;

/// <summary>Событие системного журнала Windows (только нужные поля).</summary>
public sealed record StabilityEvent
{
    public required DateTime Time { get; init; }

    public required string Provider { get; init; }

    public required int Id { get; init; }

    /// <summary>Уровень: 1 — критическое, 2 — ошибка, 3 — предупреждение, 4 — сведения.</summary>
    public int Level { get; init; }

    /// <summary>Данные события: именованные (BugcheckCode) или по порядку («0», «1», …).</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = new Dictionary<string, string>();

    public string? Message { get; init; }

    public string? Get(string name) => Data.TryGetValue(name, out string? v) ? v : null;
}

/// <summary>Состояние физического диска (Get-PhysicalDisk + Get-StorageReliabilityCounter + SMART).</summary>
public sealed record DiskHealth
{
    /// <summary>Номер диска (как в \Device\HarddiskN).</summary>
    public required int Number { get; init; }

    public required string Name { get; init; }

    public string? MediaType { get; init; }

    public string? BusType { get; init; }

    /// <summary>Healthy / Warning / Unhealthy (или числа 0/1/2).</summary>
    public string? HealthStatus { get; init; }

    public long SizeBytes { get; init; }

    /// <summary>Износ SSD, % (0 — новый).</summary>
    public int? WearPercent { get; init; }

    public int? TemperatureC { get; init; }

    public int? PowerOnHours { get; init; }

    public long? ReadErrors { get; init; }

    public long? ReadErrorsUncorrected { get; init; }

    public long? WriteErrorsUncorrected { get; init; }

    /// <summary>SMART: диск сам предупреждает о скором отказе.</summary>
    public bool? PredictFailure { get; init; }
}

/// <summary>Группа событий: сколько раз, когда последний и вероятная причина.</summary>
public sealed record StabilityGroup
{
    public required string Key { get; init; }

    public required Severity Severity { get; init; }

    public required string Title { get; init; }

    public required int Count { get; init; }

    public DateTime? Last { get; init; }

    public required string Conclusion { get; init; }

    /// <summary>Подробности: даты, коды, устройства.</summary>
    public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();
}

/// <summary>Вывод по одному диску.</summary>
public sealed record DiskVerdict(DiskHealth Disk, Severity Severity, string Summary, IReadOnlyList<string> Facts);

public sealed record StabilityReport
{
    public required DateTime CheckedAt { get; init; }

    public required int Days { get; init; }

    public IReadOnlyList<StabilityGroup> Groups { get; init; } = Array.Empty<StabilityGroup>();

    public IReadOnlyList<DiskVerdict> Disks { get; init; } = Array.Empty<DiskVerdict>();

    /// <summary>Что не удалось прочитать.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>Текст проверки стабильности для отчёта.</summary>
public static class StabilityText
{
    public static string Format(StabilityReport r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"ПРОВЕРКА СТАБИЛЬНОСТИ ({r.CheckedAt.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)}, журнал за {r.Days} дней)");
        foreach (StabilityGroup g in r.Groups)
        {
            sb.AppendLine($"[{Labels.Of(g.Severity)}] {g.Title}" + (g.Count > 0 ? $" — {g.Count} {Kalibr.Core.Hardware.HardwareText.Plural(g.Count, "раз", "раза", "раз")}" : string.Empty) +
                          (g.Last is DateTime last ? $", последний {last.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty));
            sb.AppendLine("    " + g.Conclusion);
        }

        sb.AppendLine();
        sb.AppendLine("СОСТОЯНИЕ ДИСКОВ");
        foreach (DiskVerdict d in r.Disks)
        {
            sb.AppendLine($"[{Labels.Of(d.Severity)}] Диск {d.Disk.Number}: {d.Disk.Name} — {d.Summary}");
            if (d.Facts.Count > 0)
            {
                sb.AppendLine("    " + string.Join(", ", d.Facts));
            }
        }

        foreach (string w in r.Warnings)
        {
            sb.AppendLine("Не удалось прочитать: " + w);
        }

        return sb.ToString();
    }
}
