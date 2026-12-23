using System.Globalization;
using Kalibr.Core.Changes;
using Kalibr.Core.Hardware;
using Kalibr.Core.Registry;
using Kalibr.Core.Services;
using Kalibr.Core.SystemApi;

namespace Kalibr.Core.Tweaks;

/// <summary>Настройки в порядке отображения на странице «Оптимизация».</summary>
public static class TweakCatalog
{
    public static IReadOnlyList<Tweak> All { get; } = new Tweak[]
    {
        new UnlockUltimatePowerPlanTweak(),
        new PowerPlanTweak(),
        new BalancedPowerPlanTweak(),
        new UnlockPowerSettingsTweak(),
        new GameModeTweak(),
        new GameDvrTweak(),
        new HagsTweak(),
        new WindowedGamesTweak(),
        new NvidiaTweak(),
        new NvidiaUnlimitedShaderCacheTweak(),
        new NvidiaCudaP2Tweak(),
        new NvidiaGpuScalingTweak(),
        new MonitorRefreshTweak(),
        new MouseAccelerationTweak(),
        new DeliveryOptimizationTweak(),
        new NicPowerTweak(),
        new TrimTweak(),
        new DevicePowerTweak(),
        new BackgroundTweak(),
        new UpdatesTweak(),
        new ReservedStorageTweak(),
        new MemoryCompressionTweak(),
        new WindowsSettingsTweak(),
    };

    public static Tweak? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}

/// <summary>План питания «Максимальная производительность».</summary>
public sealed class PowerPlanTweak : Tweak
{
    public override string Id => "power-plan";

    public override string Title => "План питания «Максимальная производительность» (Intel)";

    public override string Description =>
        "Включает штатную схему Windows «Максимальная производительность». Показывает скрытые параметры USB и отключает выборочную приостановку и энергосбережение линии USB 3 от сети и батареи. Также отключает таймеры дисплея и сна и энергосбережение PCIe.";

    public override bool DependsOnHardware => true;

    public override bool IsRecommended(TweakContext ctx) => !ctx.IsLaptop && PowerPlanProcessor.Is(ctx, "Intel");
    public override string? UnsupportedReason(TweakContext ctx) => ctx.Snapshot == null ? "Нужен анализ ПК" :
        PowerPlanProcessor.Is(ctx, "Intel") ? null : "Только для процессоров Intel";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        Guid s = PowerGuids.Ultimate;
        yield return new PowerSchemeChange(ctx.Power, "Разблокировать штатную схему Windows", s, activate: false);
        yield return new PowerSchemeChange(ctx.Power, "Выбрать «Максимальную производительность»", s);
        foreach (var visibility in UnlockPowerSettingsTweak.UsbChanges(ctx))
        {
            yield return visibility;
        }
        foreach (bool ac in new[] { true, false })
        {
            yield return new PowerValueChange(ctx.Power, s, PowerGuids.SubVideo, PowerGuids.VideoIdle, ac, 0, "Отключать дисплей: никогда");
            yield return new PowerValueChange(ctx.Power, s, PowerGuids.SubSleep, PowerGuids.StandbyIdle, ac, 0, "Сон: никогда");
            yield return new PowerValueChange(ctx.Power, s, PowerGuids.SubUsb, PowerGuids.UsbSelectiveSuspend, ac, 0, "Временное отключение USB-порта: выкл.");
            yield return new PowerValueChange(ctx.Power, s, PowerGuids.SubUsb, PowerGuids.UsbLinkPower, ac, 0, "Энергосбережение линии USB 3: выкл.");
            yield return new PowerValueChange(ctx.Power, s, PowerGuids.SubPciExpress, PowerGuids.Aspm, ac, 0, "Управление питанием PCI Express (ASPM): выкл.");
        }
    }

    public override TweakResult Apply(TweakContext ctx, ChangeExecutor executor, CancellationToken token)
    {
        var results = new List<ChangeResult>();
        foreach (IChange change in Changes(ctx))
        {
            token.ThrowIfCancellationRequested();
            ChangeResult result = executor.Execute(change, Id);
            if (change is PowerSchemeChange && result.Outcome is not (ChangeOutcome.Applied or ChangeOutcome.AlreadyApplied))
            {
                results.Add(result with { Outcome = ChangeOutcome.Failed });
                break;
            }
            results.Add(result);
        }
        return new TweakResult(this, results, Array.Empty<string>());
    }

    /// <summary>Значения активной схемы вступают в силу после повторного включения схемы.</summary>
    public override void AfterChange(TweakContext ctx)
    {
        if (ctx.Power.GetActive() == PowerGuids.Ultimate)
        {
            ctx.Power.SetActive(PowerGuids.Ultimate);
        }
    }
}

/// <summary>Игровой режим.</summary>
public sealed class GameModeTweak : Tweak
{
    private const string Key = @"HKCU\Software\Microsoft\GameBar";

    public override string Id => "game-mode";

    public override string Title => "Игровой режим Windows";

    public override string Description => "Только по вашему выбору. Игровой режим влияет на распределение ресурсов в Windows. Калибр не меняет приоритеты процессов.";

    public override bool IsRecommended(TweakContext ctx) => false;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return Reg(ctx, Key, "AutoGameModeEnabled", 1, "Игровой режим");
        yield return Reg(ctx, Key, "AllowAutoGameMode", 1, "Разрешить игровой режим");
    }
}

/// <summary>Отключение фоновой записи игр.</summary>
public sealed class GameDvrTweak : Tweak
{
    public override string Id => "game-dvr";

    public override string Title => "Xbox Game Bar и запись игр — выкл.";

    public override string Description => "Отключает запись игр и вызов Xbox Game Bar с контроллера и настроенной горячей клавиши.";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return Reg(ctx, @"HKCU\System\GameConfigStore", "GameDVR_Enabled", 0, "Фоновая запись");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, "Запись игр");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "VKMToggleGameBar", 0, "Горячая клавиша Xbox Game Bar");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0, "Кнопка Xbox Game Bar на контроллере");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, "Политика: запись и трансляция игр");
    }
}

/// <summary>Аппаратное планирование GPU.</summary>
public sealed class HagsTweak : Tweak
{
    public override string Id => "hags";

    public override string Title => "Аппаратное планирование GPU (HAGS)";

    public override string Description =>
        "Видеокарта сама планирует свою работу — меньше задержка. Поддерживают GTX 10 и новее, Radeon RX 5000 и новее, Intel Arc. Рекомендуется при видеопамяти от 6 ГБ. Нужна перезагрузка.";

    public override bool NeedsReboot => true;

    public override bool DependsOnHardware => true;

    public static bool Supports(GpuFamily family) => family is GpuFamily.NvidiaGtx10 or GpuFamily.NvidiaGtx16 or GpuFamily.NvidiaRtx20
        or GpuFamily.NvidiaRtx30 or GpuFamily.NvidiaRtx40 or GpuFamily.NvidiaRtx50 or GpuFamily.NvidiaVolta or GpuFamily.AmdRdna or GpuFamily.IntelArc;

    public override string? UnsupportedReason(TweakContext ctx)
    {
        if (ctx.WindowsBuild is > 0 and < 19041)
        {
            return "Нужна Windows 10 2004 или новее";
        }

        if (ctx.Gpu is { } gpu && !Supports(GpuCatalog.Classify(gpu.Name)))
        {
            return "Видеокарта не поддерживает";
        }

        return null;
    }

    public override bool IsRecommended(TweakContext ctx) => ctx.Gpu is { } gpu && gpu.VramBytes >= 6L * 1024 * 1024 * 1024 - (64L << 20);

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, "Аппаратное планирование GPU");
    }
}

/// <summary>«Оптимизация для игр в окне и без рамки».</summary>
public sealed class WindowedGamesTweak : Tweak
{
    public const string Key = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences";
    public const string Value = "DirectXUserGlobalSettings";

    public override string Id => "windowed-games";

    public override string Title => "Оптимизация для игр в окне и без рамки";

    public override string Description =>
        "Windows 11: игры в окне получают ту же задержку, что и в полноэкранном режиме. Не рекомендуется на старых Radeon (RX 400/500, Vega, R7/R9) — возможны зависания.";

    public override bool DependsOnHardware => true;

    public override string? UnsupportedReason(TweakContext ctx) => ctx.IsWindows11 ? null : "Только Windows 11";

    public override bool IsRecommended(TweakContext ctx) => ctx.Gpu is not { } gpu || !GpuCatalog.IsOldRadeon(GpuCatalog.Classify(gpu.Name));

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        // Меняется только пара SwapEffectUpgradeEnable, остальные пары строки сохраняются.
        string? current = ctx.Registry.GetValue(Key, Value)?.Data as string;
        string target = DirectXSettings.Set(current, "SwapEffectUpgradeEnable", "1");
        if (DirectXSettings.Parse(current).GetValueOrDefault("SwapEffectUpgradeEnable") == "1")
        {
            target = current!;
        }

        yield return new RegistryValueChange(ctx.Registry, Key, Value, RegValue.Str(target), "Оптимизация для игр в окне");
    }
}

/// <summary>Настройки драйвера NVIDIA (NVAPI DRS, глобальный профиль).</summary>
public sealed class NvidiaTweak : Tweak
{
    /// <summary>PREFERRED_PSTATE_ID (NvApiDriverSettings.h), 1 — PREFERRED_PSTATE_PREFER_MAX.</summary>
    public const uint PreferredPstate = 0x1057EB71;
    public const uint CudaForceP2 = NvidiaCudaP2Tweak.CudaForceP2;

    /// <summary>PRERENDERLIMIT_ID — «Режим низкой задержки» в панели NVIDIA (1 — Вкл).</summary>
    public const uint PrerenderLimit = 0x007BA09E;

    public override string Id => "nvidia";

    public override string Title => "Настройки драйвера NVIDIA";

    public override string Description =>
        "Глобальный профиль драйвера: режим питания «Максимальная производительность» и режим низкой задержки. Прежние значения сохраняются для отката.";

    public override bool DependsOnHardware => true;

    public override string? UnsupportedReason(TweakContext ctx) => ctx.Nvidia.IsAvailable ? null : "Нет видеокарты NVIDIA или драйвера";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return new NvidiaSettingChange(ctx.Nvidia, PreferredPstate, 1, "Режим управления электропитанием", v => v switch
        {
            0 => "адаптивный",
            1 => "максимальная производительность",
            5 => "оптимальное энергопотребление",
            _ => v.ToString(CultureInfo.InvariantCulture),
        });
        yield return new NvidiaSettingChange(ctx.Nvidia, PrerenderLimit, 1, "Режим низкой задержки", v => v switch
        {
            0 => "по умолчанию (приложение)",
            1 => "вкл. (1 кадр)",
            _ => $"{v} кадр.",
        });
    }
}

/// <summary>Максимальная частота монитора при текущем разрешении.</summary>
public sealed class MonitorRefreshTweak : Tweak
{
    public const string TweakId = "monitor-hz";

    public override string Id => TweakId;

    public override string Title => "Максимальная частота монитора";

    public override string Description =>
        "Включает максимальную частоту обновления для мониторов, работающих ниже неё. После смены — окно подтверждения: если не подтвердить за 15 секунд, частота вернётся.";

    public override bool DependsOnHardware => true;

    public override bool IsRecommended(TweakContext ctx) => ctx.Displays.List().Any(d => d.MaxHz > d.CurrentHz);

    public override IEnumerable<IChange> Changes(TweakContext ctx) =>
        ctx.Displays.List().Select(d => (IChange)new MonitorRefreshChange(ctx.Displays, d.DeviceName, d.MaxHz, $"{d.Name}: {d.MaxHz} Гц"));
}

/// <summary>Отключение ускорения мыши.</summary>
public sealed class MouseAccelerationTweak : Tweak
{
    private const string Key = @"HKCU\Control Panel\Mouse";

    public override string Id => "mouse-accel";

    public override string Title => "Ускорение мыши — выкл.";

    public override string Description => "Выключает «Повышенную точность установки указателя»: прицел двигается ровно на столько, на сколько двигается мышь. Применяется сразу.";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        yield return RegS(ctx, Key, "MouseSpeed", "0", "Ускорение указателя");
        yield return RegS(ctx, Key, "MouseThreshold1", "0", "Порог ускорения 1");
        yield return RegS(ctx, Key, "MouseThreshold2", "0", "Порог ускорения 2");
    }

    public override void AfterChange(TweakContext ctx)
    {
        int Read(string name) => int.TryParse(ctx.Registry.GetValue(Key, name)?.Data as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
        ctx.Spi.SetMouse(Read("MouseThreshold1"), Read("MouseThreshold2"), Read("MouseSpeed"));
    }
}

/// <summary>Оптимизация доставки: без раздачи обновлений другим ПК.</summary>
public sealed class DeliveryOptimizationTweak : Tweak
{
    public override string Id => "delivery-optimization";

    public override string Title => "Оптимизация доставки — без раздачи";

    public override string Description => "Обновления скачиваются только с серверов Microsoft, без раздачи другим ПК через ваш интернет. Сами обновления не выключаются.";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        // DODownloadMode 0 — «HTTP only, no peering» (DeliveryOptimization.admx)
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, "Режим загрузки: только HTTP");
    }
}

/// <summary>TRIM для SSD.</summary>
public sealed class TrimTweak : Tweak
{
    public override string Id => "trim";

    public override string Title => "TRIM для SSD";

    public override string Description => "Проверяет и включает TRIM: SSD не замедляется со временем.";

    public override bool DependsOnHardware => true;

    public override string? UnsupportedReason(TweakContext ctx) =>
        ctx.Snapshot is { } s && s.Disks.Count > 0 && s.Disks.All(d => d.Media == DiskMedia.Hdd) ? "Нет SSD" : null;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        // То же, что «fsutil behavior set DisableDeleteNotify 0» для NTFS.
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification", 0, "TRIM (NTFS)");
    }
}

/// <summary>Обновления без внезапных перезагрузок.</summary>
public sealed class UpdatesTweak : Tweak
{
    public override string Id => "updates";

    public override string Title => "Обновления без внезапных перезагрузок";

    public override string Description =>
        "Обновления не будят ПК и не перезагружают его, пока вы в системе; «Завершение работы» не подменяется на «Обновить и завершить»; без автообновления приложений Store и архивации приложений. Сами обновления остаются включены.";

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        const string wu = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        yield return Reg(ctx, wu, "AUPowerManagement", 0, "Не будить ПК для обновлений");
        yield return Reg(ctx, wu + @"\AU", "NoAutoRebootWithLoggedOnUsers", 1, "Без автоперезагрузки при вошедшем пользователе");
        yield return Reg(ctx, wu + @"\AU", "NoAUAsDefaultShutdownOption", 1, "Не подменять «Завершение работы»");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\WindowsStore", "AutoDownload", 2, "Автообновление приложений Store выкл.");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Appx", "AllowAutomaticAppArchiving", 0, "Не архивировать приложения");
    }
}
