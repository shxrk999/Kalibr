using System.Runtime.InteropServices;
using Kalibr.Core.Changes;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

/// <summary>
/// Штатные схемы и их параметры через powrprof.dll.
/// </summary>
public sealed unsafe partial class WindowsPowerSchemes : IPowerSchemes
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;

    public Guid GetActive()
    {
        uint rc = PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr);
        if (rc != ErrorSuccess)
        {
            throw Fail("Не удалось прочитать активную схему питания", rc);
        }

        try
        {
            return *(Guid*)ptr;
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public void SetActive(Guid scheme)
    {
        uint rc = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (rc != ErrorSuccess)
        {
            throw Fail("Не удалось включить схему питания", rc);
        }
    }

    public bool Exists(Guid scheme)
    {
        const uint accessScheme = 16, noMoreItems = 259;
        for (uint index = 0; ; index++)
        {
            uint size = (uint)sizeof(Guid);
            uint rc = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, accessScheme, index, out Guid entry, ref size);
            if (rc == noMoreItems)
            {
                return false;
            }
            if (rc != ErrorSuccess)
            {
                throw Fail("Не удалось прочитать список схем питания", rc);
            }
            if (entry == scheme)
            {
                return true;
            }
        }
    }

    public void RestoreDefault(Guid scheme)
    {
        if (Exists(scheme))
        {
            return; // Windows сбрасывает значения, если восстановить уже существующую схему.
        }
        uint rc = PowerRestoreIndividualDefaultPowerScheme(ref scheme);
        if (rc != ErrorSuccess || !Exists(scheme))
        {
            throw new InvalidOperationException($"Windows не предоставила штатную схему «Максимальная производительность» (код {rc}).");
        }
    }

    public void Delete(Guid scheme)
    {
        uint rc = PowerDeleteScheme(IntPtr.Zero, ref scheme);
        if (rc != ErrorSuccess)
        {
            throw Fail("Не удалось удалить схему питания", rc);
        }
    }

    public uint? Read(Guid scheme, Guid subgroup, Guid setting, bool ac)
    {
        uint rc = ac
            ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint value)
            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
        return rc == ErrorSuccess ? value : null;
    }

    public void Write(Guid scheme, Guid subgroup, Guid setting, bool ac, uint value)
    {
        uint rc = ac
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);
        if (rc != ErrorSuccess)
        {
            throw Fail("Не удалось изменить параметр схемы питания", rc);
        }
    }

    private static Exception Fail(string message, uint code) =>
        code == ErrorAccessDenied
            ? new ChangeDeniedException(message + " (доступ запрещён)")
            : new InvalidOperationException($"{message} (код {code})");

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRestoreIndividualDefaultPowerScheme(ref Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerDeleteScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint access, uint index, out Guid entry, ref uint size);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr mem);
}
