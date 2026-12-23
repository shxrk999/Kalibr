using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kalibr.Core.State;

/// <summary>Настройки и память программы (settings.json).</summary>
public sealed class AppState
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

    /// <summary>Применённые пункты «Оптимизации».</summary>
    public List<string> AppliedTweaks { get; set; } = new();

    /// <summary>Параметры, которые Windows не дала изменить: пункт → ключи изменений.</summary>
    public Dictionary<string, List<string>> SkippedTargets { get; set; } = new();

    /// <summary>Сборка Windows при последнем запуске: CurrentBuildNumber.UBR (для проверки после обновлений).</summary>
    public string? LastBuild { get; set; }

    /// <summary>Значения разгона видеокарты (для «Применять при входе в Windows»).</summary>
    public Kalibr.Core.Gpu.GpuOcValues? Gpu { get; set; }

    public IReadOnlySet<string> SkippedFor(string tweakId) =>
        SkippedTargets.TryGetValue(tweakId, out List<string>? list)
            ? list.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public void MarkApplied(string tweakId, IEnumerable<string> skipped)
    {
        if (!AppliedTweaks.Contains(tweakId))
        {
            AppliedTweaks.Add(tweakId);
        }

        var list = skipped.ToList();
        if (list.Count > 0)
        {
            SkippedTargets[tweakId] = list;
        }
        else
        {
            SkippedTargets.Remove(tweakId);
        }
    }

    public void MarkRestored(string tweakId)
    {
        AppliedTweaks.Remove(tweakId);
        SkippedTargets.Remove(tweakId);
    }

    public void MarkAllRestored()
    {
        AppliedTweaks.Clear();
        SkippedTargets.Clear();
    }
}

/// <summary>Хранение AppState с атомарной записью.</summary>
public sealed class AppStateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object sync = new();
    private readonly string? path;

    public AppStateStore(string? path)
    {
        this.path = path == null ? null : Path.GetFullPath(path);
        Current = Load();
    }

    public AppState Current { get; private set; }

    public string? RecoveryMessage { get; private set; }

    public void Update(Action<AppState> change)
    {
        lock (sync)
        {
            if (path == null)
            {
                change(Current);
                return;
            }

            using var guard = new DataFileLock(path);
            AppState next = Load(forUpdate: true);
            change(next);
            MirroredFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(next, Options));
            Current = next;
        }
    }

    private AppState Load(bool forUpdate = false)
    {
        if (path == null)
        {
            return new AppState();
        }

        try
        {
            try
            {
                return Read(path);
            }
            catch (Exception ex) when (ex is JsonException or FileNotFoundException)
            {
                AppState recovered;
                try
                {
                    recovered = Read(path + ".bak");
                    RecoveryMessage = "Настройки прочитаны из резервной копии. Автоматический разгон и ручные обороты отключены до подтверждения.";
                }
                catch (Exception backupError) when (backupError is FileNotFoundException or JsonException)
                {
                    if (ex is FileNotFoundException && backupError is FileNotFoundException)
                    {
                        return new AppState();
                    }
                    RecoveryMessage = "Не удалось восстановить настройки Калибра. Используются исходные значения.";
                    recovered = new AppState();
                }
                // В резервной копии может остаться прежний разгон. Повторный запуск
                // и ручные обороты пользователь включает только после проверки.
                if (recovered.Gpu != null)
                {
                    recovered.Gpu = recovered.Gpu with { ApplyAtLogon = false, FanManual = false };
                }
                if (forUpdate && ex is JsonException)
                {
                    File.Copy(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
                }
                return recovered;
            }
        }
        catch (Exception ex) when (!forUpdate && ex is IOException or UnauthorizedAccessException)
        {
            RecoveryMessage = "Настройки Калибра недоступны для чтения. Автоматический разгон пропущен.";
            return new AppState();
        }
    }

    private static AppState Read(string file)
    {
        var value = JsonSerializer.Deserialize<AppState>(File.ReadAllText(file), Options);
        if (value?.AppliedTweaks == null || value.AppliedTweaks.Any(string.IsNullOrWhiteSpace) ||
            value.SkippedTargets == null || value.SkippedTargets.Values.Any(list => list == null || list.Any(string.IsNullOrWhiteSpace)))
        {
            throw new JsonException("Неверная структура настроек Калибра.");
        }
        return value;
    }
}
