using Kalibr.Core.Changes;
using Kalibr.Core.Registry;

namespace Kalibr.Core.Tweaks;

/// <summary>Настройки интерфейса и уведомлений Windows.</summary>
public sealed class WindowsSettingsTweak : Tweak
{
    /// <summary>Оттенки контрастного цвета #9A0089 (8 × RGBA), как их записывает Windows.</summary>
    public static readonly byte[] AccentPalette =
    {
        0xFF, 0x97, 0xFA, 0x00, 0xFF, 0x35, 0xEE, 0x00, 0xC8, 0x00, 0xB3, 0x00, 0x9A, 0x00, 0x89, 0x00,
        0x8C, 0x00, 0x7C, 0x00, 0x6B, 0x00, 0x5E, 0x00, 0x4C, 0x00, 0x42, 0x00, 0x00, 0xCC, 0x6A, 0x00,
    };

    /// <summary>Доступ приложений к данным — «Запретить» (камера, микрофон, Bluetooth, радио и файлы не трогаются).</summary>
    public static readonly (string Category, string Title)[] ConsentDeny =
    {
        ("location", "Расположение"),
        ("userAccountInformation", "Сведения учётной записи"),
        ("contacts", "Контакты"),
        ("appointments", "Календарь"),
        ("phoneCall", "Звонки"),
        ("phoneCallHistory", "Журнал вызовов"),
        ("email", "Почта"),
        ("userDataTasks", "Задачи"),
        ("chat", "Сообщения"),
        ("userNotificationListener", "Уведомления"),
        ("appDiagnostics", "Диагностика приложений"),
        ("gazeInput", "Отслеживание взгляда"),
        ("systemAIModels", "Генеративный ИИ"),
    };

    private const string Adv = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Personalize = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Cdm = @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Consent = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    public override string Id => "windows-settings";

    public override string Title => "Настройка Windows";

    public override string Description =>
        "Проводник и ввод, тёмное оформление без прозрачности, уведомления выкл. («Не беспокоить» не включается), чёрный фон, фиолетовый цвет, " +
        "визуальные эффекты, чистая панель задач и «Пуск», звуки «Без звука», конфиденциальность и телеметрия. Камера, микрофон, Bluetooth и файлы остаются доступными.";

    public override bool AffectsExplorer => true;

    /// <summary>Пункт меняет внешний вид — галочка заранее не ставится, решает пользователь.</summary>
    public override bool IsRecommended(TweakContext ctx) => false;

    public override IEnumerable<IChange> Changes(TweakContext ctx)
    {
        // Проводник и ввод
        yield return Reg(ctx, Adv, "LaunchTo", 1, "Проводник открывает «Этот компьютер»");
        yield return Reg(ctx, Adv, "Hidden", 1, "Показывать скрытые файлы");
        yield return RegS(ctx, @"HKCU\Control Panel\Mouse", "DoubleClickSpeed", "200", "Максимальная скорость двойного щелчка");
        yield return RegS(ctx, @"HKCU\Control Panel\Accessibility\StickyKeys", "Flags", "506", "Залипание клавиш выкл.");
        yield return RegS(ctx, @"HKCU\Control Panel\Accessibility\Keyboard Response", "Flags", "122", "Фильтрация ввода выкл.");
        yield return RegS(ctx, @"HKCU\Control Panel\Accessibility\ToggleKeys", "Flags", "58", "Озвучивание переключения выкл.");

        // Оформление
        yield return Reg(ctx, Personalize, "AppsUseLightTheme", 0, "Тёмный режим приложений");
        yield return Reg(ctx, Personalize, "SystemUsesLightTheme", 0, "Тёмный режим Windows");
        yield return Reg(ctx, Personalize, "EnableTransparency", 0, "Эффекты прозрачности выкл.");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0, "Xbox Game Bar выкл.");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, "Xbox Game Bar: запись выкл.");

        // Уведомления: главный переключатель (кроме NOC_GLOBAL_SETTING_TOASTS_ENABLED)
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 0, "Уведомления выкл.");

        // Фон: сплошной чёрный
        yield return RegS(ctx, @"HKCU\Control Panel\Colors", "Background", "0 0 0", "Цвет фона: чёрный");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers", "BackgroundType", 1, "Фон: сплошной цвет");
        yield return new WallpaperChange(ctx.Spi, string.Empty, "Обои: без картинки");

        // Контрастный цвет #9A0089
        const string accent = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
        yield return new RegistryValueChange(ctx.Registry, accent, "AccentPalette", RegValue.Bin(AccentPalette), "Оттенки контрастного цвета");
        yield return RegU(ctx, accent, "AccentColorMenu", 0xFF89009A, "Контрастный цвет (ABGR)");
        yield return RegU(ctx, accent, "StartColorMenu", 0xFF7C008C, "Цвет меню «Пуск»");
        yield return RegU(ctx, @"HKCU\Software\Microsoft\Windows\DWM", "AccentColor", 0xFF89009A, "Цвет окон (DWM)");
        yield return RegU(ctx, @"HKCU\Software\Microsoft\Windows\DWM", "ColorizationColor", 0xC49A0089, "Цвет оформления (DWM)");
        yield return Reg(ctx, @"HKCU\Control Panel\Desktop", "AutoColorization", 0, "Контрастный цвет: вручную");

        // Визуальные эффекты: только анимированные элементы, тени окон и сглаживание шрифтов
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 3, "Визуальные эффекты: особые");
        yield return new SpiFlagChange(ctx.Spi, "UIEffects", SpiCodes.GetUiEffects, SpiCodes.SetUiEffects, true, "Эффекты интерфейса (общий переключатель)");
        yield return new SpiFlagChange(ctx.Spi, "ClientAreaAnimation", SpiCodes.GetClientAreaAnimation, SpiCodes.SetClientAreaAnimation, true, "Анимированные элементы управления");
        yield return new SpiFlagChange(ctx.Spi, "DropShadow", SpiCodes.GetDropShadow, SpiCodes.SetDropShadow, true, "Тени, отбрасываемые окнами");
        yield return new SpiFlagChange(ctx.Spi, "FontSmoothing", SpiCodes.GetFontSmoothing, SpiCodes.SetFontSmoothing, true, "Сглаживание экранных шрифтов", byUiParam: true);
        yield return new SpiFlagChange(ctx.Spi, "MenuAnimation", SpiCodes.GetMenuAnimation, SpiCodes.SetMenuAnimation, false, "Эффекты меню");
        yield return new SpiFlagChange(ctx.Spi, "MenuFade", SpiCodes.GetMenuFade, SpiCodes.SetMenuFade, false, "Затухание меню");
        yield return new SpiFlagChange(ctx.Spi, "SelectionFade", SpiCodes.GetSelectionFade, SpiCodes.SetSelectionFade, false, "Затухание меню после вызова");
        yield return new SpiFlagChange(ctx.Spi, "ToolTipAnimation", SpiCodes.GetToolTipAnimation, SpiCodes.SetToolTipAnimation, false, "Эффекты подсказок");
        yield return new SpiFlagChange(ctx.Spi, "ToolTipFade", SpiCodes.GetToolTipFade, SpiCodes.SetToolTipFade, false, "Затухание подсказок");
        yield return new SpiFlagChange(ctx.Spi, "ComboBoxAnimation", SpiCodes.GetComboBoxAnimation, SpiCodes.SetComboBoxAnimation, false, "Скольжение при раскрытии списков");
        yield return new SpiFlagChange(ctx.Spi, "ListBoxSmoothScrolling", SpiCodes.GetListBoxSmoothScrolling, SpiCodes.SetListBoxSmoothScrolling, false, "Плавная прокрутка списков");
        yield return new SpiFlagChange(ctx.Spi, "DragFullWindows", SpiCodes.GetDragFullWindows, SpiCodes.SetDragFullWindows, false, "Содержимое окна при перетаскивании", byUiParam: true);
        yield return new SpiFlagChange(ctx.Spi, "CursorShadow", SpiCodes.GetCursorShadow, SpiCodes.SetCursorShadow, false, "Тень указателя мыши");
        yield return new SpiAnimationChange(ctx.Spi, false, "Анимация окон при свёртывании и развёртывании");
        yield return Reg(ctx, Adv, "TaskbarAnimations", 0, "Анимация панели задач");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0, "Peek");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\DWM", "AlwaysHibernateThumbnails", 0, "Сохранение эскизов панели задач");
        yield return Reg(ctx, Adv, "IconsOnly", 1, "Значки вместо эскизов");
        yield return Reg(ctx, Adv, "ListviewShadow", 0, "Тени значков");
        yield return Reg(ctx, Adv, "ListviewAlphaSelect", 0, "Прозрачный прямоугольник выделения");

        // Панель задач
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 1, "Поиск: только значок");
        yield return Reg(ctx, Adv, "ShowTaskViewButton", 0, "Без «Представления задач»");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, "Без мини-приложений");
        yield return Reg(ctx, Adv, "TaskbarDa", 0, "Кнопка мини-приложений");
        yield return Reg(ctx, Adv, "ShowCopilotButton", 0, "Без кнопки Copilot");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\PenWorkspace", "PenWorkspaceButtonDesiredVisibility", 0, "Без кнопки пера");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\TabletTip\1.7", "TipbandDesiredVisibility", 2, "Сенсорная клавиатура: если клавиатура не подключена");
        yield return new TaskbarUnpinChange(ctx.Taskbar, "Закреплённые значки (кроме проводника)");

        // Меню «Пуск»
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer", "HideRecentlyAddedApps", 1, "Без недавно добавленных приложений");
        yield return Reg(ctx, Adv, "Start_TrackProgs", 0, "Без часто используемых приложений");
        yield return Reg(ctx, Adv, "Start_TrackDocs", 0, "Без недавних файлов и списков переходов");
        yield return Reg(ctx, Adv, "Start_IrisRecommendations", 0, "Без рекомендаций и советов");
        yield return Reg(ctx, Adv, "Start_AccountNotifications", 0, "Без уведомлений учётной записи");
        yield return new RegistryValueChange(ctx.Registry, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Start", "VisiblePlaces", RegValue.Bin(), "Без папок у кнопки питания");

        // Звуки
        yield return RegS(ctx, @"HKCU\AppEvents\Schemes", string.Empty, ".None", "Звуковая схема «Без звука»");
        const string apps = @"HKCU\AppEvents\Schemes\Apps";
        foreach (string app in ctx.Registry.GetSubKeyNames(apps))
        {
            foreach (string ev in ctx.Registry.GetSubKeyNames(apps + "\\" + app))
            {
                string current = $@"{apps}\{app}\{ev}\.Current";
                // Меняются только события, у которых есть звук; тип значения (REG_EXPAND_SZ или REG_SZ) сохраняется.
                if (ctx.Registry.GetValue(current, string.Empty) is { Data: string { Length: > 0 } } sound)
                {
                    RegValue empty = sound.Kind == RegKind.String ? RegValue.Str(string.Empty) : RegValue.Expand(string.Empty);
                    yield return new RegistryValueChange(ctx.Registry, current, string.Empty, empty, $"Звук «{ev}»");
                }
            }
        }

        yield return Reg(ctx, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\BootAnimation", "DisableStartupSound", 1, "Мелодия запуска Windows выкл.");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Multimedia\Audio", "UserDuckingPreference", 3, "Связь: действие не требуется");

        foreach (IChange change in Privacy(ctx))
        {
            yield return change;
        }
    }

    private static IEnumerable<IChange> Privacy(TweakContext ctx)
    {
        // Реклама, языки, отслеживание запуска, предложения в «Параметрах», уведомления учётной записи
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, "Рекламный идентификатор");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", 1, "Рекламный идентификатор (политика)");
        yield return Reg(ctx, @"HKCU\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, "Сайты не видят список языков");
        foreach (string id in new[] { "338393", "353694", "353696", "338388", "338389", "310093", "338387" })
        {
            yield return Reg(ctx, Cdm, $"SubscribedContent-{id}Enabled", 0, $"Предложения и советы ({id})");
        }

        yield return Reg(ctx, @"HKCU\Software\Microsoft\Windows\CurrentVersion\SystemSettings\AccountNotifications", "EnableAccountNotifications", 0, "Уведомления учётной записи в «Параметрах»");

        // Речь и рукописный ввод
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, "Распознавание речи в сети");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, "Персонализация рукописного ввода");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, "Персонализация ввода текста");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, "Сбор контактов для ввода");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, "Персонализация ввода");

        // Диагностика и отзывы
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, "Диагностика: только обязательные данные");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", 1, "Запросы отзывов: никогда");
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, "Частота отзывов: никогда");

        // Поиск
        const string search = @"HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings";
        yield return Reg(ctx, search, "IsAADCloudSearchEnabled", 0, "Облачный поиск (рабочая учётная запись)");
        yield return Reg(ctx, search, "IsMSACloudSearchEnabled", 0, "Облачный поиск (учётная запись Microsoft)");
        yield return Reg(ctx, search, "IsDeviceSearchHistoryEnabled", 0, "Журнал поиска");
        yield return Reg(ctx, search, "IsDynamicSearchBoxEnabled", 0, "Динамическое поле поиска");

        // Телеметрия Windows
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\SQMClient\Windows", "CEIPEnable", 0, "Программа улучшения качества (CEIP)");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppCompat", "AITEnable", 0, "Телеметрия приложений (AIT)");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppCompat", "DisablePCA", 1, "Помощник по совместимости (PCA)");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppCompat", "DisableInventory", 1, "Сборщик инвентаризации");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting", "Disabled", 1, "Отчёты об ошибках");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\HandwritingErrorReports", "PreventHandwritingErrorReports", 1, "Отчёты рукописного ввода");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\TabletPC", "PreventHandwritingDataSharing", 1, "Передача данных рукописного ввода");
        if (ctx.Registry.KeyExists(@"HKLM\SOFTWARE\NVIDIA Corporation"))
        {
            yield return Reg(ctx, @"HKLM\SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client", "OptInOrOutPreference", 0, "Телеметрия NVIDIA");
        }

        yield return Reg(ctx, @"HKCU\Software\Policies\Microsoft\Office\16.0\Common\ClientTelemetry", "DisableTelemetry", 1, "Телеметрия Office");
        yield return Reg(ctx, @"HKCU\Software\Policies\Microsoft\Office\16.0\Common\ClientTelemetry", "SendTelemetry", 3, "Отправка телеметрии Office");
        yield return RegS(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "DOTNET_CLI_TELEMETRY_OPTOUT", "1", "Телеметрия .NET CLI");

        // Эксперименты, журнал действий, синхронизация, Recall
        yield return Reg(ctx, @"HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\System", "AllowExperimentation", 0, "Эксперименты Microsoft");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, "Журнал действий");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, "Публикация действий");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, "Отправка действий");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\SettingSync", "DisableSettingSync", 2, "Синхронизация параметров");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\SettingSync", "DisableSettingSyncUserOverride", 1, "Синхронизация параметров (без переопределения)");
        yield return Reg(ctx, @"HKCU\Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, "Recall");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, "Recall (для всех пользователей)");

        // Реклама, советы и Spotlight
        foreach (string name in new[] { "SilentInstalledAppsEnabled", "SystemPaneSuggestionsEnabled", "SoftLandingEnabled", "PreInstalledAppsEnabled", "OemPreInstalledAppsEnabled", "RotatingLockScreenEnabled", "RotatingLockScreenOverlayEnabled" })
        {
            yield return Reg(ctx, Cdm, name, 0, $"Реклама и советы ({name})");
        }

        yield return Reg(ctx, @"HKCU\Software\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightFeatures", 1, "Windows Spotlight");
        yield return Reg(ctx, @"HKCU\Software\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", 1, "Персональные предложения");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1, "Рекламные приложения Microsoft");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", 1, "Советы Windows");

        // Доступ приложений к данным
        foreach ((string category, string title) in ConsentDeny)
        {
            yield return RegS(ctx, $@"HKCU\{Consent}\{category}", "Value", "Deny", $"Доступ приложений: {title}");
            yield return RegS(ctx, $@"HKLM\{Consent}\{category}", "Value", "Deny", $"Доступ приложений: {title} (для всех)");
        }

        // Голосовая активация, «Поиск устройства», удалённый помощник, анонимный доступ
        yield return Reg(ctx, @"HKCU\Software\Microsoft\Speech_OneCore\Settings\VoiceActivation\UserPreferenceForAllApps", "AgentActivationEnabled", 0, "Голосовая активация");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsActivateWithVoice", 2, "Голосовая активация (политика)");
        yield return Reg(ctx, @"HKLM\SOFTWARE\Policies\Microsoft\FindMyDevice", "AllowFindMyDevice", 0, "«Поиск устройства»");
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\Remote Assistance", "fAllowToGetHelp", 0, "Удалённый помощник");
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\Lsa", "RestrictAnonymous", 1, "Анонимный доступ");
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Control\Lsa", "RestrictAnonymousSAM", 1, "Анонимный доступ к учётным записям");
        yield return Reg(ctx, @"HKLM\SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "RestrictNullSessAccess", 1, "Анонимный доступ к общим папкам");
    }

    public override void AfterChange(TweakContext ctx)
    {
        // Двойной щелчок и цвет фона — сразу, без выхода из системы
        if (int.TryParse(ctx.Registry.GetValue(@"HKCU\Control Panel\Mouse", "DoubleClickSpeed")?.Data as string, out int dbl))
        {
            ctx.Spi.SetDoubleClickTime(dbl);
        }

        if (ctx.Registry.GetValue(@"HKCU\Control Panel\Colors", "Background")?.Data is string bg)
        {
            string[] rgb = bg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (rgb.Length == 3 && byte.TryParse(rgb[0], out byte r) && byte.TryParse(rgb[1], out byte g) && byte.TryParse(rgb[2], out byte b))
            {
                ctx.Spi.SetDesktopColor(r, g, b);
            }
        }

        ctx.Spi.BroadcastSettingChange("ImmersiveColorSet");
        ctx.Spi.BroadcastSettingChange("WindowsThemeElement");
        ctx.Spi.BroadcastSettingChange("Environment");

        // Переключатель «Уведомления» сразу показывает «Откл.» без выхода из системы
        ctx.Shell.RestartNotificationService();
    }
}
