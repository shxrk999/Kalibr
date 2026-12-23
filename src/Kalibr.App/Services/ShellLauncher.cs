using System.Diagnostics;
using System.ComponentModel;

namespace Kalibr.App.Services;

/// <summary>Открытие адресов и страниц Windows.</summary>
public static class ShellLauncher
{
    /// <summary>«Безопасность Windows» → «Изоляция ядра».</summary>
    public const string CoreIsolation = "windowsdefender://coreisolation";

    /// <summary>Параметры → Система → Дисплей → Графика.</summary>
    public const string GraphicsSettings = "ms-settings:display-advancedgraphics";

    public const string DisplaySettings = "ms-settings:display";
    public const string WindowsUpdate = "ms-settings:windowsupdate";
    public const string DefenderSettings = "windowsdefender://threatsettings";
    public const string DeviceEncryption = "ms-settings:deviceencryption";
    public const string XboxGameBarStore = "ms-windows-store://pdp/?productid=9NZKPSTSNW4P";

    /// <summary>Открывает адрес; false — Windows не смогла открыть.</summary>
    public static bool Open(string target, string arguments = "")
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
