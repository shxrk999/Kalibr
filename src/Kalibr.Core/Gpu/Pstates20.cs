using System.Buffers.Binary;

namespace Kalibr.Core.Gpu;

/// <summary>
/// Разбор и сборка NV_GPU_PERF_PSTATES20_INFO_V1 (nvapi.h, github.com/NVIDIA/nvapi):
/// version, bIsEditable, numPstates, numClocks, numBaseVoltages, pstates[16];
/// pstate = pstateId, bIsEditable, clocks[8] (по 44 байта), baseVoltages[4] (по 24 байта) — 456 байт.
/// clock = domainId, typeId, bIsEditable, freqDelta_kHz {value, min, max}, data {single.freq_kHz | range.minFreq_kHz, maxFreq_kHz, …}.
/// Любое отклонение от ожидаемого формата — null: программа ничего не записывает.
/// </summary>
public static class Pstates20
{
    public const int Size = 7316;
    public const uint Version1 = Size | (1u << 16);
    public const int DomainGraphics = 0;
    public const int DomainMemory = 4;

    private const int PstatesOffset = 20;
    private const int PstateSize = 456;
    private const int ClocksOffset = 8;
    private const int ClockSize = 44;
    private const int MaxPstates = 16;
    private const int MaxClocks = 8;

    /// <summary>Пределы смещений, которым программа доверяет: ±3 ГГц (данные вне них — признак другого формата).</summary>
    private const int SaneDeltaKhz = 3_000_000;

    public static PstateClocks? Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < Size || ReadU(buffer, 0) != Version1)
        {
            return null;
        }

        int numPstates = Read(buffer, 8);
        int numClocks = Read(buffer, 12);
        if (numPstates is < 1 or > MaxPstates || numClocks is < 1 or > MaxClocks)
        {
            return null;
        }

        for (int p = 0; p < numPstates; p++)
        {
            int ps = PstatesOffset + p * PstateSize;
            if (Read(buffer, ps) != 0)
            {
                continue; // нужно P0 — максимальная производительность
            }

            OffsetRange? core = null;
            OffsetRange? memory = null;
            int coreOffset = 0, memoryOffset = 0, baseCore = 0, baseMemory = 0;
            for (int c = 0; c < numClocks; c++)
            {
                int ce = ps + ClocksOffset + c * ClockSize;
                int domain = Read(buffer, ce);
                int type = Read(buffer, ce + 4);
                bool editable = (Read(buffer, ce + 8) & 1) != 0;
                int value = Read(buffer, ce + 12);
                int min = Read(buffer, ce + 16);
                int max = Read(buffer, ce + 20);
                if (type is not (0 or 1) || min > value || value > max || min < -SaneDeltaKhz || max > SaneDeltaKhz)
                {
                    return null;
                }

                int baseKhz = type == 1 ? Read(buffer, ce + 28) : Read(buffer, ce + 24);
                if (!editable || max <= min)
                {
                    continue;
                }

                if (domain == DomainGraphics)
                {
                    core = new OffsetRange(min / 1000, max / 1000);
                    coreOffset = value / 1000;
                    baseCore = baseKhz / 1000;
                }
                else if (domain == DomainMemory)
                {
                    memory = new OffsetRange(min / 1000, max / 1000);
                    memoryOffset = value / 1000;
                    baseMemory = baseKhz / 1000;
                }
            }

            return core == null
                ? null
                : new PstateClocks
                {
                    Core = core,
                    CoreOffset = coreOffset,
                    BaseCoreMHz = baseCore,
                    Memory = memory,
                    MemoryOffset = memoryOffset,
                    BaseMemoryMHz = baseMemory,
                };
        }

        return null;
    }

    /// <summary>Буфер записи одного смещения в P0 (как в открытых реализациях: один P-state, одна частота).</summary>
    public static byte[] BuildDelta(int domain, int offsetMHz)
    {
        byte[] buffer = new byte[Size];
        Write(buffer, 0, unchecked((int)Version1));
        Write(buffer, 8, 1); // numPstates
        Write(buffer, 12, 1); // numClocks
        Write(buffer, PstatesOffset, 0); // P0
        int ce = PstatesOffset + ClocksOffset;
        Write(buffer, ce, domain);
        Write(buffer, ce + 12, offsetMHz * 1000);
        return buffer;
    }

    /// <summary>Пустой буфер для чтения.</summary>
    public static byte[] NewReadBuffer()
    {
        byte[] buffer = new byte[Size];
        Write(buffer, 0, unchecked((int)Version1));
        return buffer;
    }

    private static int Read(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadInt32LittleEndian(b[offset..]);

    private static uint ReadU(ReadOnlySpan<byte> b, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]);

    private static void Write(byte[] b, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offset), value);
}
