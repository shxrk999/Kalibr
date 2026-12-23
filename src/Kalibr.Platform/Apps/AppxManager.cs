using System.Text.Json;
using Kalibr.Core.Apps;
using Kalibr.Core.Changes;
using Kalibr.Core.Safety;
using Kalibr.Platform.Runtime;
using Kalibr.Platform.SystemImpl;

namespace Kalibr.Platform.Apps;

public sealed record AppRemoval(string Package, bool Removed, string Message);

/// <summary>
/// Встроенные приложения: Get-AppxPackage -AllUsers и Get-AppxProvisionedPackage -Online (чтение),
/// Remove-AppxPackage -AllUsers и Remove-AppxProvisionedPackage -Online -AllUsers (удаление) с повторной проверкой.
/// </summary>
public sealed class AppxManager
{
    private const string GameBarPackage = "Microsoft.XboxGamingOverlay";
    private const string AllUsers = "Get-AppxPackage -AllUsers -ErrorAction Stop | Select-Object -ExpandProperty Name -Unique";
    private const string CurrentUser = "Get-AppxPackage -ErrorAction Stop | Select-Object -ExpandProperty Name -Unique";
    private const string Provisioned = "Get-AppxProvisionedPackage -Online -ErrorAction Stop | Select-Object -ExpandProperty DisplayName";

    /// <summary>Имена установленных и подготовленных в образе пакетов. Без доступа к общему списку читает текущего пользователя.</summary>
    public IReadOnlySet<string> Present()
    {
        string[] installed = Query(AllUsers) ?? Query(CurrentUser)
            ?? throw new InvalidOperationException("Windows не вернула список установленных приложений");
        var names = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
        names.UnionWith(Query(Provisioned) ?? Array.Empty<string>());
        return names;
    }

    public AppRemoval Remove(string package)
    {
        if (ProtectedItems.IsNeverRemoveApp(package))
        {
            throw new SafetyViolationException($"Приложение {package} программа не удаляет");
        }

        if (!AppCatalog.IsSafePackageName(package) || AppCatalog.All.All(a => !a.Package.Equals(package, StringComparison.OrdinalIgnoreCase)))
        {
            throw new SafetyViolationException($"Пакета {package} нет в списке удаляемых");
        }

        if (!AppEnvironment.IsElevated)
        {
            return new AppRemoval(package, false, "Для удаления нужны права администратора");
        }

        string script =
            $"Get-AppxPackage -AllUsers -Name '{package}' | Remove-AppxPackage -AllUsers -ErrorAction Continue; " +
            $"Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq '{package}' | Remove-AppxProvisionedPackage -Online -AllUsers -ErrorAction Continue";
        (int _, string output) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", 600);

        string[]? installed = Query(AllUsers);
        string[]? provisioned = Query(Provisioned);
        if (installed == null || provisioned == null)
        {
            return new AppRemoval(package, false, "Windows не вернула полный список пакетов. Результат удаления не подтверждён.");
        }

        bool stillThere = installed.Contains(package, StringComparer.OrdinalIgnoreCase)
            || provisioned.Contains(package, StringComparer.OrdinalIgnoreCase);
        return stillThere
            ? new AppRemoval(package, false, string.IsNullOrWhiteSpace(output) ? "Windows не удалила приложение" : FirstLine(output))
            : new AppRemoval(package, true, "Удалено");
    }

    public AppRemoval RemoveGameBarForCurrentUser()
    {
        const string query = "Get-AppxPackage -Name '" + GameBarPackage + "' -ErrorAction Stop";
        string script = query + " | ForEach-Object { " +
            "if ($_.NonRemovable) { throw 'Windows защищает этот пакет' }; " +
            "Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop }";
        (int code, string output) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", 120);
        if (code != 0)
        {
            return new AppRemoval(GameBarPackage, false, "Windows не удалила Xbox Game Bar. " + FirstLine(output));
        }

        string[]? remaining = Query(query + " | Select-Object -ExpandProperty Name");
        return remaining is { Length: 0 }
            ? new AppRemoval(GameBarPackage, true, "Xbox Game Bar отсутствует у текущего пользователя")
            : new AppRemoval(GameBarPackage, false, "Не удалось подтвердить удаление Xbox Game Bar");
    }

    private static string[]? Query(string command)
    {
        string script = $"ConvertTo-Json -InputObject @({command}) -Compress";
        (int code, string output) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", 120);
        if (code != 0 || !output.StartsWith('['))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(output);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("At line", StringComparison.Ordinal)) ?? text;
}
