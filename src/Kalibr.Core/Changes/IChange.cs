using Kalibr.Core.Rollback;

namespace Kalibr.Core.Changes;

/// <summary>
/// Одно атомарное изменение системы. Жизненный цикл: Capture (исходное состояние) → Apply,
/// IsApplied — проверка, Describe* — для предпросмотра. Обратное действие — IRestorer того же вида.
/// </summary>
public interface IChange
{
    /// <summary>Вид изменения (совпадает с IRestorer.Kind).</summary>
    string Kind { get; }

    /// <summary>Что меняется (уникально в пределах вида).</summary>
    string Target { get; }

    /// <summary>Понятное описание.</summary>
    string Title { get; }

    /// <summary>Есть ли что менять на этом ПК (служба существует и т. п.).</summary>
    bool IsAvailable() => true;

    bool IsApplied();

    /// <summary>Исходное состояние для журнала отката.</summary>
    RollbackEntry Capture();

    /// <summary>Только если после ошибки можно подтвердить полную сохранность исходного состояния.</summary>
    bool IsUnchanged(RollbackEntry before) => false;

    void Apply();

    string DescribeCurrent();

    string DescribeTarget();
}

/// <summary>Windows не дала изменить параметр (раздел принадлежит SYSTEM и т. п.).</summary>
public sealed class ChangeDeniedException : Exception
{
    public ChangeDeniedException(string message)
        : base(message)
    {
    }

    public ChangeDeniedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Попытка изменить то, что программа трогать не должна (ошибка в программе).</summary>
public sealed class SafetyViolationException : Exception
{
    public SafetyViolationException(string message)
        : base(message)
    {
    }
}

/// <summary>Понятные тексты ошибок.</summary>
public static class ErrorText
{
    public static string ForUser(Exception ex) => ex switch
    {
        ChangeDeniedException => ex.Message,
        UnauthorizedAccessException => "Windows не дала доступ. " + ex.Message,
        System.Security.SecurityException => "Windows не дала доступ. " + ex.Message,
        TimeoutException => "Операция не успела завершиться вовремя. " + ex.Message,
        OperationCanceledException => "Операция отменена",
        _ => ex.Message,
    };
}
