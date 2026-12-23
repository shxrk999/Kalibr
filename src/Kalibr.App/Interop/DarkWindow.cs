using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kalibr.App.Interop;

/// <summary>
/// Тёмная рамка окна через DWM.
/// DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Windows 10 20H1+ и Windows 11; на более ранних сборках — 19),
/// DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36 (Windows 11, сборка 22000+).
/// См. learn.microsoft.com: DWMWINDOWATTRIBUTE.
/// </summary>
public static partial class DarkWindow
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    // COLORREF = 0x00BBGGRR
    private const int CaptionColor = 0x0012100F; // #0F1012
    private const int BorderColor = 0x002F2A27;  // #272A2F
    private const int TextColor = 0x00EFEDEC;    // #ECEDEF

    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) => Apply(window);
    }

    public static void Apply(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int on = 1;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref on, sizeof(int));
        }

        if (Environment.OSVersion.Version.Build >= 22000)
        {
            int caption = CaptionColor;
            int border = BorderColor;
            int text = TextColor;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
        }
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
