using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Kalibr.Core.Safety;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tweaks;

/// <summary>Сетевая карта без энергосбережения.</summary>
public sealed class NicPowerTweak : Tweak
{
    public const string NetClassKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    /// <summary>Параметры энергосбережения в дополнительных свойствах карты (меняются, только если есть у карты).</summary>
    public static readonly string[] PowerKeywords =
    {
        "*EEE", "EEE", "EEELinkAdvertisement", "AdvancedEEE", "EnableGreenEthernet", "EeePhyEnable", "GigaLite", "ULPMode", "*ULPMode",
        "uAPSDSupport", "EnableSavePowerNow", "bLowPowerEnable", "PowerSaveMode", "PowerSavingMode", "SavePowerNowEnabled",
        "AutoPowerSaveModeEnabled", "NicAutoPowerSaver", "*SelectiveSuspend", "SelectiveSuspend", "*NicAutoPowerSaver",
    };

    public override string Id => "nic-power";

    public override string Title => "Сетевая карта без энергосбережения";

    public override string Description =>
        "Снимает «Разрешить отключение этого устройства для экономии энергии» и выключает Green Ethernet, EEE и экономию энергии Wi-Fi — меньше обрывов и скачков пинга. Рекомендуется на настольных ПК.";

    public override bool NeedsReboot => true;

    public override bool DependsOnHardware => true;

    public override bool IsRecommended(TweakContext ctx) => !ctx.IsLaptop;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        var adapters = ctx.Network.Physical().ToDictionary(a => a.InstanceGuid, StringComparer.OrdinalIgnoreCase);
        foreach (string sub in ctx.Registry.GetSubKeyNames(NetClassKey).Where(s => s.Length == 4 && s.All(char.IsAsciiDigit)))
        {
            string key = NetClassKey + "\\" + sub;
            if (ctx.Registry.GetValue(key, "NetCfgInstanceId")?.Data is not string guid || !adapters.TryGetValue(guid, out NetAdapterRef? adapter))
            {
                continue;
            }

            string component = ctx.Registry.GetValue(key, "ComponentId")?.Data as string ?? string.Empty;
            if (component.Contains("bth", StringComparison.OrdinalIgnoreCase) || adapter.Name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Пропускаем Bluetooth
            }

            // 24 (0x18) — «не разрешать отключение устройства для экономии энергии»
            yield return Reg(ctx, key, "PnPCapabilities", 24, $"{adapter.Name}: отключение для экономии энергии");
            IReadOnlyList<string> names = ctx.Registry.GetValueNames(key);
            foreach (string keyword in PowerKeywords)
            {
                if (!names.Contains(keyword, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                RegValue? current = ctx.Registry.GetValue(key, keyword);
                RegValue target = current?.Kind == RegKind.DWord ? RegValue.Dword(0) : RegValue.Str("0");
                yield return new RegistryValueChange(ctx.Registry, key, keyword, target, $"{adapter.Name}: {keyword}");
            }
        }
    }
}

/// <summary>Энергосбережение устройств USB и PCIe (только настольные ПК).</summary>
public sealed class DevicePowerTweak : Tweak
{
    public static readonly string[] Parameters =
    {
        "AllowIdleIrpInD3", "D3ColdSupported", "DeviceSelectiveSuspended", "EnableIdlePowerManagement", "EnableSelectiveSuspend",
        "EnhancedPowerManagementEnabled", "IdleInWorkingState", "SelectiveSuspendEnabled", "SelectiveSuspendOn",
    };

    private const string EnumKey = @"HKLM\SYSTEM\CurrentControlSet\Enum";

    public override string Id => "device-power";

    public override string Title => "Энергосбережение USB и PCIe — выкл.";

    public override string Description =>
        "Выключает «Быстрый запуск» и засыпание устройств USB и PCIe — мышь, клавиатура и сеть не «просыпаются» с задержкой. Bluetooth, принтеры и сканеры не затрагиваются. Только для настольных ПК, нужна перезагрузка.";

    public override bool NeedsReboot => true;

    public override bool DependsOnHardware => true;

    public override string? UnsupportedReason(TweakContext ctx) => ctx.IsLaptop ? "Только для настольных ПК" : null;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, "Быстрый запуск");
        foreach (string bus in new[] { "USB", "PCI" })
        {
            string busKey = EnumKey + "\\" + bus;
            foreach (string device in ctx.Registry.GetSubKeyNames(busKey))
            {
                foreach (string instance in ctx.Registry.GetSubKeyNames(busKey + "\\" + device))
                {
                    string instanceKey = $@"{busKey}\{device}\{instance}";
                    if (IsProtected(ctx.Registry, instanceKey))
                    {
                        continue;
                    }

                    string name = DeviceName(ctx.Registry, instanceKey, device);
                    foreach (string paramsKey in new[] { instanceKey + @"\Device Parameters", instanceKey + @"\Device Parameters\WDF" })
                    {
                        IReadOnlyList<string> names = ctx.Registry.GetValueNames(paramsKey);
                        foreach (string parameter in Parameters)
                        {
                            if (names.Contains(parameter, StringComparer.OrdinalIgnoreCase) && ctx.Registry.GetValue(paramsKey, parameter)?.Kind == RegKind.DWord)
                            {
                                yield return Reg(ctx, paramsKey, parameter, 0, $"{name}: {parameter}");
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>Исключает устройства Bluetooth, принтеры и сканеры.</summary>
    public static bool IsProtected(IRegistry registry, string instanceKey)
    {
        string? cls = registry.GetValue(instanceKey, "Class")?.Data as string;
        string? id = registry.GetValue(instanceKey, "ClassGUID")?.Data as string;
        string? service = registry.GetValue(instanceKey, "Service")?.Data as string;
        return ProtectedItems.IsProtectedDeviceClass(cls) || ProtectedItems.IsProtectedDeviceClass(id) ||
            (service != null && ProtectedItems.IsProtectedService(service)) ||
            (string.IsNullOrWhiteSpace(cls) && !Guid.TryParse(id, out _) && string.IsNullOrWhiteSpace(service));
    }

    private static string DeviceName(IRegistry registry, string instanceKey, string fallback)
    {
        string? name = registry.GetValue(instanceKey, "FriendlyName")?.Data as string ?? registry.GetValue(instanceKey, "DeviceDesc")?.Data as string;
        if (string.IsNullOrEmpty(name))
        {
            return fallback;
        }

        int semicolon = name.LastIndexOf(';');
        return semicolon >= 0 ? name[(semicolon + 1)..] : name;
    }
}

/// <summary>Фоновые службы, задачи и процессы Windows.</summary>
public sealed class BackgroundTweak : Tweak
{
    public static readonly (string Name, string Title)[] ServicesToDisable =
    {
        ("DiagTrack", "Служба телеметрии"),
        ("diagnosticshub.standardcollector.service", "Сборщик центра диагностики"),
        ("WerSvc", "Служба отчётов об ошибках"),
        ("wercplsupport", "Отчёты о проблемах в панели управления"),
        ("PcaSvc", "Помощник по совместимости программ"),
        ("TrkWks", "Клиент отслеживания изменившихся связей"),
    };

    public static readonly string[] Tasks =
    {
        @"\Microsoft\Windows\Application Experience\PcaPatchDbTask",
        @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
        @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
        @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector",
        @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
        @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
        @"\Microsoft\Windows\Flighting\FeatureConfig\UsageDataReporting",
        @"\Microsoft\Windows\Power Efficiency Diagnostics\AnalyzeSystem",
    };

    public static readonly string[] EventLogs =
    {
        "Microsoft-Windows-SleepStudy/Diagnostic",
        "Microsoft-Windows-Kernel-Processor-Power/Diagnostic",
        "Microsoft-Windows-UserModePowerService/Diagnostic",
    };

    public override string Id => "background";

    public override string Title => "Фоновые службы, задачи и процессы";

    public override string Description =>
        "Выключает телеметрию, отчёты об ошибках и сбор диагностики; запрещает фоновые приложения; объединяет службы в общие процессы; обслуживание не будит ПК; NTFS не записывает время доступа. Защищённое Windows пропускается. Нужна перезагрузка.";

    public override bool NeedsReboot => true;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        foreach ((string name, string title) in ServicesToDisable)
        {
            yield return new ServiceDisableChange(ctx.Services, name, title);
        }

        foreach (string task in Tasks)
        {
            yield return new TaskDisableChange(ctx.Tasks, task, "Задача: " + task[(task.LastIndexOf('\\') + 1)..]);
        }

        // LetAppsRunInBackground: 2 — «Force Deny» (AppPrivacy.admx)
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsRunInBackground", 2, "Фоновые приложения");

        // Службы в одном процессе svchost, если ОЗУ меньше порога: порог = объём ОЗУ (КБ) + 1024
        if (ctx.TotalMemoryBytes > 0)
        {
            long kb = ctx.TotalMemoryBytes / 1024 + 1024;
            yield return RegU(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control", "SvcHostSplitThresholdInKB", (uint)Math.Min(kb, uint.MaxValue), "Объединение служб в общие процессы");
        }

        // Automatic Maintenance WakeUp Policy (msched.admx): 0 — не будить
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Task Scheduler\Maintenance", "WakeUp", 0, "Обслуживание не будит ПК");

        foreach (string logName in EventLogs)
        {
            yield return new EventLogDisableChange(ctx.EventLogs, logName, "Журнал " + logName);
        }

        // fsutil behavior set disablelastaccess 1 → 0x80000001 (User Managed, Last Access Updates Disabled)
        yield return RegU(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate", 0x80000001, "NTFS без записи времени доступа");
    }
}

/// <summary>Освобождение зарезервированного хранилища.</summary>
public sealed class ReservedStorageTweak : Tweak
{
    public const string ReserveManagerKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager";

    public override string Id => "reserved-storage";

    public override string Title => "Освободить зарезервированное хранилище";

    public override string Description =>
        "Windows держит около 7 ГБ под обновления. Освобождение возвращает это место. Рекомендуется, если на системном диске свободно от 20 ГБ.";

    public override bool DependsOnHardware => true;

    public override bool IsRecommended(TweakContext ctx) => ctx.SystemDriveFreeBytes >= 20_000_000_000L;

    public override string? UnsupportedReason(TweakContext ctx) =>
        ctx.ReservedStorage.IsEnabled() == null ? "Windows не сообщила состояние зарезервированного хранилища" : null;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new ReservedStorageChange(ctx.ReservedStorage, "Зарезервированное хранилище");
    }

    public override TweakResult Apply(TweakContext ctx, ChangeExecutor executor, CancellationToken token)
    {
        var notes = new List<string>();
        var results = new List<ChangeResult>();
        var change = new ReservedStorageChange(ctx.ReservedStorage, "Зарезервированное хранилище");
        ChangeResult first = executor.Execute(change, Id);
        results.Add(first);
        if (change.LastResult is { } r1)
        {
            notes.Add("Ответ Windows: " + r1.WindowsMessage);
        }

        if (change.LastResult?.Outcome != ReservedStorageOutcome.Busy)
        {
            return new TweakResult(this, results, notes);
        }

        // «Занято»: признак незавершённого обслуживания.
        results.Add(executor.Execute(Reg(ctx, ReserveManagerKey, "ShippedWithReserves", 0, "ShippedWithReserves = 0"), Id));
        if (ctx.Registry.GetValue(ReserveManagerKey, "ActiveScenario")?.Data is int scenario && scenario != 0)
        {
            results.Add(executor.Execute(Reg(ctx, ReserveManagerKey, "ActiveScenario", 0, "ActiveScenario = 0 (прерванное обслуживание)"), Id));
            notes.Add("Сброшен признак прерванного обслуживания. Перезагрузите ПК и примените пункт снова.");
            return new TweakResult(this, results, notes);
        }

        var retry = new ReservedStorageChange(ctx.ReservedStorage, "Зарезервированное хранилище (повтор)");
        results.Add(executor.Execute(retry, Id));
        if (retry.LastResult is { } r2)
        {
            notes.Add("Повтор, ответ Windows: " + r2.WindowsMessage);
        }

        return new TweakResult(this, results, notes);
    }
}

public static class Format
{
    public static string Hex(uint value) => "0x" + value.ToString("X8", CultureInfo.InvariantCulture);
}
