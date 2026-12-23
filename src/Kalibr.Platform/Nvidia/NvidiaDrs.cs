using System.Runtime.InteropServices;
using Kalibr.Core.Changes;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.Nvidia;

/// <summary>
/// Настройки драйвера NVIDIA через официальный NVAPI DRS (nvapi64.dll, функции через nvapi_QueryInterface).
/// ID функций — из nvapi_interface.h (github.com/NVIDIA/nvapi), структура NVDRS_SETTING_V1 — из nvapi.h.
/// Меняется только текущий глобальный профиль.
/// </summary>
public sealed unsafe class NvidiaDrs : INvidiaSettings
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdCreateSession = 0x0694D52E;
    private const uint IdDestroySession = 0xDAD9CFF8;
    private const uint IdLoadSettings = 0x375DBD6B;
    private const uint IdSaveSettings = 0xFCBC7E14;
    private const uint IdGetCurrentGlobalProfile = 0x617BFF9F;
    private const uint IdGetSetting = 0x73BF8338;
    private const uint IdSetSetting = 0x577DD202;
    private const uint IdRestoreProfileDefaultSetting = 0x53F0381E;

    private const int NvapiOk = 0;
    private const int NvapiSettingNotFound = -160;
    private const int NvapiInvalidUserPrivilege = -137;
    private const int NvapiAccessDenied = -2;
    private const uint DwordType = 0;

    private static readonly uint SettingVersion = (uint)sizeof(NvdrsSetting) | (1u << 16);

    private readonly object sync = new();
    private readonly delegate* unmanaged[Cdecl]<uint, IntPtr> query;
    private readonly bool initialized;

    public NvidiaDrs()
    {
        if (!NativeLibrary.TryLoad("nvapi64.dll", out IntPtr lib) || !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr q))
        {
            return;
        }

        query = (delegate* unmanaged[Cdecl]<uint, IntPtr>)q;
        IntPtr init = query(IdInitialize);
        initialized = init != IntPtr.Zero && ((delegate* unmanaged[Cdecl]<int>)init)() == NvapiOk;
    }

    public bool IsAvailable => initialized;

    public NvSetting? Get(uint settingId)
    {
        NvdrsSetting* s = (NvdrsSetting*)NativeMemory.AllocZeroed((nuint)sizeof(NvdrsSetting));
        try
        {
            int status = WithSession(false, (session, profile) =>
            {
                s->Version = SettingVersion;
                return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, NvdrsSetting*, int>)Resolve(IdGetSetting))(session, profile, settingId, s);
            });
            if (status == NvapiSettingNotFound)
            {
                return null;
            }

            Check(status, "чтение настройки драйвера");
            return s->SettingType == DwordType ? new NvSetting(s->CurrentValue, s->IsCurrentPredefined != 0) : null;
        }
        finally
        {
            NativeMemory.Free(s);
        }
    }

    public string? GetName(uint settingId)
    {
        NvdrsSetting* s = (NvdrsSetting*)NativeMemory.AllocZeroed((nuint)sizeof(NvdrsSetting));
        try
        {
            int status = WithSession(false, (session, profile) =>
            {
                s->Version = SettingVersion;
                return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, NvdrsSetting*, int>)Resolve(IdGetSetting))(session, profile, settingId, s);
            });
            return status == NvapiOk ? new string(s->SettingName) : null;
        }
        finally
        {
            NativeMemory.Free(s);
        }
    }

    public void Set(uint settingId, uint value)
    {
        NvdrsSetting* s = (NvdrsSetting*)NativeMemory.AllocZeroed((nuint)sizeof(NvdrsSetting));
        try
        {
            s->Version = SettingVersion;
            s->SettingId = settingId;
            s->SettingType = DwordType;
            s->CurrentValue = value;
            Check(WithSession(true, (session, profile) => ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, NvdrsSetting*, int>)Resolve(IdSetSetting))(session, profile, s)), "изменение настройки драйвера");
        }
        finally
        {
            NativeMemory.Free(s);
        }
    }

    public void RestoreDefault(uint settingId)
    {
        int status = WithSession(true, (session, profile) => ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)Resolve(IdRestoreProfileDefaultSetting))(session, profile, settingId));
        if (status != NvapiSettingNotFound)
        {
            Check(status, "возврат настройки драйвера по умолчанию");
        }
    }

    private int WithSession(bool save, Func<IntPtr, IntPtr, int> action)
    {
        if (!initialized)
        {
            throw new InvalidOperationException("NVAPI недоступен");
        }

        lock (sync)
        {
            IntPtr session;
            Check(((delegate* unmanaged[Cdecl]<IntPtr*, int>)Resolve(IdCreateSession))(&session), "создание сеанса NVAPI");
            try
            {
                Check(((delegate* unmanaged[Cdecl]<IntPtr, int>)Resolve(IdLoadSettings))(session), "загрузка настроек драйвера");
                IntPtr profile;
                Check(((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, int>)Resolve(IdGetCurrentGlobalProfile))(session, &profile), "глобальный профиль");
                int status = action(session, profile);
                if (save && status == NvapiOk)
                {
                    Check(((delegate* unmanaged[Cdecl]<IntPtr, int>)Resolve(IdSaveSettings))(session), "сохранение настроек драйвера");
                }

                return status;
            }
            finally
            {
                ((delegate* unmanaged[Cdecl]<IntPtr, int>)Resolve(IdDestroySession))(session);
            }
        }
    }

    private IntPtr Resolve(uint id)
    {
        IntPtr fn = query(id);
        return fn != IntPtr.Zero ? fn : throw new InvalidOperationException($"Функция NVAPI 0x{id:X8} недоступна в этом драйвере");
    }

    private static void Check(int status, string what)
    {
        if (status == NvapiOk)
        {
            return;
        }

        if (status is NvapiInvalidUserPrivilege or NvapiAccessDenied)
        {
            throw new ChangeDeniedException($"Драйвер NVIDIA не дал выполнить: {what} (нужны права администратора)");
        }

        throw new InvalidOperationException($"NVAPI: {what} — код {status}");
    }

    /// <summary>NVDRS_SETTING_V1 (nvapi.h): 12320 байт, версия = размер | (1 &lt;&lt; 16).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NvdrsSetting
    {
        public uint Version;
        public fixed char SettingName[2048];
        public uint SettingId;
        public uint SettingType;
        public uint SettingLocation;
        public uint IsCurrentPredefined;
        public uint IsPredefinedValid;
        public uint PredefinedValue;
        public fixed byte PredefinedRest[4096];
        public uint CurrentValue;
        public fixed byte CurrentRest[4096];
    }
}
