using Kalibr.Core.Changes;
using Kalibr.Core.Hardware;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tweaks;

/// <summary>Всё, что нужно настройке: результат анализа и доступ к системе.</summary>
public sealed class TweakContext
{
    public required IRegistry Registry { get; init; }

    public required IServiceManager Services { get; init; }

    public required IScheduledTasks Tasks { get; init; }

    public required IEventLogs EventLogs { get; init; }

    public required IPowerSchemes Power { get; init; }

    public required ISystemParameters Spi { get; init; }

    public required INvidiaSettings Nvidia { get; init; }

    public required IDisplayModes Displays { get; init; }

    public required IReservedStorage ReservedStorage { get; init; }

    public required ITaskbarPins Taskbar { get; init; }

    public required INetworkAdapters Network { get; init; }

    public required IShellActions Shell { get; init; }
    public IMemoryCompression? MemoryCompression { get; init; }
    public IGpuScaling? GpuScaling { get; init; }

    /// <summary>Результат анализа ПК (null — анализа ещё не было).</summary>
    public HardwareSnapshot? Snapshot { get; init; }

    /// <summary>Сборка Windows (из реестра, даже без анализа).</summary>
    public int WindowsBuild { get; init; }

    /// <summary>Объём ОЗУ в байтах (даже без анализа).</summary>
    public long TotalMemoryBytes { get; init; }

    /// <summary>Свободно на системном диске, байт.</summary>
    public long SystemDriveFreeBytes { get; init; }

    public bool IsWindows11 => WindowsBuild >= 22000;

    public bool IsLaptop => Snapshot?.IsLaptop ?? false;

    public GpuInfo? Gpu => Snapshot?.PrimaryGpu;
}

/// <summary>Результат применения настройки.</summary>
public sealed record TweakResult(Tweak Tweak, IReadOnlyList<ChangeResult> Changes, IReadOnlyList<string> Notes)
{
    public bool Ok => Changes.All(c => c.IsOk);

    public int Skipped => Changes.Count(c => c.Outcome == ChangeOutcome.Skipped && c.Message != "Нет на этом ПК");
}

/// <summary>Пункт раздела «Оптимизация».</summary>
public abstract class Tweak
{
    public abstract string Id { get; }

    public abstract string Title { get; }

    /// <summary>Описание — видно при выборе строки и в подсказке.</summary>
    public abstract string Description { get; }

    /// <summary>Нужна перезагрузка, чтобы изменения вступили в силу.</summary>
    public virtual bool NeedsReboot => false;

    /// <summary>Пункт оформления: после него предлагается перезапустить проводник.</summary>
    public virtual bool AffectsExplorer => false;

    /// <summary>Причина, по которой пункт не поддерживается на этом ПК (null — поддерживается).</summary>
    public virtual string? UnsupportedReason(TweakContext ctx) => null;

    /// <summary>Рекомендован ли пункт для этого железа (галочка ставится только у рекомендованных и не применённых).</summary>
    public virtual bool IsRecommended(TweakContext ctx) => true;

    /// <summary>Пункт зависит от железа (без анализа рекомендация может быть неточной).</summary>
    public virtual bool DependsOnHardware => false;

    public abstract IEnumerable<IChange> Changes(TweakContext ctx);

    /// <summary>Применение. По умолчанию — все изменения по порядку.</summary>
    public virtual TweakResult Apply(TweakContext ctx, ChangeExecutor executor, CancellationToken token)
    {
        IReadOnlyList<ChangeResult> results = executor.ExecuteAll(Changes(ctx), Id, token);
        return new TweakResult(this, results, Array.Empty<string>());
    }

    /// <summary>Действия после применения и после отката (разослать уведомления, применить параметры).</summary>
    public virtual void AfterChange(TweakContext ctx)
    {
    }

    protected static RegistryValueChange Reg(TweakContext ctx, string key, string name, int value, string title) =>
        new(ctx.Registry, key, name, RegValue.Dword(value), title);

    protected static RegistryValueChange RegU(TweakContext ctx, string key, string name, uint value, string title) =>
        new(ctx.Registry, key, name, RegValue.Dword(value), title);

    protected static RegistryValueChange RegS(TweakContext ctx, string key, string name, string value, string title) =>
        new(ctx.Registry, key, name, RegValue.Str(value), title);
}
