using System.Diagnostics;
using System.Management;
using Kalibr.Core.Gpu;
using Kalibr.Core.Hardware;
using Kalibr.Platform.Hardware;

namespace Kalibr.Platform.Gpu;

/// <summary>Какая видеокарта показывается на странице и чем её опрашивать.</summary>
public static class GpuDetector
{
    /// <summary>Основная видеокарта: NVIDIA, затем дискретная AMD или Intel Arc, затем встроенная.</summary>
    public static GpuDescriptor? Detect()
    {
        var gpus = new List<(string Name, string Pnp, GpuVendor Vendor)>();
        using (var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController"))
        {
            searcher.Options.Timeout = TimeSpan.FromSeconds(15);
            foreach (ManagementBaseObject row in searcher.Get())
            {
                string pnp = row["PNPDeviceID"]?.ToString() ?? string.Empty;
                if (pnp.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
                {
                    gpus.Add((row["Name"]?.ToString() ?? string.Empty, pnp, GpuCatalog.VendorFromPnpId(pnp)));
                }
            }
        }

        var best = gpus
            .OrderBy(g => g.Vendor switch
            {
                GpuVendor.Nvidia => 0,
                GpuVendor.Amd => 1,
                GpuVendor.Intel when g.Name.Contains("Arc", StringComparison.OrdinalIgnoreCase) => 2,
                GpuVendor.Intel => 3,
                _ => 4,
            })
            .FirstOrDefault();
        return best.Pnp == null ? null : new GpuDescriptor(best.Name, best.Vendor, best.Pnp, HardwareCollector.ReadIsLaptop());
    }

    /// <summary>Источник показаний: NVML для NVIDIA, счётчики Windows для остальных.</summary>
    public static IGpuMonitor? OpenMonitor(GpuDescriptor gpu, NvidiaGpu? nvidia) =>
        gpu.Vendor == GpuVendor.Nvidia && nvidia?.IsAvailable == true
            ? nvidia
            : WindowsGpuCounters.Open(gpu.PnpDeviceId);

    /// <summary>«Открыть панель производителя» (AMD Software, Intel Graphics Command Center / Arc Control) или страница поддержки.</summary>
    public static void OpenVendorPanel(GpuVendor vendor)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] exes = vendor switch
        {
            GpuVendor.Amd => new[] { Path.Combine(programFiles, @"AMD\CNext\CNext\RadeonSoftware.exe") },
            GpuVendor.Intel => new[] { Path.Combine(programFiles, @"Intel\Intel Arc Control\ArcControl.exe") },
            _ => Array.Empty<string>(),
        };
        string? exe = exes.FirstOrDefault(File.Exists);
        if (exe != null)
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            return;
        }

        if (vendor == GpuVendor.Intel && HasPackage("AppUp.IntelGraphicsExperience_"))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\AppUp.IntelGraphicsExperience_8j3eq9eme6ctt!App") { UseShellExecute = true });
            return;
        }

        string url = vendor == GpuVendor.Amd ? "https://www.amd.com/ru/support/download/drivers.html" : "https://www.intel.ru/content/www/ru/ru/support/detect.html";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static bool HasPackage(string prefix)
    {
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        return key?.GetSubKeyNames().Any(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
