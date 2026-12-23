using System.Runtime.InteropServices;

namespace Kalibr.Platform.Interop;

/// <summary>
/// Свойства устройства через CfgMgr32 (CM_Locate_DevNodeW, CM_Get_DevNode_PropertyW).
/// Ключи PCIe из pciprop.h: DEVPKEY_PciDevice_* = {3AB22E31-8264-4b4e-9AF5-A8D2D8E33E62},
/// CurrentLinkSpeed 9, CurrentLinkWidth 10, MaxLinkSpeed 11, MaxLinkWidth 12 (проверено через Get-PnpDeviceProperty).
/// </summary>
internal static unsafe partial class DeviceProperties
{
    private const int CrSuccess = 0;
    private const uint CmLocateDevNodeNormal = 0;
    private static readonly Guid PciDevice = new("3AB22E31-8264-4b4e-9AF5-A8D2D8E33E62");

    public static uint? PcieCurrentLinkSpeed(string instanceId) => GetUInt32(instanceId, PciDevice, 9);

    public static uint? PcieCurrentLinkWidth(string instanceId) => GetUInt32(instanceId, PciDevice, 10);

    public static uint? PcieMaxLinkSpeed(string instanceId) => GetUInt32(instanceId, PciDevice, 11);

    public static uint? PcieMaxLinkWidth(string instanceId) => GetUInt32(instanceId, PciDevice, 12);

    private static uint? GetUInt32(string instanceId, Guid category, uint pid)
    {
        if (CM_Locate_DevNodeW(out uint devInst, instanceId, CmLocateDevNodeNormal) != CrSuccess)
        {
            return null;
        }

        var key = new DevPropKey { FmtId = category, Pid = pid };
        uint value = 0;
        uint size = sizeof(uint);
        int cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint type, (byte*)&value, ref size, 0);
        const uint DevpropTypeUint32 = 0x00000007;
        return cr == CrSuccess && type == DevpropTypeUint32 && size == sizeof(uint) ? value : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FmtId;
        public uint Pid;
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint propertyType, byte* buffer, ref uint bufferSize, uint flags);
}
