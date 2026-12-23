using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Autoruns;

/// <summary>
/// Включить или отключить запись StartupApproved (как Диспетчер задач). Вид «registry» — откат через RegistryRestorer.
/// </summary>
public sealed class StartupApprovedChange : IChange
{
    private readonly IRegistry registry;
    private readonly string key;
    private readonly string name;
    private readonly bool enable;
    private readonly Func<DateTime> clock;

    public StartupApprovedChange(IRegistry registry, string key, string name, bool enable, string title, Func<DateTime>? clock = null)
    {
        this.registry = registry;
        this.key = RegPath.Normalize(key);
        this.name = name;
        this.enable = enable;
        this.clock = clock ?? (() => DateTime.UtcNow);
        Title = title;
    }

    public string Kind => RegistryValueChange.KindName;

    public string Target => RegPath.ValueTarget(key, name);

    public string Title { get; }

    private byte[]? Current => registry.GetValue(key, name)?.Data as byte[];

    public bool IsApplied() => AutorunRules.IsApprovedEnabled(Current) == enable;

    public RollbackEntry Capture() => new RegistryValueChange(registry, key, name, RegValue.Bin(), Title).Capture();

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply() => registry.SetValue(key, name, RegValue.Bin(enable ? AutorunRules.EnabledValue() : AutorunRules.DisabledValue(clock())));

    public string DescribeCurrent() => AutorunRules.IsApprovedEnabled(Current) ? "включено" : "отключено";

    public string DescribeTarget() => enable ? "включено" : "отключено";
}

/// <summary>Удалить значение реестра (вернуть «как по умолчанию»). Вид «registry» — откат восстанавливает значение.</summary>
public sealed class RegistryDeleteValueChange : IChange
{
    private readonly IRegistry registry;
    private readonly string key;
    private readonly string name;

    public RegistryDeleteValueChange(IRegistry registry, string key, string name, string title)
    {
        this.registry = registry;
        this.key = RegPath.Normalize(key);
        this.name = name;
        Title = title;
    }

    public string Kind => RegistryValueChange.KindName;

    public string Target => RegPath.ValueTarget(key, name);

    public string Title { get; }

    public bool IsApplied() => registry.GetValue(key, name) == null;

    public RollbackEntry Capture() => new RegistryValueChange(registry, key, name, RegValue.Bin(), Title).Capture();

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply() => registry.DeleteValue(key, name);

    public string DescribeCurrent() => registry.GetValue(key, name)?.Describe() ?? "нет значения";

    public string DescribeTarget() => "нет значения (по умолчанию)";
}

/// <summary>Тип запуска службы (и, при необходимости, запуск). Вид «service» — откат через ServiceRestorer.</summary>
public sealed class ServiceStartTypeChange : IChange
{
    private readonly IServiceManager services;
    private readonly ServiceStart start;
    private readonly bool startNow;

    public ServiceStartTypeChange(IServiceManager services, string name, ServiceStart start, bool startNow, string title)
    {
        this.services = services;
        Target = name;
        this.start = start;
        this.startNow = startNow;
        Title = title;
    }

    public string Kind => ServiceDisableChange.KindName;

    public string Target { get; }

    public string Title { get; }

    public bool IsAvailable() => services.Get(Target) != null;

    public bool IsApplied() => services.Get(Target)?.Start == start;

    public RollbackEntry Capture()
    {
        ServiceState s = services.Get(Target) ?? throw new InvalidOperationException($"Служба {Target} не найдена");
        return new RollbackEntry
        {
            Kind = Kind,
            Target = Target,
            Title = Title,
            Data =
            {
                ["start"] = ((int)s.Start).ToString(CultureInfo.InvariantCulture),
                ["delayed"] = s.DelayedAutoStart ? "1" : "0",
                ["running"] = s.Running ? "1" : "0",
            },
        };
    }

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        services.SetStart(Target, start, false);
        if (startNow)
        {
            services.Start(Target, TimeSpan.FromSeconds(30));
        }
    }

    public string DescribeCurrent() => services.Get(Target) is { } s ? ServiceText.Describe(s.Start, s.DelayedAutoStart) : "нет службы";

    public string DescribeTarget() => ServiceText.Describe(start, false) + (startNow ? ", запустить" : string.Empty);
}

/// <summary>Изменения для отключения и включения записи автозагрузки. Ничего не удаляется.</summary>
public static class AutorunChanges
{
    public const string EdgePolicyKey = @"HKLM\SOFTWARE\Policies\Microsoft\Edge";

    public static IReadOnlyList<IChange> For(AutorunEntry e, bool enable, IRegistry registry, IScheduledTasks tasks, IServiceManager services) => e.Kind switch
    {
        AutorunKind.Registry or AutorunKind.StartupFolder => new IChange[] { new StartupApprovedChange(registry, e.ApprovedKey, e.ValueName, enable, $"Автозагрузка: {e.Name}") },
        AutorunKind.Task => new IChange[] { new TaskDisableChange(tasks, e.Key, $"Задача: {e.Name}", enable) },
        AutorunKind.Service when EdgeStartup.IsUpdateService(e.Key) => new IChange[]
        {
            enable
                ? new ServiceStartTypeChange(services, e.Key, ServiceStart.Manual, false, $"Служба: {e.Name} — вручную")
                : new ServiceDisableChange(services, e.Key, $"Служба: {e.Name}", requireStopped: true),
        },
        AutorunKind.Service => new IChange[]
        {
            enable
                ? new ServiceStartTypeChange(services, e.Key, ServiceStart.Automatic, true, $"Служба: {e.Name}")
                : new ServiceStartTypeChange(services, e.Key, ServiceStart.Manual, false, $"Служба: {e.Name} — вручную"),
        },
        _ => new IChange[]
        {
            enable
                ? new RegistryDeleteValueChange(registry, EdgePolicyKey, e.ValueName, e.Name)
                : new RegistryValueChange(registry, EdgePolicyKey, e.ValueName, RegValue.Dword(0), e.Name),
        },
    };
}
