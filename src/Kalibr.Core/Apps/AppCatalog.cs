using System.Text.RegularExpressions;
using Kalibr.Core.Safety;

namespace Kalibr.Core.Apps;

/// <summary>Описание встроенного приложения Windows.</summary>
public sealed record BuiltInApp(string Package, string Title, bool DefaultChecked);

/// <summary>Набор встроенных приложений, которые можно удалить.</summary>
public static partial class AppCatalog
{
    public static IReadOnlyList<BuiltInApp> All { get; } = new BuiltInApp[]
    {
        // Отмечены по умолчанию
        new("Clipchamp.Clipchamp", "Clipchamp", true),
        new("Microsoft.Copilot", "Copilot", true),
        new("Microsoft.BingNews", "Новости", true),
        new("Microsoft.BingWeather", "Погода", true),
        new("Microsoft.BingSearch", "Поиск Bing", true),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire", true),
        new("Microsoft.GetHelp", "Техподдержка", true),
        new("Microsoft.Getstarted", "Советы", true),
        new("Microsoft.WindowsFeedbackHub", "Центр отзывов", true),
        new("Microsoft.WindowsMaps", "Карты", true),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office Hub)", true),
        new("Microsoft.OutlookForWindows", "Outlook (new)", true),
        new("microsoft.windowscommunicationsapps", "Почта и календарь", true),
        new("MicrosoftTeams", "Teams (старый)", true),
        new("MSTeams", "Teams", true),
        new("Microsoft.SkypeApp", "Skype", true),
        new("Microsoft.People", "Люди", true),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", true),
        new("MicrosoftCorporationII.MicrosoftFamily", "Семейная безопасность", true),
        new("Microsoft.Windows.DevHome", "Dev Home", true),
        new("Microsoft.549981C3F5F10", "Кортана", true),
        new("Microsoft.Microsoft3DViewer", "3D-просмотр", true),
        new("Microsoft.MSPaint", "Paint 3D", true),
        new("Microsoft.MixedReality.Portal", "Портал смешанной реальности", true),
        new("Microsoft.XboxApp", "Xbox Console Companion (старый)", true),
        new("Disney.37853FC22B2CE", "Disney+", true),

        // Не отмечены
        new("SpotifyAB.SpotifyMusic", "Spotify", false),
        new("Microsoft.ZuneVideo", "Кино и ТВ", false),
        new("Microsoft.MicrosoftStickyNotes", "Записки", false),
        new("Microsoft.Office.OneNote", "OneNote", false),
        new("Microsoft.Todos", "To Do", false),
        new("Microsoft.WindowsAlarms", "Часы", false),
        new("Microsoft.WindowsCamera", "Камера", false),
        new("Microsoft.WindowsSoundRecorder", "Звукозапись", false),
    };

    /// <summary>Приложения из набора, которые есть на ПК (установлены у кого-то или в образе).</summary>
    public static IReadOnlyList<BuiltInApp> Present(IEnumerable<string> installedOrProvisioned)
    {
        var names = new HashSet<string>(installedOrProvisioned, StringComparer.OrdinalIgnoreCase);
        return All.Where(a => names.Contains(a.Package) && !ProtectedItems.IsNeverRemoveApp(a.Package)).ToArray();
    }

    /// <summary>Имя пакета безопасно подставлять в команду PowerShell (только буквы, цифры, точка, дефис, подчёркивание).</summary>
    public static bool IsSafePackageName(string name) => SafeName().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9._-]{3,100}$")]
    private static partial Regex SafeName();
}
