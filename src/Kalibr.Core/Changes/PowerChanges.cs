using System.Globalization;
using Kalibr.Core.Rollback;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Changes;

/// <summary>GUID схем и параметров электропитания (проверены через powercfg /aliases и powercfg /q).</summary>
public static class PowerGuids
{
    /// <summary>Шаблон «Максимальная производительность» (Ultimate Performance).</summary>
    public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    /// <summary>Штатная схема «Высокая производительность».</summary>
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    public static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    public static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    public static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    public static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    public static readonly Guid UsbSelectiveSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    public static readonly Guid UsbLinkPower = new("d4e98f31-5ffe-4ce1-be31-1b38b384c009");
    public static readonly Guid SubPciExpress = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    public static readonly Guid Aspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");

}

/// <summary>Вернуть штатную схему в список или выбрать доступную схему.</summary>
public sealed class PowerSchemeChange : IChange
{
    public const string KindName = "powerscheme";
    public const string UnlockKind = "powerscheme-unlock";
    private readonly IPowerSchemes power;
    private readonly Guid scheme;
    private readonly bool activate;

    public PowerSchemeChange(IPowerSchemes power, string title, Guid scheme, bool activate = true)
    {
        this.power = power;
        this.scheme = scheme;
        this.activate = activate;
        Title = title;
    }

    public string Kind => activate ? KindName : UnlockKind;

    public string Target => scheme.ToString();

    public string Title { get; }

    public bool IsAvailable() => scheme == PowerGuids.Ultimate || power.Exists(scheme);
    public bool IsApplied() => power.Exists(scheme) && (!activate || power.GetActive() == scheme);

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data =
        {
            ["active"] = power.GetActive().ToString(),
            ["existed"] = power.Exists(scheme) ? "1" : "0",
        },
    };

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        if (activate)
        {
            power.SetActive(scheme);
            if (power.GetActive() != scheme)
            {
                throw new InvalidOperationException("Windows не переключила схему питания.");
            }
        }
        else if (scheme == PowerGuids.Ultimate && !power.Exists(scheme))
        {
            power.RestoreDefault(scheme);
        }
    }

    public string DescribeCurrent() => power.Exists(scheme)
        ? (power.GetActive() == scheme ? "активна" : "доступна, не активна")
        : "отсутствует в списке";

    public string DescribeTarget() => activate ? "активна" : "доступна в списке схем";
}

public sealed class PowerSchemeRestorer : IRestorer
{
    private readonly IPowerSchemes power;

    public PowerSchemeRestorer(IPowerSchemes power, bool restoreActive = true)
    {
        this.power = power;
        Kind = restoreActive ? PowerSchemeChange.KindName : PowerSchemeChange.UnlockKind;
    }

    public string Kind { get; }

    public void Restore(RollbackEntry entry)
    {
        Guid scheme = Guid.Parse(entry.Target);
        if (Kind == PowerSchemeChange.UnlockKind)
        {
            if (entry.Data.GetValueOrDefault("existed") != "1" && power.Exists(scheme))
            {
                if (power.GetActive() == scheme)
                {
                    throw new InvalidOperationException("Сначала переключитесь на другую схему питания");
                }

                power.Delete(scheme);
            }

            return;
        }

        if (Guid.TryParse(entry.Data.GetValueOrDefault("active"), out Guid previous) && power.Exists(previous))
        {
            power.SetActive(previous);
            if (power.GetActive() != previous)
            {
                throw new InvalidOperationException("Windows не подтвердила возврат исходной схемы питания.");
            }
        }
        else if (power.GetActive() == scheme)
        {
            // Если прежней схемы больше нет, перед удалением разблокированной выбираем «Сбалансированную».
            power.SetActive(PowerGuids.Balanced);
        }

        if (entry.Data.GetValueOrDefault("existed") != "1" && power.Exists(scheme))
        {
            power.Delete(scheme);
        }
    }
}

/// <summary>Значение параметра в схеме электропитания (от сети или от батареи).</summary>
public sealed class PowerValueChange : IChange
{
    public const string KindName = "powervalue";
    private readonly IPowerSchemes power;
    private readonly Guid scheme;
    private readonly Guid subgroup;
    private readonly Guid setting;
    private readonly bool ac;
    private readonly uint value;

    public PowerValueChange(IPowerSchemes power, Guid scheme, Guid subgroup, Guid setting, bool ac, uint value, string title)
    {
        this.power = power;
        this.scheme = scheme;
        this.subgroup = subgroup;
        this.setting = setting;
        this.ac = ac;
        this.value = value;
        Title = title + (ac ? " (от сети)" : " (от батареи)");
    }

    public string Kind => KindName;

    public string Target => $"{scheme}/{subgroup}/{setting}/{(ac ? "ac" : "dc")}";

    public string Title { get; }

    /// <summary>Пока схемы нет, Windows должна вернуть её в список. Для предпросмотра считаем параметр доступным.</summary>
    public bool IsAvailable() => !power.Exists(scheme) || power.Read(scheme, subgroup, setting, ac) != null;

    public bool IsApplied() => power.Exists(scheme) && power.Read(scheme, subgroup, setting, ac) == value;

    public RollbackEntry Capture() => new()
    {
        Kind = Kind,
        Target = Target,
        Title = Title,
        Data = { ["value"] = (power.Read(scheme, subgroup, setting, ac) ??
            throw new InvalidOperationException("Не удалось прочитать исходное значение параметра питания.")).ToString(CultureInfo.InvariantCulture) },
    };

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        power.Write(scheme, subgroup, setting, ac, value);
        if (!IsApplied())
        {
            throw new InvalidOperationException("Windows не подтвердила запись параметра электропитания.");
        }
    }

    public string DescribeCurrent() => power.Exists(scheme) ? Describe(power.Read(scheme, subgroup, setting, ac)) : "после разблокировки схемы";

    public string DescribeTarget() => Describe(value);

    private static string Describe(uint? v) => v switch
    {
        null => "нет параметра",
        0 => "0 (никогда / выключено)",
        _ => v.Value.ToString(CultureInfo.InvariantCulture),
    };
}

public sealed class PowerValueRestorer : IRestorer
{
    private readonly IPowerSchemes power;

    public PowerValueRestorer(IPowerSchemes power)
    {
        this.power = power;
    }

    public string Kind => PowerValueChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        string[] parts = entry.Target.Split('/');
        if (parts.Length != 4 || parts[3] is not ("ac" or "dc"))
        {
            throw new FormatException("Неизвестный параметр схемы питания.");
        }
        Guid scheme = Guid.Parse(parts[0]);
        if (!power.Exists(scheme) || entry.Data.GetValueOrDefault("value") is not string v)
        {
            return; // схема будет удалена откатом её создания, либо значения не было
        }

        Guid subgroup = Guid.Parse(parts[1]);
        Guid setting = Guid.Parse(parts[2]);
        bool ac = parts[3] == "ac";
        uint original = uint.Parse(v, CultureInfo.InvariantCulture);
        power.Write(scheme, subgroup, setting, ac, original);
        if (power.Read(scheme, subgroup, setting, ac) != original)
        {
            throw new InvalidOperationException("Windows не подтвердила возврат исходного параметра питания.");
        }
    }
}
