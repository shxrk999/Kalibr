using System.Diagnostics;
using System.Management;
using System.ServiceProcess;
using System.Text;
using Kalibr.Core.Changes;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

/// <summary>
/// Зарезервированное хранилище: Get/Set-WindowsReservedStorageState (модуль DISM PowerShell),
/// запасной путь — DISM /Online /Set-ReservedStorageState. Точный ответ Windows возвращается как есть.
/// </summary>
public sealed class WindowsReservedStorage : IReservedStorage
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(15);
    private (DateTime At, bool? Value)? cache;

    /// <summary>Запрос занимает 1–2 секунды, поэтому ответ кэшируется на 15 секунд (сбрасывается после изменения).</summary>
    public bool? IsEnabled()
    {
        if (cache is { } c && DateTime.UtcNow - c.At < CacheTime)
        {
            return c.Value;
        }

        bool? value = Query();
        cache = (DateTime.UtcNow, value);
        return value;
    }

    private static bool? Query()
    {
        (int code, string output) = ProcessRunner.Run("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-WindowsReservedStorageState).ReservedStorageState\"", 60);
        string text = output.Trim();
        if (code != 0)
        {
            return null;
        }

        if (text.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ? false : null;
    }

    public ReservedStorageResult SetEnabled(bool enabled)
    {
        cache = null;
        string state = enabled ? "Enabled" : "Disabled";
        (int code, string output) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"Set-WindowsReservedStorageState -State {state} -ErrorAction Stop\"", 300);
        if (code == 0)
        {
            return new ReservedStorageResult(ReservedStorageOutcome.Done, Clean(output, "Готово"));
        }

        (int dismCode, string dismOutput) = ProcessRunner.Run("dism.exe", $"/Online /Set-ReservedStorageState /State:{state}", 300);
        string message = Clean(dismOutput, Clean(output, $"код {dismCode}"));
        if (dismCode == 0)
        {
            return new ReservedStorageResult(ReservedStorageOutcome.Done, message);
        }

        bool busy = IsBusy(output) || IsBusy(dismOutput);
        return new ReservedStorageResult(busy ? ReservedStorageOutcome.Busy : ReservedStorageOutcome.Failed, message);
    }

    /// <summary>«Занято»: хранилище используется обслуживанием (0x800F0975 или текст «in use» / «используется»).</summary>
    public static bool IsBusy(string text) =>
        text.Contains("0x800f0975", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("in use", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("используется", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("занят", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string text, string fallback)
    {
        string t = string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("At line", StringComparison.Ordinal) && !l.StartsWith("+", StringComparison.Ordinal)));
        return t.Length == 0 ? fallback : t;
    }
}

/// <summary>Физические сетевые адаптеры: MSFT_NetAdapter с HardwareInterface и без Virtual.</summary>
public sealed class WindowsNetworkAdapters : INetworkAdapters
{
    public IReadOnlyList<NetAdapterRef> Physical()
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\StandardCimv2"),
            new ObjectQuery("SELECT DeviceID, InterfaceDescription, HardwareInterface, Virtual FROM MSFT_NetAdapter"));
        return searcher.Get().Cast<ManagementBaseObject>()
            .Where(n => n["HardwareInterface"] is true && n["Virtual"] is not true)
            .Select(n => new NetAdapterRef(n["DeviceID"]?.ToString() ?? string.Empty, n["InterfaceDescription"]?.ToString() ?? string.Empty))
            .Where(n => n.InstanceGuid.Length > 0)
            .ToArray();
    }
}

/// <summary>Перезапуск проводника и службы уведомлений текущего пользователя.</summary>
public sealed class WindowsShellActions : IShellActions
{
    /// <summary>Завершает проводник только в текущем сеансе; Windows перезапускает его сама от имени пользователя.</summary>
    public void RestartExplorer()
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process p in Process.GetProcessesByName("explorer").Where(p => p.SessionId == session))
        {
            using (p)
            {
                p.Kill();
                p.WaitForExit(5000);
            }
        }

        Thread.Sleep(1500);
        if (!Process.GetProcessesByName("explorer").Any(p => p.SessionId == session))
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
    }

    /// <summary>Перезапуск WpnUserService_* — переключатель «Уведомления» сразу показывает новое состояние.</summary>
    public void RestartNotificationService()
    {
        foreach (ServiceController sc in ServiceController.GetServices().Where(s => s.ServiceName.StartsWith("WpnUserService_", StringComparison.OrdinalIgnoreCase)))
        {
            using (sc)
            {
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                }

                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            }
        }
    }
}

/// <summary>Точка восстановления через WMI SystemRestore.CreateRestorePoint (root\default).</summary>
public static class RestorePoints
{
    /// <summary>Возвращает текст ответа; true — создана.</summary>
    public static (bool Ok, string Message) Create(string description)
    {
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            ManagementBaseObject args = cls.GetMethodParameters("CreateRestorePoint");
            args["Description"] = description;
            args["RestorePointType"] = 12; // MODIFY_SETTINGS
            args["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
            ManagementBaseObject result = cls.InvokeMethod("CreateRestorePoint", args, null);
            uint code = Convert.ToUInt32(result["ReturnValue"], System.Globalization.CultureInfo.InvariantCulture);
            return code == 0
                ? (true, "Точка восстановления создана")
                : (false, $"Windows не создала точку восстановления (код {code}). Проверьте, включена ли защита системы для диска C.");
        }
        catch (ManagementException ex)
        {
            return (false, "Не удалось создать точку восстановления: " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException("Нужны права администратора", ex);
        }
    }
}

/// <summary>Запуск консольной программы с ожиданием и чтением вывода.</summary>
public static class ProcessRunner
{
    static ProcessRunner()
    {
        // Консольные программы Windows пишут в кодировке OEM (866 для русской Windows).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static (int ExitCode, string Output) Run(string file, string arguments, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Консольные программы Windows (dism, pnputil, takeown, sc…) пишут в кодировке OEM.
            StandardOutputEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            StandardErrorEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
        };
        if (file.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.Arguments = "-OutputFormat Text " + arguments;
            psi.Environment["PSModulePath"] = null;
        }

        using Process p = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить {file}");
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutSeconds * 1000))
        {
            p.Kill(true);
            throw new System.TimeoutException($"{file} не ответил за {timeoutSeconds} с");
        }

        return (p.ExitCode, (stdout.Result + "\n" + stderr.Result).Trim());
    }
}
