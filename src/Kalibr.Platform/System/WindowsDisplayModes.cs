using System.Management;
using System.Runtime.InteropServices;
using Kalibr.Core.SystemApi;
using Kalibr.Platform.Interop;

namespace Kalibr.Platform.SystemImpl;

/// <summary>Мониторы: EnumDisplaySettings и ChangeDisplaySettingsExW (смена частоты при текущем разрешении).</summary>
public sealed partial class WindowsDisplayModes : IDisplayModes
{
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint CdsTest = 0x00000002;
    private const int DispChangeSuccessful = 0;

    public IReadOnlyList<DisplayModeInfo> List()
    {
        Dictionary<string, string> names = MonitorNames();
        var result = new List<DisplayModeInfo>();
        var adapter = DisplayNative.DisplayDevice.Create();
        for (uint i = 0; DisplayNative.EnumDisplayDevices(null, i, ref adapter, 0); i++, adapter = DisplayNative.DisplayDevice.Create())
        {
            if ((adapter.StateFlags & DisplayNative.DisplayDeviceAttachedToDesktop) == 0 || (adapter.StateFlags & DisplayNative.DisplayDeviceMirroringDriver) != 0)
            {
                continue;
            }

            string device = adapter.Name;
            var current = DisplayNative.DevMode.Create();
            if (!DisplayNative.EnumDisplaySettings(device, DisplayNative.EnumCurrentSettings, ref current))
            {
                continue;
            }

            int maxHz = (int)current.DisplayFrequency;
            var mode = DisplayNative.DevMode.Create();
            for (int m = 0; DisplayNative.EnumDisplaySettings(device, m, ref mode); m++, mode = DisplayNative.DevMode.Create())
            {
                if (mode.PelsWidth == current.PelsWidth && mode.PelsHeight == current.PelsHeight && mode.DisplayFrequency > maxHz && mode.DisplayFrequency < 1000)
                {
                    maxHz = (int)mode.DisplayFrequency;
                }
            }

            string name = adapter.Description;
            var monitor = DisplayNative.DisplayDevice.Create();
            if (DisplayNative.EnumDisplayDevices(device, 0, ref monitor, DisplayNative.EddGetDeviceInterfaceName) &&
                names.TryGetValue(InterfaceToInstance(monitor.Id), out string? friendly))
            {
                name = friendly;
            }
            else if (DisplayNative.EnumDisplayDevices(device, 0, ref monitor, 0))
            {
                name = monitor.Description;
            }

            result.Add(new DisplayModeInfo(device, name, (int)current.PelsWidth, (int)current.PelsHeight, (int)current.DisplayFrequency, maxHz));
        }

        return result;
    }

    public bool SetFrequency(string deviceName, int hz)
    {
        var mode = DisplayNative.DevMode.Create();
        if (!DisplayNative.EnumDisplaySettings(deviceName, DisplayNative.EnumCurrentSettings, ref mode))
        {
            return false;
        }

        mode.DisplayFrequency = (uint)hz;
        mode.Fields = DmDisplayFrequency;
        if (ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero) != DispChangeSuccessful)
        {
            return false;
        }

        return ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero) == DispChangeSuccessful;
    }

    /// <summary>Имена мониторов из EDID (WmiMonitorID).</summary>
    internal static Dictionary<string, string> MonitorNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\wmi"), new ObjectQuery("SELECT InstanceName, UserFriendlyName FROM WmiMonitorID"));
            foreach (ManagementBaseObject row in searcher.Get())
            {
                string instance = row["InstanceName"]?.ToString() ?? string.Empty;
                int suffix = instance.LastIndexOf('_');
                if (suffix > 0)
                {
                    instance = instance[..suffix];
                }

                if (row["UserFriendlyName"] is ushort[] chars)
                {
                    string friendly = new string(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim();
                    if (friendly.Length > 0)
                    {
                        names[instance] = friendly;
                    }
                }
            }
        }
        catch (ManagementException)
        {
        }

        return names;
    }

    /// <summary>Возвращает идентификатор экземпляра монитора по пути его интерфейса.</summary>
    internal static string InterfaceToInstance(string interfaceName)
    {
        string s = interfaceName;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            s = s[4..];
        }

        int guid = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0)
        {
            s = s[..guid];
        }

        return s.Replace('#', '\\');
    }

    [LibraryImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ChangeDisplaySettingsEx(string deviceName, ref DisplayNative.DevMode devMode, IntPtr hwnd, uint flags, IntPtr lParam);
}
