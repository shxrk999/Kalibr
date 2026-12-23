using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Platform.Drivers;
using Kalibr.Platform.Hardware;
using Kalibr.Platform.Registry;
using Xunit.Abstractions;

namespace Kalibr.Platform.Tests;

/// <summary>Драйверы на этом ПК: только чтение и запросы к сервису NVIDIA, ничего не скачивается и не ставится.</summary>
public sealed class DriverPlatformTests : IDisposable
{
    private readonly ITestOutputHelper output;
    private readonly string root = Path.Combine(Path.GetTempPath(), "kalibr-drv-" + Guid.NewGuid().ToString("N"));

    public DriverPlatformTests(ITestOutputHelper output)
    {
        this.output = output;
        Directory.CreateDirectory(root);
    }

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task Nvidia_ThisPc_ServiceAnswersAndCardIsSupported()
    {
        HardwareSnapshot s = new HardwareCollector(new WindowsRegistry()).Collect();
        GpuInfo? gpu = s.PrimaryGpu;
        if (gpu?.Vendor != GpuVendor.Nvidia)
        {
            return;
        }

        DriverCheck check = await new NvidiaDriverService().CheckAsync(gpu, s.IsLaptop, CancellationToken.None);
        output.WriteLine($"{gpu.Name}, установлен {HardwareText.NvidiaDriverVersion(gpu.DriverVersion)}: {check.Outcome} — {check.Message} — {check.Release?.Url}");
        Assert.NotEqual(DriverCheckOutcome.NotFound, check.Outcome);
        Assert.StartsWith("https://us.download.nvidia.com/", check.Release!.Url, StringComparison.Ordinal);
    }

    [Fact]
    public void Devices_ThisPc()
    {
        IReadOnlyList<DeviceRow> rows = DeviceInventory.List();
        foreach (DeviceRow r in rows)
        {
            output.WriteLine($"{r.Type} | {r.Name} | {r.Version} | {r.Date} | {r.Provider} | {r.Problem}");
        }

        Assert.Contains(rows, r => r.Type == "Сеть");
        Assert.DoesNotContain(rows, r => r.Type is "Printer" or "PrintQueue");
    }

    [Fact]
    public void WiredNic_AndPrepare_SelectsInfFromZip()
    {
        NicInfo? nic = NicDriverInstaller.WiredAdapter();
        output.WriteLine($"Сетевая карта: {nic?.Name} {nic?.VenDev} ({nic?.InterfaceAlias})");
        Assert.NotNull(nic);
        Assert.NotNull(nic.VenDev);

        // Архив, как у драйвера с сайта производителя: папки WIN10 и WIN11.
        string src = Path.Combine(root, "src");
        Directory.CreateDirectory(Path.Combine(src, "WIN10", "64"));
        Directory.CreateDirectory(Path.Combine(src, "WIN11", "64"));
        File.WriteAllText(Path.Combine(src, "WIN10", "64", "a.inf"), $"[Manufacturer]\n%M%=M,NTamd64\nPCI\\{nic.VenDev}");
        File.WriteAllText(Path.Combine(src, "WIN11", "64", "b.inf"), $"[Manufacturer]\n%M%=M,NTamd64.10.0\nPCI\\{nic.VenDev}");
        string zip = Path.Combine(root, "driver.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(src, zip);

        NicPackage package = NicDriverInstaller.Prepare(zip, nic, Path.Combine(root, "work"), windows11: true);
        Assert.NotNull(package.InfPath);
        Assert.EndsWith(Path.Combine("WIN11", "64", "b.inf"), package.InfPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Установщик производителя", NicDriverInstaller.Prepare(Path.Combine(root, "setup.exe"), nic, root, true).Message);
    }
}
