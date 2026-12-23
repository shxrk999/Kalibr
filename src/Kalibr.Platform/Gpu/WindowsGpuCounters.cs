using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Kalibr.Core.Gpu;

namespace Kalibr.Platform.Gpu;

/// <summary>
/// Мониторинг AMD и Intel через счётчики Windows: «GPU Engine\Utilization Percentage» и «GPU Adapter Memory» (PDH).
/// Счётчики относятся к адаптеру по LUID; LUID видеокарты берётся из DXGI (IDXGIAdapter1::GetDesc1) по VEN/DEV.
/// Нагрузка считается как в диспетчере задач: сумма процессов по каждому типу движка, затем максимум по типам.
/// </summary>
public sealed partial class WindowsGpuCounters : IGpuMonitor
{
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;

    private IntPtr query;
    private readonly IntPtr engines;
    private readonly IntPtr dedicated;
    private readonly IntPtr shared;
    private readonly string luid;
    private readonly bool integrated;
    private readonly double totalMb;

    private WindowsGpuCounters(IntPtr query, IntPtr engines, IntPtr dedicated, IntPtr shared, DxgiAdapter adapter)
    {
        this.query = query;
        this.engines = engines;
        this.dedicated = dedicated;
        this.shared = shared;
        luid = adapter.LuidText;
        integrated = adapter.DedicatedVideoMemory < 512UL * 1024 * 1024;
        totalMb = (integrated ? adapter.SharedSystemMemory : adapter.DedicatedVideoMemory) / 1048576.0;
    }

    public string Source => "Счётчики Windows";

    /// <summary>Мониторинг адаптера с этим PnP-кодом (PCI\VEN_xxxx&amp;DEV_xxxx…) или null.</summary>
    public static WindowsGpuCounters? Open(string pnpDeviceId)
    {
        DxgiAdapter? adapter = Dxgi.Find(pnpDeviceId);
        if (adapter == null || PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) != 0)
        {
            return null;
        }

        if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr engines) != 0 ||
            PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr dedicated) != 0 ||
            PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out IntPtr shared) != 0 ||
            PdhCollectQueryData(q) != 0) // у счётчика загрузки значение появляется со второго измерения
        {
            _ = PdhCloseQuery(q);
            return null;
        }

        return new WindowsGpuCounters(q, engines, dedicated, shared, adapter);
    }

    public GpuSample Read()
    {
        uint status = PdhCollectQueryData(query);
        if (status != 0)
        {
            throw new InvalidOperationException($"Счётчики Windows не ответили (код 0x{status:X8})");
        }

        var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, double value) in Items(engines))
        {
            Match m = EngineName().Match(name);
            if (m.Success && m.Groups["luid"].Value.Equals(luid, StringComparison.OrdinalIgnoreCase))
            {
                string type = m.Groups["type"].Value;
                perEngine[type] = perEngine.GetValueOrDefault(type) + value;
            }
        }

        double? used = null;
        foreach ((string name, double value) in Items(integrated ? shared : dedicated))
        {
            if (name.StartsWith(luid, StringComparison.OrdinalIgnoreCase))
            {
                used = (used ?? 0) + value / 1048576.0;
            }
        }

        return new GpuSample
        {
            LoadPercent = perEngine.Count == 0 ? 0 : Math.Min(100, perEngine.Values.Max()),
            VramUsedMb = used,
            VramTotalMb = totalMb > 0 ? totalMb : null,
        };
    }

    public void Dispose()
    {
        IntPtr handle = Interlocked.Exchange(ref query, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            _ = PdhCloseQuery(handle);
        }
    }

    private static unsafe List<(string Name, double Value)> Items(IntPtr counter)
    {
        var result = new List<(string, double)>();
        uint size = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out uint count, IntPtr.Zero);
        if (status != PdhMoreData || size == 0)
        {
            return result;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out count, buffer) != 0)
            {
                return result;
            }

            // PDH_FMT_COUNTERVALUE_ITEM_W: LPWSTR szName; PDH_FMT_COUNTERVALUE { DWORD CStatus; double doubleValue (выравнивание 8) }.
            int itemSize = IntPtr.Size + 16;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * itemSize;
                string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                uint cstatus = (uint)Marshal.ReadInt32(item + IntPtr.Size);
                double value = *(double*)(item + IntPtr.Size + 8);
                if (name != null && cstatus <= 1)
                {
                    result.Add((name, value));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    [GeneratedRegex(@"(?<luid>luid_0x[0-9a-f]{8}_0x[0-9a-f]{8})_phys_\d+_eng_\d+_engtype_(?<type>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EngineName();

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}

internal sealed record DxgiAdapter(string Description, uint VendorId, uint DeviceId, ulong DedicatedVideoMemory, ulong SharedSystemMemory, uint LuidLow, int LuidHigh)
{
    /// <summary>Как в именах счётчиков: luid_0x00000000_0x0000D1A3.</summary>
    public string LuidText => string.Create(CultureInfo.InvariantCulture, $"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}");
}

/// <summary>Адаптеры DXGI (CreateDXGIFactory1 → IDXGIFactory1::EnumAdapters1 → IDXGIAdapter1::GetDesc1).</summary>
internal static unsafe class Dxgi
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private static readonly Guid FactoryIid = new("770aae78-f26f-4dba-a829-253c83d1b387");

    public static IReadOnlyList<DxgiAdapter> List()
    {
        var result = new List<DxgiAdapter>();
        Guid iid = FactoryIid;
        if (CreateDXGIFactory1(ref iid, out IntPtr factory) != 0)
        {
            return result;
        }

        try
        {
            IntPtr* vtable = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtable[12];
            byte* desc = stackalloc byte[320];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                int hr = enumAdapters1(factory, i, &adapter);
                if (hr == DxgiErrorNotFound || hr < 0)
                {
                    break;
                }

                try
                {
                    // DXGI_ADAPTER_DESC1: Description[128] WCHAR, VendorId, DeviceId, SubSysId, Revision,
                    // SIZE_T DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory, LUID AdapterLuid, UINT Flags.
                    new Span<byte>(desc, 320).Clear();
                    IntPtr* avt = *(IntPtr**)adapter;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)avt[10])(adapter, desc) == 0)
                    {
                        result.Add(new DxgiAdapter(
                            new string((char*)desc),
                            *(uint*)(desc + 256),
                            *(uint*)(desc + 260),
                            *(ulong*)(desc + 272),
                            *(ulong*)(desc + 288),
                            *(uint*)(desc + 296),
                            *(int*)(desc + 300)));
                    }
                }
                finally
                {
                    Release(adapter);
                }
            }
        }
        finally
        {
            Release(factory);
        }

        return result;
    }

    public static DxgiAdapter? Find(string pnpDeviceId)
    {
        Match m = Regex.Match(pnpDeviceId, @"VEN_(?<ven>[0-9A-F]{4})&DEV_(?<dev>[0-9A-F]{4})", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            return null;
        }

        uint ven = uint.Parse(m.Groups["ven"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        uint dev = uint.Parse(m.Groups["dev"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return List().FirstOrDefault(a => a.VendorId == ven && a.DeviceId == dev);
    }

    private static void Release(IntPtr unknown)
    {
        IntPtr* vtable = *(IntPtr**)unknown;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtable[2])(unknown);
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
}
