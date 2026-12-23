using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tweaks;

public sealed class MemoryCompressionTweak : Tweak
{
    public override string Id => "memory-compression";
    public override string Title => "Сжатие оперативной памяти — выкл.";
    public override string Description => "Отключает сжатие памяти Windows. Может увеличить использование ОЗУ и файла подкачки. Исходное состояние можно вернуть откатом.";
    public override bool IsRecommended(TweakContext ctx) => false;
    public override bool NeedsReboot => true;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        if (ctx.MemoryCompression is { } memory)
        {
            yield return new MemoryCompressionChange(memory, Title);
        }
    }
}

public sealed class MemoryCompressionChange(IMemoryCompression memory, string title) : IChange
{
    public const string KindName = "memory-compression";
    public string Kind => KindName;
    public string Target => "MMAgent.MemoryCompression";
    public string Title => title;

    public bool IsAvailable() => memory.GetEnabled().HasValue;
    public bool IsApplied() => memory.GetEnabled() == false;
    public string DescribeCurrent() => memory.GetEnabled() switch { true => "вкл.", false => "выкл.", null => "нет данных" };
    public string DescribeTarget() => "выкл.";
    public void Apply() => memory.SetEnabled(false);

    public RollbackEntry Capture()
    {
        bool enabled = memory.GetEnabled() ?? throw new InvalidOperationException("Windows не сообщила состояние сжатия памяти");
        return new RollbackEntry { Kind = Kind, Target = Target, Title = Title, Data = { ["enabled"] = enabled ? "true" : "false" } };
    }
}

public sealed class MemoryCompressionRestorer(IMemoryCompression memory) : IRestorer
{
    public string Kind => MemoryCompressionChange.KindName;
    public void Restore(RollbackEntry entry) => memory.SetEnabled(bool.Parse(entry.Data["enabled"]!));
}
