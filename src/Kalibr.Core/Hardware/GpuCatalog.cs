using System.Text.RegularExpressions;

namespace Kalibr.Core.Hardware;

public enum GpuFamily
{
    Unknown,
    NvidiaRtx50,
    NvidiaRtx40,
    NvidiaRtx30,
    NvidiaRtx20,
    NvidiaGtx16,
    NvidiaGtx10,
    NvidiaGtx900,
    NvidiaVolta,
    NvidiaOlder,
    AmdRdna,
    AmdVega,
    AmdPolaris,
    AmdGcnOlder,
    IntelArc,
    IntelIntegrated,
}

/// <summary>Семейство видеокарты по имени и коду производителя.</summary>
public static partial class GpuCatalog
{
    public static GpuVendor VendorFromPnpId(string? pnpDeviceId)
    {
        string id = pnpDeviceId?.ToUpperInvariant() ?? string.Empty;
        if (id.Contains("VEN_10DE", StringComparison.Ordinal))
        {
            return GpuVendor.Nvidia;
        }

        if (id.Contains("VEN_1002", StringComparison.Ordinal) || id.Contains("VEN_1022", StringComparison.Ordinal))
        {
            return GpuVendor.Amd;
        }

        return id.Contains("VEN_8086", StringComparison.Ordinal) ? GpuVendor.Intel : GpuVendor.Other;
    }

    public static GpuFamily Classify(string? name)
    {
        string n = name ?? string.Empty;
        if (NvRtx().Match(n) is { Success: true } rtx)
        {
            return rtx.Groups[1].Value[0] switch
            {
                '5' => GpuFamily.NvidiaRtx50,
                '4' => GpuFamily.NvidiaRtx40,
                '3' => GpuFamily.NvidiaRtx30,
                _ => GpuFamily.NvidiaRtx20,
            };
        }

        if (NvGtx16().IsMatch(n))
        {
            return GpuFamily.NvidiaGtx16;
        }

        if (NvGtx10().IsMatch(n) || n.Contains("TITAN Xp", StringComparison.OrdinalIgnoreCase) || n.Contains("TITAN X (Pascal)", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.NvidiaGtx10;
        }

        if (n.Contains("TITAN V", StringComparison.OrdinalIgnoreCase) || n.Contains("Quadro GV", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.NvidiaVolta;
        }

        if (NvGtx900().IsMatch(n) || n.Contains("TITAN X", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.NvidiaGtx900;
        }

        if (n.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.NvidiaOlder;
        }

        if (n.Contains("Arc", StringComparison.OrdinalIgnoreCase) && n.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.IntelArc;
        }

        if (n.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.IntelIntegrated;
        }

        if (AmdRdna().IsMatch(n))
        {
            return GpuFamily.AmdRdna;
        }

        if (AmdPolaris().IsMatch(n))
        {
            return GpuFamily.AmdPolaris;
        }

        if (n.Contains("Vega", StringComparison.OrdinalIgnoreCase) || n.Contains("Radeon VII", StringComparison.OrdinalIgnoreCase))
        {
            return GpuFamily.AmdVega;
        }

        if (AmdGcn().IsMatch(n))
        {
            return GpuFamily.AmdGcnOlder;
        }

        return GpuFamily.Unknown;
    }

    /// <summary>Старые Radeon (RX 400/500, Vega, R7/R9, HD 7000/8000): «оптимизация для игр в оконном режиме» может вызывать зависания.</summary>
    public static bool IsOldRadeon(GpuFamily family) => family is GpuFamily.AmdPolaris or GpuFamily.AmdVega or GpuFamily.AmdGcnOlder;

    /// <summary>Видеокарта поддерживает Resizable BAR: RTX 30+, Radeon RX 6000+, Intel Arc.</summary>
    public static bool SupportsResizableBar(GpuFamily family, string? name)
    {
        if (family is GpuFamily.NvidiaRtx30 or GpuFamily.NvidiaRtx40 or GpuFamily.NvidiaRtx50 or GpuFamily.IntelArc)
        {
            return true;
        }

        return family == GpuFamily.AmdRdna && !AmdRdna1().IsMatch(name ?? string.Empty);
    }

    [GeneratedRegex(@"RTX\s*(?:A\s*)?([2-5])0\d0", RegexOptions.IgnoreCase)]
    private static partial Regex NvRtx();

    [GeneratedRegex(@"GTX\s*16[5-6]0|GTX\s*16\d0", RegexOptions.IgnoreCase)]
    private static partial Regex NvGtx16();

    [GeneratedRegex(@"(?:GTX|GT)\s*10[3-8]0|GT\s*1030", RegexOptions.IgnoreCase)]
    private static partial Regex NvGtx10();

    [GeneratedRegex(@"GTX\s*9[5-8]0", RegexOptions.IgnoreCase)]
    private static partial Regex NvGtx900();

    [GeneratedRegex(@"RX\s*(?:[5-9]\d{3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmdRdna();

    [GeneratedRegex(@"RX\s*5\d{3}\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmdRdna1();

    [GeneratedRegex(@"RX\s*[45]\d0\b|RX\s*5[5-9]0X?T?\b|RX\s*590", RegexOptions.IgnoreCase)]
    private static partial Regex AmdPolaris();

    [GeneratedRegex(@"\bR[579]\s*\d{3}|\bHD\s*[78]\d{3}|R9\s*(?:Fury|Nano)", RegexOptions.IgnoreCase)]
    private static partial Regex AmdGcn();
}
