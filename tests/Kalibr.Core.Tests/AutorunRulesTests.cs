using Kalibr.Core.Autoruns;
using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;

namespace Kalibr.Core.Tests;

public class AutorunRulesTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Program Files\\App\\app.exe --minimized", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Windows\\System32\\OneDriveSetup.exe /thfirstsetup", "C:\\Windows\\System32\\OneDriveSetup.exe")]
    [InlineData("app.exe /s", "app.exe")]
    [InlineData("", null)]
    public void ExecutableOf(string command, string? expected)
    {
        Assert.Equal(expected, AutorunRules.ExecutableOf(command));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(new byte[] { 0x02, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 0x07, 0, 0, 0 }, false)]
    public void ApprovedState(byte[]? value, bool enabled)
    {
        Assert.Equal(enabled, AutorunRules.IsApprovedEnabled(value));
    }

    private static AutorunEntry Entry(AutorunKind kind, string name, string key = "", string valueName = "", string company = "", string command = "") => new()
    {
        Id = name,
        Kind = kind,
        Name = name,
        Key = key,
        ValueName = valueName,
        Company = company,
        Command = command,
    };

    [Fact]
    public void Hidden()
    {
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Registry, "Windows Security", valueName: "SecurityHealth")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Registry, "CTF", command: @"C:\Windows\System32\ctfmon.exe")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Defender", key: "WinDefend")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Kaspersky Anti-Virus", company: "AO Kaspersky Lab")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "NVIDIA Display Container LS", key: "NVDisplay.ContainerLocalSystem", company: "NVIDIA Corporation")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Realtek Audio Universal Service", company: "Realtek Semiconductor")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Intel(R) Dynamic Application Loader Host Interface", company: "Intel Corporation")));
        Assert.True(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Служба поддержки Bluetooth", key: "bthserv")));
        Assert.False(AutorunRules.IsHidden(Entry(AutorunKind.Service, "Happ Proxy Client Service", key: "HappService", company: "FlyFrog LLC")));
        Assert.False(AutorunRules.IsHidden(Entry(AutorunKind.Registry, "Discord", valueName: "Discord", company: "Discord Inc.")));
    }

    [Fact]
    public void Hints()
    {
        Assert.NotNull(AutorunRules.Hint(Entry(AutorunKind.Service, "Happ Proxy Client Service")));
        Assert.NotNull(AutorunRules.Hint(Entry(AutorunKind.Service, "WireGuard Tunnel")));
        Assert.NotNull(AutorunRules.Hint(Entry(AutorunKind.Service, "VM Service", key: "CoworkVMService")));
        Assert.NotNull(AutorunRules.Hint(Entry(AutorunKind.Task, "Калибр — настройки видеокарты", command: "Kalibr.exe --apply-gpu")));
        Assert.Null(AutorunRules.Hint(Entry(AutorunKind.Service, "Steam Client Service")));
        Assert.Null(AutorunRules.Hint(Entry(AutorunKind.Registry, "Proxy tray")));
    }

    [Fact]
    public void Service_DisableIsManual_EnableRestoresAndStarts()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var registry = new FakeRegistry();
        var services = new FakeServices();
        services.States["Steam Client Service"] = new ServiceState("Steam Client Service", "Steam", ServiceStart.Automatic, true, false);
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var rollback = new RollbackService(journal, new IRestorer[] { new ServiceRestorer(services) }, log);
        var service = new AutorunService(journal, rollback, log, registry, null!, services);
        AutorunEntry entry = Entry(AutorunKind.Service, "Steam", key: "Steam Client Service") with { Id = "svc:Steam Client Service", IsEnabled = true };

        Assert.True(service.Toggle(entry, false).Ok);
        Assert.Equal(ServiceStart.Manual, services.States["Steam Client Service"].Start);
        Assert.Equal(new[] { "Steam Client Service" }, service.DisabledServiceNames());

        Assert.True(service.Toggle(entry with { IsEnabled = false }, true).Ok);
        Assert.Equal(ServiceStart.Automatic, services.States["Steam Client Service"].Start);
        Assert.True(services.States["Steam Client Service"].DelayedAutoStart);
        Assert.True(services.States["Steam Client Service"].Running, "Включение сразу запускает службу");
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void ProtectedService_CannotBeDisabled()
    {
        using var dir = new TempDir();
        var log = new FakeLog();
        var services = new FakeServices();
        services.States["Spooler"] = new ServiceState("Spooler", "Диспетчер печати", ServiceStart.Automatic, false, true);
        var journal = new RollbackJournal(dir.File("r.json"), log);
        var service = new AutorunService(journal, new RollbackService(journal, Array.Empty<IRestorer>(), log), log, new FakeRegistry(), null!, services);

        AutorunToggleResult r = service.Toggle(Entry(AutorunKind.Service, "Печать", key: "Spooler") with { Id = "svc:Spooler", IsEnabled = true }, false);

        Assert.False(r.Ok);
        Assert.Equal(ServiceStart.Automatic, services.States["Spooler"].Start);
    }
}
