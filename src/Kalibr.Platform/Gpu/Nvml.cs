using System.Runtime.InteropServices;

namespace Kalibr.Platform.Gpu;

/// <summary>
/// NVML (nvml.dll из драйвера NVIDIA). Сигнатуры и коды — по nvml.h (github.com/NVIDIA/nvidia-settings, src/nvml.h).
/// Функции ищутся по имени: если в установленном драйвере функции нет — NVML_ERROR_FUNCTION_NOT_FOUND, а не падение.
/// </summary>
internal sealed unsafe class Nvml
{
    public const int Success = 0;
    public const int ErrorInvalidArgument = 2;
    public const int ErrorNotSupported = 3;
    public const int ErrorNoPermission = 4;
    public const int ErrorFunctionNotFound = 13;
    public const int ErrorGpuIsLost = 15;

    public const int ClockGraphics = 0;
    public const int ClockMem = 2;
    public const int TemperatureGpu = 0;

    private static readonly object Sync = new();
    private static Nvml? instance;
    private static bool tried;

    private readonly IntPtr library;
    private readonly Dictionary<string, IntPtr> cache = new();

    private Nvml(IntPtr library)
    {
        this.library = library;
    }

    /// <summary>Загруженная и инициализированная NVML или null.</summary>
    public static Nvml? Instance
    {
        get
        {
            lock (Sync)
            {
                if (tried)
                {
                    return instance;
                }

                tried = true;
                string[] candidates =
                {
                    Path.Combine(Environment.SystemDirectory, "nvml.dll"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll"),
                };
                foreach (string path in candidates)
                {
                    if (File.Exists(path) && NativeLibrary.TryLoad(path, out IntPtr lib))
                    {
                        var nvml = new Nvml(lib);
                        IntPtr init = nvml.Fn("nvmlInit_v2");
                        if (init != IntPtr.Zero && ((delegate* unmanaged[Cdecl]<int>)init)() == Success)
                        {
                            instance = nvml;
                        }

                        break;
                    }
                }

                return instance;
            }
        }
    }

    public static string ErrorText(int code) => code switch
    {
        ErrorNotSupported => "не поддерживается этой видеокартой или драйвером",
        ErrorNoPermission => "нет прав (нужен запуск от имени администратора)",
        ErrorFunctionNotFound => "функции нет в установленном драйвере",
        ErrorGpuIsLost => "видеокарта перестала отвечать",
        ErrorInvalidArgument => "драйвер отклонил значение",
        _ => $"код NVML {code}",
    };

    public int DeviceCount()
    {
        uint count = 0;
        IntPtr f = Fn("nvmlDeviceGetCount_v2");
        if (f == IntPtr.Zero)
        {
            return 0;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<uint*, int>)f)(&count) == Success ? (int)count : 0;
        }
    }

    public IntPtr Device(int index)
    {
        IntPtr device = IntPtr.Zero;
        IntPtr f = Fn("nvmlDeviceGetHandleByIndex_v2");
        if (f == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)f)((uint)index, &device) == Success ? device : IntPtr.Zero;
        }
    }

    public string? Name(IntPtr device)
    {
        byte* buffer = stackalloc byte[96];
        IntPtr f = Fn("nvmlDeviceGetName");
        if (f == IntPtr.Zero)
        {
            return null;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)f)(device, buffer, 96) == Success
                ? Marshal.PtrToStringUTF8((IntPtr)buffer)
                : null;
        }
    }

    public int GetUInt(string function, IntPtr device, out uint value)
    {
        uint v = 0;
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn(function);
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)f)(device, &v);
            }
        }

        value = v;
        return r;
    }

    public int GetUIntArg(string function, IntPtr device, uint arg, out uint value)
    {
        uint v = 0;
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn(function);
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, int>)f)(device, arg, &v);
            }
        }

        value = v;
        return r;
    }

    public int GetInt(string function, IntPtr device, out int value)
    {
        int v = 0;
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn(function);
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, int*, int>)f)(device, &v);
            }
        }

        value = v;
        return r;
    }

    public int GetUIntPair(string function, IntPtr device, out uint a, out uint b)
    {
        uint x = 0, y = 0;
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn(function);
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int>)f)(device, &x, &y);
            }
        }

        a = x;
        b = y;
        return r;
    }

    public int GetIntPair(string function, IntPtr device, out int a, out int b)
    {
        int x = 0, y = 0;
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn(function);
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int>)f)(device, &x, &y);
            }
        }

        a = x;
        b = y;
        return r;
    }

    /// <summary>nvmlDeviceGetUtilizationRates: nvmlUtilization_t { gpu, memory }.</summary>
    public int Utilization(IntPtr device, out uint gpu)
    {
        uint* u = stackalloc uint[2];
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn("nvmlDeviceGetUtilizationRates");
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)f)(device, u);
            }
        }

        gpu = u[0];
        return r;
    }

    /// <summary>nvmlDeviceGetMemoryInfo: nvmlMemory_t { total, free, used } в байтах.</summary>
    public int Memory(IntPtr device, out ulong total, out ulong used)
    {
        ulong* m = stackalloc ulong[3];
        int r = ErrorFunctionNotFound;
        IntPtr f = Fn("nvmlDeviceGetMemoryInfo");
        if (f != IntPtr.Zero)
        {
            lock (Sync)
            {
                r = ((delegate* unmanaged[Cdecl]<IntPtr, ulong*, int>)f)(device, m);
            }
        }

        total = m[0];
        used = m[2];
        return r;
    }

    public int SetUInt(string function, IntPtr device, uint value)
    {
        IntPtr f = Fn(function);
        if (f == IntPtr.Zero)
        {
            return ErrorFunctionNotFound;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, uint, int>)f)(device, value);
        }
    }

    public int SetInt(string function, IntPtr device, int value)
    {
        IntPtr f = Fn(function);
        if (f == IntPtr.Zero)
        {
            return ErrorFunctionNotFound;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, int, int>)f)(device, value);
        }
    }

    public int SetUIntUInt(string function, IntPtr device, uint a, uint b)
    {
        IntPtr f = Fn(function);
        if (f == IntPtr.Zero)
        {
            return ErrorFunctionNotFound;
        }

        lock (Sync)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint, int>)f)(device, a, b);
        }
    }

    private IntPtr Fn(string name)
    {
        lock (cache)
        {
            if (!cache.TryGetValue(name, out IntPtr f))
            {
                f = NativeLibrary.TryGetExport(library, name, out IntPtr p) ? p : IntPtr.Zero;
                cache[name] = f;
            }

            return f;
        }
    }
}
