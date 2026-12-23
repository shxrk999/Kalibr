using System.Runtime.InteropServices;

namespace Kalibr.Platform.Interop;

/// <summary>
/// EnumDisplayDevicesW / EnumDisplaySettingsW (winuser.h). Структуры DEVMODEW (220 байт) и DISPLAY_DEVICEW (840 байт)
/// описаны по документации learn.microsoft.com.
/// </summary>
internal static unsafe partial class DisplayNative
{
    public const int EnumCurrentSettings = -1;
    public const uint EddGetDeviceInterfaceName = 0x00000001;
    public const int DisplayDeviceAttachedToDesktop = 0x00000001;
    public const int DisplayDevicePrimaryDevice = 0x00000004;
    public const int DisplayDeviceMirroringDriver = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    public struct DevMode
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;
        public fixed char FormName[32];
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint IcmMethod;
        public uint IcmIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;

        public static DevMode Create() => new() { Size = (ushort)sizeof(DevMode) };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayDevice
    {
        public int Cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public int StateFlags;
        public fixed char DeviceId[128];
        public fixed char DeviceKey[128];

        public static DisplayDevice Create() => new() { Cb = sizeof(DisplayDevice) };

        public string Name
        {
            get
            {
                fixed (char* p = DeviceName)
                {
                    return new string(p);
                }
            }
        }

        public string Description
        {
            get
            {
                fixed (char* p = DeviceString)
                {
                    return new string(p);
                }
            }
        }

        public string Id
        {
            get
            {
                fixed (char* p = DeviceId)
                {
                    return new string(p);
                }
            }
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayDevices(string? device, uint devNum, ref DisplayDevice displayDevice, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);
}
