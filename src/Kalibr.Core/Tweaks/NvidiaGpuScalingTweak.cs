using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tweaks;

public sealed class NvidiaGpuScalingTweak : Tweak
{
    public const string TweakId = "nvidia-gpu-scaling";
    public override string Id => TweakId;
    public override string Title => "Масштабирование на GPU NVIDIA";
    public override string Description => "Переносит масштабирование на GPU, сохраняя текущий режим изображения. Доступно для одного экрана, подключённого к NVIDIA.";
    public override bool IsRecommended(TweakContext ctx) => false;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        if (ctx.GpuScaling is { } api && api.Read() is { } current)
        {
            uint mode = current.Mode switch { 1 => 2u, 6 => 5u, 7 => 3u, 2 or 3 or 5 or 8 => current.Mode, _ => 0u };
            if (mode != 0)
            {
                yield return new GpuScalingChange(api, current.DisplayId, mode, Title);
            }
        }
    }
}

public sealed class GpuScalingChange(IGpuScaling api, uint displayId, uint mode, string title) : IChange
{
    public const string KindName = "gpu-scaling";
    public string Kind => KindName;
    public string Target => displayId.ToString(CultureInfo.InvariantCulture);
    public string Title => title;

    public bool IsAvailable() => api.Read()?.DisplayId == displayId;
    public bool IsApplied() => api.Read() is { } current && current.DisplayId == displayId && current.Mode == mode;
    public string DescribeCurrent() => IsApplied() ? "GPU" : "автоматически";
    public string DescribeTarget() => "GPU";
    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());
    public void Apply() => api.Set(displayId, mode);

    public RollbackEntry Capture()
    {
        if (api.Read() is not { } current || current.DisplayId != displayId)
        {
            throw new ChangeDeniedException("Конфигурация экранов изменилась");
        }

        return new RollbackEntry { Kind = Kind, Target = Target, Title = Title,
            Data = { ["mode"] = current.Mode.ToString(CultureInfo.InvariantCulture) } };
    }
}

public sealed class GpuScalingRestorer(IGpuScaling api) : IRestorer
{
    public string Kind => GpuScalingChange.KindName;

    public void Restore(RollbackEntry entry) => api.Set(uint.Parse(entry.Target, CultureInfo.InvariantCulture),
        uint.Parse(entry.Data["mode"]!, CultureInfo.InvariantCulture));
}
