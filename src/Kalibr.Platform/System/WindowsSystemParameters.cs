using System.ComponentModel;
using System.Runtime.InteropServices;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

/// <summary>SystemParametersInfoW, SetSysColors, SendMessageTimeout(WM_SETTINGCHANGE).</summary>
public sealed unsafe partial class WindowsSystemParameters : ISystemParameters
{
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SpiGetAnimation = 0x0048;
    private const uint SpiSetAnimation = 0x0049;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpiSetDoubleClickTime = 0x0020;
    private const uint SpiGetDeskWallpaper = 0x0073;
    private const uint SpiSetDeskWallpaper = 0x0014;
    private const int ColorDesktop = 1;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    public bool GetFlag(uint getAction)
    {
        int value = 0;
        Check(SystemParametersInfo(getAction, 0, &value, 0), getAction);
        return value != 0;
    }

    public void SetFlag(uint setAction, bool value, bool byUiParam)
    {
        bool ok = byUiParam
            ? SystemParametersInfo(setAction, value ? 1u : 0u, null, SpifUpdateIniFile | SpifSendChange)
            : SystemParametersInfo(setAction, 0, (void*)(value ? 1 : 0), SpifUpdateIniFile | SpifSendChange);
        Check(ok, setAction);
    }

    public bool GetMinMaxAnimation()
    {
        var info = new AnimationInfo { CbSize = (uint)sizeof(AnimationInfo) };
        Check(SystemParametersInfo(SpiGetAnimation, info.CbSize, &info, 0), SpiGetAnimation);
        return info.MinAnimate != 0;
    }

    public void SetMinMaxAnimation(bool enabled)
    {
        var info = new AnimationInfo { CbSize = (uint)sizeof(AnimationInfo), MinAnimate = enabled ? 1 : 0 };
        Check(SystemParametersInfo(SpiSetAnimation, info.CbSize, &info, SpifUpdateIniFile | SpifSendChange), SpiSetAnimation);
    }

    public void SetMouse(int threshold1, int threshold2, int speed)
    {
        int* values = stackalloc int[3] { threshold1, threshold2, speed };
        Check(SystemParametersInfo(SpiSetMouse, 0, values, SpifUpdateIniFile | SpifSendChange), SpiSetMouse);
    }

    public void SetDoubleClickTime(int milliseconds) =>
        Check(SystemParametersInfo(SpiSetDoubleClickTime, (uint)milliseconds, null, SpifUpdateIniFile | SpifSendChange), SpiSetDoubleClickTime);

    public string GetWallpaper()
    {
        char* buffer = stackalloc char[1024];
        Check(SystemParametersInfo(SpiGetDeskWallpaper, 1024, buffer, 0), SpiGetDeskWallpaper);
        return new string(buffer);
    }

    public void SetWallpaper(string path)
    {
        fixed (char* p = path)
        {
            Check(SystemParametersInfo(SpiSetDeskWallpaper, 0, p, SpifUpdateIniFile | SpifSendChange), SpiSetDeskWallpaper);
        }
    }

    public void SetDesktopColor(byte r, byte g, byte b)
    {
        int element = ColorDesktop;
        uint color = (uint)(r | (g << 8) | (b << 16));
        SetSysColors(1, &element, &color);
    }

    public void BroadcastSettingChange(string area)
    {
        fixed (char* p = area)
        {
            SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, (IntPtr)p, SmtoAbortIfHung, 2000, out _);
        }
    }

    private static void Check(bool ok, uint action)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"SystemParametersInfo 0x{action:X4}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public uint CbSize;
        public int MinAnimate;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint uiParam, void* pvParam, uint winIni);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSysColors(int count, int* elements, uint* rgbValues);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
