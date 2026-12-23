using System.Globalization;
using Kalibr.Core.Changes;

namespace Kalibr.Core.Tweaks;

public sealed class NvidiaUnlimitedShaderCacheTweak : Tweak
{
    // PS_SHADERDISKCACHE_ID и PS_SHADERDISKCACHE_MAX_SIZE_ID из NvApiDriverSettings.h.
    private const uint CacheEnabled = 0x00198FFF;
    private const uint CacheSize = 0x00AC8497;

    public override string Id => "nvidia-unlimited-shader-cache";
    public override string Title => "Кэш шейдеров NVIDIA — без ограничения";
    public override string Description => "Включает дисковый кэш NVIDIA без ограничения размера со стороны драйвера. Кэш может занимать дополнительное место.";
    public override bool IsRecommended(TweakContext ctx) => false;
    public override string? UnsupportedReason(TweakContext ctx) => ctx.Nvidia.IsAvailable ? null : "Драйвер NVIDIA недоступен";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new NvidiaSettingChange(ctx.Nvidia, CacheEnabled, 1, "Дисковый кэш шейдеров", v => v == 0 ? "выкл." : "вкл.");
        yield return new NvidiaSettingChange(ctx.Nvidia, CacheSize, uint.MaxValue, "Размер дискового кэша шейдеров",
            v => v == uint.MaxValue ? "без ограничения" : v.ToString(CultureInfo.InvariantCulture));
    }
}

public sealed class NvidiaCudaP2Tweak : Tweak
{
    public const uint CudaForceP2 = 0x50166C5E;

    public override string Id => "nvidia-cuda-p2";
    public override string Title => "NVIDIA — CUDA Force P2 State выкл.";
    public override string Description => "Отключает принудительный переход в P2 для нагрузок CUDA в глобальном профиле драйвера.";
    public override bool IsRecommended(TweakContext ctx) => false;
    public override string? UnsupportedReason(TweakContext ctx) => ctx.Nvidia.IsAvailable ? null : "Драйвер NVIDIA недоступен";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new NvidiaSettingChange(ctx.Nvidia, CudaForceP2, 0, "CUDA — Force P2 State", v => v == 0 ? "выкл." : "вкл.");
    }
}
