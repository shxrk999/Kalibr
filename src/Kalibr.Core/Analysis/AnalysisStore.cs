using System.Text.Encodings.Web;
using System.Text.Json;
using Kalibr.Core.Hardware;
using Kalibr.Core.State;

namespace Kalibr.Core.Analysis;

/// <summary>Последний результат анализа (analysis.json) — для оптимизации и проверки после обновлений.</summary>
public sealed class AnalysisStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string path;

    public AnalysisStore(string path)
    {
        this.path = path;
    }

    public HardwareSnapshot? Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using FileStream stream = File.OpenRead(path);
            HardwareSnapshot? s = JsonSerializer.Deserialize<HardwareSnapshot>(stream, Options);
            if (s?.Cpu?.Name == null || s.Cpu.Manufacturer == null || s.Os == null || s.Board == null ||
                s.Gpus == null || s.Gpus.Any(g => g?.Name == null) ||
                s.Memory == null || s.Memory.Any(m => m?.PartNumber == null || m.DeviceLocator == null || m.BankLabel == null) ||
                s.Disks == null || s.Disks.Any(d => d?.Model == null) ||
                s.Monitors == null || s.Monitors.Any(m => m?.Name == null) ||
                s.Networks == null || s.Networks.Any(n => n?.Name == null) || s.Warnings == null)
            {
                return null;
            }
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(HardwareSnapshot snapshot)
    {
        using var guard = new DataFileLock(path);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
