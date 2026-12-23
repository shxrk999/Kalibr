using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kalibr.Core.Hardware;
using Kalibr.Core.Stability;
using Kalibr.Platform.SystemImpl;

namespace Kalibr.Platform.Stability;

/// <summary>Данные для проверки стабильности: системный журнал, состояние дисков, процессор. Только чтение.</summary>
public static partial class StabilityReader
{
    private static readonly XNamespace EventNs = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>Собрать отчёт. Части, которые не прочитались, попадают в Warnings.</summary>
    public static StabilityReport Check(Action<string>? progress = null, CancellationToken token = default)
    {
        var warnings = new List<string>();
        progress?.Invoke("Проверка стабильности: системный журнал");
        List<StabilityEvent> events = Try(warnings, "системный журнал", () => ReadEvents(StabilityAnalyzer.Days, token)) ?? new();
        events.AddRange(Try(warnings, "результат проверки памяти", ReadMemoryDiagnostics) ?? new());
        token.ThrowIfCancellationRequested();

        progress?.Invoke("Проверка стабильности: состояние дисков");
        IReadOnlyList<DiskHealth> disks = Try(warnings, "состояние дисков", ReadDisks) ?? Array.Empty<DiskHealth>();
        bool x99 = Try(warnings, "процессор", () => (bool?)CpuModel.Parse(ProcessorName()).IsX99Xeon) ?? false;
        return StabilityAnalyzer.Analyze(events, disks, x99, DateTime.Now, warnings);
    }

    /// <summary>События нужных источников из журнала System за <paramref name="days"/> дней (EventLogReader, XPath-фильтр).</summary>
    public static List<StabilityEvent> ReadEvents(int days, CancellationToken token = default)
    {
        string providers = string.Join(" or ", StabilityAnalyzer.Providers.Select(p => $"@Name='{p}'"));
        long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        string xpath = $"*[System[Provider[{providers}] and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        return Read(xpath, int.MaxValue, token);
    }

    /// <summary>Последние результаты «Проверки памяти Windows» (без ограничения по дате).</summary>
    public static List<StabilityEvent> ReadMemoryDiagnostics() =>
        Read($"*[System[Provider[@Name='{StabilityAnalyzer.MemoryDiagnostics}'] and (EventID=1201 or EventID=1202)]]", 5, CancellationToken.None, newestFirst: true);

    private static List<StabilityEvent> Read(string xpath, int max, CancellationToken token, bool newestFirst = false)
    {
        var result = new List<StabilityEvent>();
        var query = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = newestFirst };
        using var reader = new EventLogReader(query);
        for (EventRecord? record = reader.ReadEvent(); record != null && result.Count < max; record = reader.ReadEvent())
        {
            using (record)
            {
                token.ThrowIfCancellationRequested();
                result.Add(Convert(record));
            }
        }

        return result;
    }

    private static StabilityEvent Convert(EventRecord record)
    {
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            XElement? eventData = XDocument.Parse(record.ToXml()).Root?.Element(EventNs + "EventData");
            int index = 0;
            foreach (XElement d in eventData?.Elements(EventNs + "Data") ?? Enumerable.Empty<XElement>())
            {
                string key = (string?)d.Attribute("Name") ?? index.ToString(CultureInfo.InvariantCulture);
                data[key] = d.Value;
                index++;
            }
        }
        catch (System.Xml.XmlException)
        {
            // Повреждённая запись — без данных.
        }

        string provider = record.ProviderName ?? string.Empty;
        string? message = null;
        if (record.Id == 1001 && (provider.Equals(StabilityAnalyzer.WerSystem, StringComparison.OrdinalIgnoreCase) || provider.Equals(StabilityAnalyzer.BugCheck, StringComparison.OrdinalIgnoreCase)))
        {
            message = SafeMessage(record); // код синего экрана может быть только в тексте
        }

        return new StabilityEvent
        {
            Time = record.TimeCreated ?? DateTime.MinValue,
            Provider = provider,
            Id = record.Id,
            Level = record.Level ?? 0,
            Data = data,
            Message = message,
        };
    }

    private static string? SafeMessage(EventRecord record)
    {
        try
        {
            return record.FormatDescription();
        }
        catch (EventLogException)
        {
            return null;
        }
    }

    /// <summary>Get-PhysicalDisk + Get-StorageReliabilityCounter (нужны права администратора) и SMART PredictFailure.</summary>
    public static IReadOnlyList<DiskHealth> ReadDisks()
    {
        const string script =
            "$r = @(Get-PhysicalDisk | ForEach-Object { $c = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; " +
            "[pscustomobject]@{ Number=[string]$_.DeviceId; Name=$_.FriendlyName; Media=[string]$_.MediaType; Bus=[string]$_.BusType; Health=[string]$_.HealthStatus; Size=$_.Size; " +
            "Wear=$c.Wear; Temp=$c.Temperature; Hours=$c.PowerOnHours; ReadErr=$c.ReadErrorsTotal; ReadUnc=$c.ReadErrorsUncorrected; WriteUnc=$c.WriteErrorsUncorrected } }); " +
            "ConvertTo-Json -InputObject $r -Compress";
        (int code, string output) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"", 60);
        int start = output.IndexOf('[');
        if (code != 0 || start < 0)
        {
            throw new InvalidOperationException("Get-PhysicalDisk не ответил: " + Shorten(output));
        }

        var smart = ReadPredictFailure();
        var disks = new List<DiskHealth>();
        using JsonDocument doc = JsonDocument.Parse(output[start..(output.LastIndexOf(']') + 1)]);
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            string name = Str(e, "Name") ?? "Диск";
            if (!int.TryParse(Str(e, "Number"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                continue;
            }

            disks.Add(new DiskHealth
            {
                Number = number,
                Name = name.Trim(),
                MediaType = Str(e, "Media"),
                BusType = Str(e, "Bus"),
                HealthStatus = Str(e, "Health"),
                SizeBytes = Long(e, "Size") ?? 0,
                WearPercent = (int?)Long(e, "Wear"),
                TemperatureC = (int?)Long(e, "Temp"),
                PowerOnHours = (int?)Long(e, "Hours"),
                ReadErrors = Long(e, "ReadErr"),
                ReadErrorsUncorrected = Long(e, "ReadUnc"),
                WriteErrorsUncorrected = Long(e, "WriteUnc"),
                PredictFailure = MatchSmart(smart, name),
            });
        }

        return disks.OrderBy(d => d.Number).ToList();
    }

    /// <summary>SMART: root\wmi MSStorageDriver_FailurePredictStatus — InstanceName вида «SCSI\Disk&amp;Ven_&amp;Prod_KINGSTON_SA400S3\…».</summary>
    private static List<(string Product, bool Predict)> ReadPredictFailure()
    {
        var list = new List<(string, bool)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus");
            searcher.Options.Timeout = TimeSpan.FromSeconds(15);
            foreach (ManagementBaseObject row in searcher.Get())
            {
                Match m = SmartProduct().Match(row["InstanceName"]?.ToString() ?? string.Empty);
                if (m.Success)
                {
                    list.Add((m.Groups[1].Value, row["PredictFailure"] is bool b && b));
                }
            }
        }
        catch (ManagementException)
        {
            // SMART недоступен (NVMe без поддержки, виртуальный диск) — не ошибка.
        }

        return list;
    }

    internal static bool? MatchSmart(List<(string Product, bool Predict)> smart, string friendlyName)
    {
        string normalized = friendlyName.Trim().Replace(' ', '_');
        foreach ((string product, bool predict) in smart)
        {
            if (product.Length >= 4 && normalized.StartsWith(product, StringComparison.OrdinalIgnoreCase))
            {
                return predict;
            }
        }

        return null;
    }

    /// <summary>Запустить «Проверку памяти Windows» (mdsched.exe показывает свой выбор: перезагрузить сейчас или при следующем включении).</summary>
    public static void StartMemoryDiagnostics() =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mdsched.exe")) { UseShellExecute = true });

    private static string ProcessorName()
    {
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return key?.GetValue("ProcessorNameString") as string ?? string.Empty;
    }

    private static T? Try<T>(List<string> warnings, string what, Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            warnings.Add($"{what}: {ex.Message}");
            return null;
        }
    }

    private static bool? Try(List<string> warnings, string what, Func<bool?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"{what}: {ex.Message}");
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;

    private static string Shorten(string s) => s.Length > 200 ? s[..200] + "…" : s;

    [GeneratedRegex(@"Prod_([^\\&]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SmartProduct();
}
