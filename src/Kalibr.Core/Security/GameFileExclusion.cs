using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Security;

public interface IDefenderFileExclusions
{
    bool Contains(string path);
    void Add(string path);
    void Remove(string path);
}

public sealed class GameFileExclusion : IChange
{
    public const string KindName = "defender-game-file";
    private readonly IDefenderFileExclusions files;

    public GameFileExclusion(IDefenderFileExclusions files, string path)
    {
        this.files = files;
        // Defender интерпретирует переменные среды и шаблоны. Здесь допустим только точный путь к одному файлу.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.IndexOfAny(['%', '*', '?']) >= 0 || path.IndexOf(':', 2) >= 0 ||
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Выберите локальный исполняемый файл Steam или игры.");
        }

        Target = Path.GetFullPath(path);
    }

    public string Kind => KindName;
    public string Target { get; }
    public string Title => $"Исключение Defender для файла {Target}";
    public bool IsAvailable() => File.Exists(Target);
    public bool IsApplied() => files.Contains(Target);
    public RollbackEntry Capture() => new()
    {
        Kind = Kind, Target = Target, Title = Title, Data = { ["existed"] = IsApplied() ? "1" : "0" },
    };
    public void Apply() => files.Add(Target);
    public string DescribeCurrent() => IsApplied() ? "в исключениях" : "проверяется";
    public string DescribeTarget() => "в исключениях";
}

public sealed class GameFileExclusionRestorer(IDefenderFileExclusions files) : IRestorer
{
    public string Kind => GameFileExclusion.KindName;

    public void Restore(RollbackEntry entry)
    {
        var file = new GameFileExclusion(files, entry.Target);
        if (entry.Data.GetValueOrDefault("existed") == "0" && file.IsApplied())
        {
            files.Remove(file.Target);
            if (file.IsApplied())
            {
                throw new InvalidOperationException("Defender сохранил исключение.");
            }
        }
    }
}
