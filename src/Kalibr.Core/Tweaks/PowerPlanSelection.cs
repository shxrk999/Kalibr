using Kalibr.Core.Changes;

namespace Kalibr.Core.Tweaks;

internal static class PowerPlanProcessor
{
    public static bool Is(TweakContext ctx, string vendor) => ctx.Snapshot?.Cpu is { } cpu &&
        (cpu.Manufacturer.Contains(vendor, StringComparison.OrdinalIgnoreCase) || cpu.Name.Contains(vendor, StringComparison.OrdinalIgnoreCase));
}

public sealed class UnlockUltimatePowerPlanTweak : Tweak
{
    public override string Id => "power-plan-unlock";
    public override string Title => "Разблокировать «Максимальную производительность»";
    public override string Description => "Возвращает в список штатную схему Windows «Максимальная производительность», если она отсутствует. Выбор активной схемы сохраняется.";
    public override bool IsRecommended(TweakContext ctx) => false;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new PowerSchemeChange(ctx.Power, Title, PowerGuids.Ultimate, activate: false);
    }
}

public sealed class BalancedPowerPlanTweak : Tweak
{
    public override string Id => "power-balanced";
    public override string Title => "План питания «Сбалансированная» (AMD)";
    public override string Description => "Включает стандартную сбалансированную схему Windows. Рекомендуется для ПК с AMD после анализа.";
    public override bool DependsOnHardware => true;
    public override bool IsRecommended(TweakContext ctx) => PowerPlanProcessor.Is(ctx, "AMD");
    public override string? UnsupportedReason(TweakContext ctx) => ctx.Snapshot == null ? "Нужен анализ ПК" :
        PowerPlanProcessor.Is(ctx, "AMD") ? null : "Только для процессоров AMD";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new PowerSchemeChange(ctx.Power, Title, PowerGuids.Balanced);
    }
}
