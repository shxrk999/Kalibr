using System.Runtime.InteropServices;
using Kalibr.Core.Changes;
using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.Nvidia;

/// <summary>NVAPI display configuration V2 for a single NVIDIA display path.</summary>
public sealed unsafe class NvidiaDisplayScaling : IGpuScaling
{
    private readonly object sync = new();
    private readonly delegate* unmanaged[Cdecl]<uint*, DisplayPath*, int> getConfig;
    private readonly delegate* unmanaged[Cdecl]<uint, DisplayPath*, uint, int> setConfig;

    public NvidiaDisplayScaling()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"), out IntPtr library) ||
            !NativeLibrary.TryGetExport(library, "nvapi_QueryInterface", out IntPtr entryPoint))
        {
            return;
        }

        var query = (delegate* unmanaged[Cdecl]<uint, IntPtr>)entryPoint;
        var initialize = (delegate* unmanaged[Cdecl]<int>)query(0x0150E828);
        if (initialize != null && initialize() == 0)
        {
            getConfig = (delegate* unmanaged[Cdecl]<uint*, DisplayPath*, int>)query(0x11ABCCF8);
            setConfig = (delegate* unmanaged[Cdecl]<uint, DisplayPath*, uint, int>)query(0x5D8CF8DE);
        }
    }

    public GpuScalingState? Read()
    {
        lock (sync)
        {
            DisplayPath path = default;
            DisplayTarget target = default;
            SourceMode source = default;
            TargetDetails details = default;
            return TryRead(&path, &target, &source, &details) ? new GpuScalingState(target.DisplayId, details.Scaling) : null;
        }
    }

    public void Set(uint displayId, uint mode)
    {
        lock (sync)
        {
            DisplayPath path = default;
            DisplayTarget target = default;
            SourceMode source = default;
            TargetDetails details = default;
            if (!TryRead(&path, &target, &source, &details) || target.DisplayId != displayId)
            {
                throw new ChangeDeniedException("Конфигурация экранов изменилась или недоступна");
            }

            details.Scaling = mode;
            const uint validateOnly = 1;
            const uint saveToPersistence = 2;
            int status = setConfig(1, &path, validateOnly);
            if (status != 0)
            {
                throw new ChangeDeniedException($"Драйвер NVIDIA отклонил режим масштабирования ({status})");
            }

            status = setConfig(1, &path, saveToPersistence);
            if (status != 0)
            {
                throw new InvalidOperationException($"Драйвер NVIDIA не применил масштабирование ({status})");
            }
        }
    }

    private bool TryRead(DisplayPath* path, DisplayTarget* target, SourceMode* source, TargetDetails* details)
    {
        uint count = 0;
        if (getConfig == null || setConfig == null || getConfig(&count, null) != 0 || count != 1)
        {
            return false;
        }

        path->Version = (uint)sizeof(DisplayPath) | (2u << 16);
        if (getConfig(&count, path) != 0 || count != 1 || path->TargetCount != 1 || (path->Flags & 1) != 0)
        {
            return false;
        }

        details->Version = (uint)sizeof(TargetDetails) | (1u << 16);
        target->Details = details;
        path->Target = target;
        path->Source = source;
        return getConfig(&count, path) == 0 && count == 1 && path->TargetCount == 1 && (path->Flags & 1) == 0 &&
            target->Details == details && target->DisplayId != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPath
    {
        public uint Version;
        public uint SourceId;
        public uint TargetCount;
        public DisplayTarget* Target;
        public SourceMode* Source;
        public uint Flags;
        public IntPtr OsAdapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayTarget
    {
        public uint DisplayId;
        public TargetDetails* Details;
        public uint TargetId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceMode
    {
        public uint Width, Height, ColorDepth, ColorFormat;
        public int X, Y;
        public uint Spanning, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetDetails
    {
        public uint Version, Rotation, Scaling, RefreshRate, Flags, Connector, TvFormat, TimingOverride;
        // NV_TIMING = 32 bytes of timing fields and 64 bytes of NV_TIMINGEXT.
        public fixed uint Timing[24];
    }
}
