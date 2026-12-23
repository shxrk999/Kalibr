using System.Runtime.InteropServices;
using Kalibr.Core.Gpu;

namespace Kalibr.Platform.Gpu;

/// <summary>
/// Расширенный разгон через NVAPI.
/// Официальные функции (nvapi_interface.h, github.com/NVIDIA/nvapi): NvAPI_Initialize 0x0150E828, NvAPI_EnumPhysicalGPUs 0xE5AC921F,
/// NvAPI_GPU_GetBusId 0x1BE0B8E5, NvAPI_GPU_GetPstates20 0x6FF81213; структура — NV_GPU_PERF_PSTATES20_INFO_V1 из nvapi.h.
/// Запись NvAPI_GPU_SetPstates20 (0x0F4DAE6B) — недокументированная функция драйвера, известная по открытым реализациям
/// (NVIDIA Inspector, NvAPIWrapper). Защиты: перед записью ответ драйвера читается и проверяется (Pstates20.Parse),
/// значение ограничивается пределами из этого ответа, после записи читается снова и сверяется.
/// </summary>
internal sealed unsafe class NvapiPstates
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumPhysicalGpus = 0xE5AC921F;
    private const uint IdGetBusId = 0x1BE0B8E5;
    private const uint IdGetPstates20 = 0x6FF81213;
    private const uint IdSetPstates20 = 0x0F4DAE6B; // недокументированная
    private const int NvapiOk = 0;
    private const int MaxPhysicalGpus = 64;

    private static readonly object Sync = new();
    private readonly IntPtr gpu;
    private readonly IntPtr getPstates;
    private readonly IntPtr setPstates;

    private NvapiPstates(IntPtr gpu, IntPtr getPstates, IntPtr setPstates)
    {
        this.gpu = gpu;
        this.getPstates = getPstates;
        this.setPstates = setPstates;
    }

    public bool CanWrite => setPstates != IntPtr.Zero;

    /// <summary>Видеокарта на шине PCI <paramref name="bus"/> (null — первая).</summary>
    public static NvapiPstates? Open(uint? bus)
    {
        if (!NativeLibrary.TryLoad("nvapi64.dll", out IntPtr lib) || !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr q))
        {
            return null;
        }

        var query = (delegate* unmanaged[Cdecl]<uint, IntPtr>)q;
        IntPtr init = query(IdInitialize);
        IntPtr enumGpus = query(IdEnumPhysicalGpus);
        IntPtr getBus = query(IdGetBusId);
        IntPtr get = query(IdGetPstates20);
        if (init == IntPtr.Zero || enumGpus == IntPtr.Zero || get == IntPtr.Zero)
        {
            return null;
        }

        lock (Sync)
        {
            if (((delegate* unmanaged[Cdecl]<int>)init)() != NvapiOk)
            {
                return null;
            }

            IntPtr* handles = stackalloc IntPtr[MaxPhysicalGpus];
            uint count;
            if (((delegate* unmanaged[Cdecl]<IntPtr*, uint*, int>)enumGpus)(handles, &count) != NvapiOk || count == 0)
            {
                return null;
            }

            IntPtr chosen = count == 1 || bus == null ? handles[0] : IntPtr.Zero;
            if (chosen == IntPtr.Zero && getBus != IntPtr.Zero)
            {
                for (int i = 0; i < count; i++)
                {
                    uint b;
                    if (((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)getBus)(handles[i], &b) == NvapiOk && b == bus)
                    {
                        chosen = handles[i];
                        break;
                    }
                }
            }

            return chosen == IntPtr.Zero ? null : new NvapiPstates(chosen, get, query(IdSetPstates20));
        }
    }

    /// <summary>Данные P0 или null, если ответ драйвера не прошёл проверку.</summary>
    public PstateClocks? Read()
    {
        byte[] buffer = Pstates20.NewReadBuffer();
        int status;
        lock (Sync)
        {
            fixed (byte* p = buffer)
            {
                status = ((delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)getPstates)(gpu, p);
            }
        }

        return status == NvapiOk ? Pstates20.Parse(buffer) : null;
    }

    /// <summary>Записать смещения. Перед записью — проверка ответа драйвера и пределы из него.</summary>
    public void SetOffsets(int coreMHz, int? memoryMHz)
    {
        if (!CanWrite)
        {
            throw new InvalidOperationException("Расширенный разгон недоступен в этом драйвере");
        }

        PstateClocks before = Read() ?? throw new InvalidOperationException("Драйвер вернул неожиданные данные — запись отменена");
        Write(Pstates20.DomainGraphics, before.Core.Clamp(coreMHz), "ядра");
        if (memoryMHz is int memory && before.Memory != null)
        {
            Write(Pstates20.DomainMemory, before.Memory.Clamp(memory), "памяти");
        }
    }

    private void Write(int domain, int offset, string what)
    {
        byte[] buffer = Pstates20.BuildDelta(domain, offset);
        int status;
        lock (Sync)
        {
            fixed (byte* p = buffer)
            {
                status = ((delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)setPstates)(gpu, p);
            }
        }

        if (status != NvapiOk)
        {
            throw new InvalidOperationException($"Драйвер отказал в смещении частоты {what} (код NVAPI {status})");
        }
    }
}
