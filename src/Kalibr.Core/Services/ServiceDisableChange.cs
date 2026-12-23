using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Services;

/// <summary>Тип запуска службы (значения как в SERVICE_*_START).</summary>
public enum ServiceStart
{
    Boot = 0,
    System = 1,
    Automatic = 2,
    Manual = 3,
    Disabled = 4,
}

public sealed record ServiceState(string Name, string DisplayName, ServiceStart Start, bool DelayedAutoStart, bool Running)
{
    public bool PausedOrPending { get; init; }
}

public interface IServiceManager
{
    /// <summary>null, если такой службы нет.</summary>
    ServiceState? Get(string name);

    void SetStart(string name, ServiceStart start, bool delayedAutoStart);

    void Stop(string name, TimeSpan timeout);

    void Start(string name, TimeSpan timeout);
}

public static class ServiceText
{
    public static string Describe(ServiceStart start, bool delayed) => start switch
    {
        ServiceStart.Automatic when delayed => "Автоматически (отложенный запуск)",
        ServiceStart.Automatic => "Автоматически",
        ServiceStart.Manual => "Вручную",
        ServiceStart.Disabled => "Отключена",
        ServiceStart.Boot => "При загрузке",
        ServiceStart.System => "Системная",
        _ => start.ToString(),
    };
}

/// <summary>Отключить и остановить службу.</summary>
public sealed class ServiceDisableChange : IChange
{
    public const string KindName = "service";
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private readonly IServiceManager services;

    private readonly bool requireStopped;

    public ServiceDisableChange(IServiceManager services, string serviceName, string title, bool requireStopped = false)
    {
        this.services = services;
        this.requireStopped = requireStopped;
        ServiceName = serviceName;
        Title = title;
    }

    public string Kind => KindName;

    public string ServiceName { get; }

    public string Target => ServiceName;

    public string Title { get; }

    public bool IsAvailable() => services.Get(ServiceName) != null;

    public bool IsApplied() => services.Get(ServiceName) is { Start: ServiceStart.Disabled } s &&
        (!requireStopped || (!s.Running && !s.PausedOrPending));

    public RollbackEntry Capture()
    {
        ServiceState state = services.Get(ServiceName) ?? throw new InvalidOperationException($"Служба {ServiceName} не найдена");
        return new RollbackEntry
        {
            Kind = Kind,
            Target = Target,
            Title = Title,
            Data =
            {
                ["start"] = ((int)state.Start).ToString(CultureInfo.InvariantCulture),
                ["delayed"] = state.DelayedAutoStart ? "1" : "0",
                ["running"] = state.Running ? "1" : "0",
            },
        };
    }

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        services.SetStart(ServiceName, ServiceStart.Disabled, false);
        try
        {
            services.Stop(ServiceName, StopTimeout);
        }
        catch (Exception ex) when (!requireStopped && ex is (TimeoutException or InvalidOperationException))
        {
            // Тип запуска уже «Отключена»; служба остановится после перезагрузки.
        }
    }

    public string DescribeCurrent()
    {
        ServiceState? state = services.Get(ServiceName);
        if (state == null)
        {
            return "нет службы";
        }

        return ServiceText.Describe(state.Start, state.DelayedAutoStart) + (state.Running ? ", работает" : ", остановлена");
    }

    public string DescribeTarget() => "Отключена, остановлена";
}

/// <summary>Возвращает тип запуска службы и запускает её, если она работала.</summary>
public sealed class ServiceRestorer : IRestorer
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private readonly IServiceManager services;

    public ServiceRestorer(IServiceManager services)
    {
        this.services = services;
    }

    public string Kind => ServiceDisableChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        var start = (ServiceStart)int.Parse(entry.Data["start"] ?? "3", CultureInfo.InvariantCulture);
        bool delayed = entry.Data.TryGetValue("delayed", out string? d) && d == "1";
        bool running = entry.Data.TryGetValue("running", out string? r) && r == "1";

        if (services.Get(entry.Target) == null)
        {
            // Службы больше нет (удалена обновлением) — восстанавливать нечего.
            return;
        }

        services.SetStart(entry.Target, start, delayed);
        if (Autoruns.EdgeStartup.IsUpdateService(entry.Target) &&
            (services.Get(entry.Target) is not { } restored || restored.Start != start ||
             (start == ServiceStart.Automatic && restored.DelayedAutoStart != delayed)))
            throw new InvalidOperationException($"Windows не подтвердила возврат типа запуска {entry.Target}.");
        if (running && start != ServiceStart.Disabled)
        {
            services.Start(entry.Target, StartTimeout);
        }
    }
}
