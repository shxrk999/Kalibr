namespace Kalibr.Core.Model;

/// <summary>Важность рекомендации или группы событий (сортировка — по убыванию).</summary>
public enum Severity
{
    Ok = 0,
    Info = 1,
    Desirable = 2,
    Important = 3,
}

/// <summary>Состояние пункта оптимизации.</summary>
public enum TweakStatus
{
    NotApplied,
    Applied,
    Unsupported,
    Unverified,
}

public static class Labels
{
    public static string Of(Severity severity) => severity switch
    {
        Severity.Important => "ВАЖНО",
        Severity.Desirable => "ЖЕЛАТЕЛЬНО",
        Severity.Info => "ИНФО",
        _ => "В НОРМЕ",
    };

    public static string Of(TweakStatus status) => status switch
    {
        TweakStatus.Applied => "✓ Применено",
        TweakStatus.Unsupported => "Не поддерживается",
        TweakStatus.Unverified => "Не проверено",
        _ => "Не применено",
    };
}
