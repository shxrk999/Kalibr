using Kalibr.Core.Changes;
using Kalibr.Core.Logging;
using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;
using Kalibr.Core.Services;
using Kalibr.Platform.Registry;
using Kalibr.Platform.Services;

namespace Kalibr.Platform.Tests;

/// <summary>
/// Для каждого теста выделяется отдельный раздел HKCU\Software\Kalibr.Tests-&lt;id&gt;.
/// Пути HKLM\…, HKCU\… перенаправляются туда — системные параметры не затрагиваются.
/// </summary>
internal sealed class RedirectedRegistry : IRegistry, IDisposable
{
    private readonly WindowsRegistry inner = new();
    private bool writeAttempted;

    public RedirectedRegistry()
    {
        Root = @"HKCU\Software\Kalibr.Tests-" + Guid.NewGuid().ToString("N");
    }

    public string Root { get; }

    public string Map(string keyPath)
    {
        (string hive, string sub) = RegPath.Split(keyPath);
        return sub.Length == 0 ? $@"{Root}\{hive}" : $@"{Root}\{hive}\{sub}";
    }

    public RegValue? GetValue(string keyPath, string name) => inner.GetValue(Map(keyPath), name);

    public void SetValue(string keyPath, string name, RegValue value)
    {
        writeAttempted = true;
        inner.SetValue(Map(keyPath), name, value);
    }

    public bool DeleteValue(string keyPath, string name) => inner.DeleteValue(Map(keyPath), name);

    public bool KeyExists(string keyPath) => inner.KeyExists(Map(keyPath));

    public bool DeleteKeyIfEmpty(string keyPath) => inner.DeleteKeyIfEmpty(Map(keyPath));

    public IReadOnlyList<string> GetSubKeyNames(string keyPath) => inner.GetSubKeyNames(Map(keyPath));

    public IReadOnlyList<string> GetValueNames(string keyPath) => inner.GetValueNames(Map(keyPath));

    public void Dispose()
    {
        if (!writeAttempted) return;
        using Microsoft.Win32.RegistryKey hkcu = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64);
        hkcu.DeleteSubKeyTree(Root["HKCU\\".Length..], throwOnMissingSubKey: false);
    }
}

internal sealed class NullLog : IActionLog
{
    public void Action(string text)
    {
    }

    public void Service(string text)
    {
    }

    public void Error(string text, Exception? exception = null)
    {
    }
}

public sealed class RegistryIntegrationTests : IDisposable
{
    private readonly RedirectedRegistry registry = new();
    private readonly string journalPath = Path.Combine(Path.GetTempPath(), "kalibr-it-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        registry.Dispose();
        foreach (string f in new[] { journalPath, journalPath + ".bak", journalPath + ".tmp" })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }
    }

    public static TheoryData<int> Kinds() => new() { 0, 1, 2, 3, 4, 5, 6 };

    private static RegValue Sample(int i) => i switch
    {
        0 => RegValue.Dword(uint.MaxValue),
        1 => RegValue.Qword(1L << 40),
        2 => RegValue.Str("Тёмная тема"),
        3 => RegValue.Expand(@"%SystemRoot%\System32"),
        4 => RegValue.Multi("один", string.Empty, "три"),
        5 => RegValue.Bin(0x9A, 0x00, 0x89, 0xFF),
        _ => RegValue.Str(string.Empty),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    [Trait("Category", "Portable")]
    public void WriteRead_AllKinds(int kind)
    {
        RegValue value = Sample(kind);
        registry.SetValue(@"HKCU\Software\Test", "V", value);
        Assert.True(value.ValueEquals(registry.GetValue(@"HKCU\Software\Test", "V")));
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void ApplyAndRollback_ExistingValue_RestoresExactly()
    {
        const string key = @"HKCU\Control Panel\Mouse";
        registry.SetValue(key, "MouseSpeed", RegValue.Str("1"));
        var log = new NullLog();
        var journal = new RollbackJournal(journalPath, log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);

        ChangeResult result = executor.Execute(new RegistryValueChange(registry, key, "MouseSpeed", RegValue.Str("0"), "Ускорение мыши"), "mouse");
        Assert.Equal(ChangeOutcome.Applied, result.Outcome);
        Assert.True(RegValue.Str("0").ValueEquals(registry.GetValue(key, "MouseSpeed")));

        // Перезапуск программы: журнал читается из файла.
        var reloaded = new RollbackJournal(journalPath, log);
        RestoreReport report = new RollbackService(reloaded, new IRestorer[] { new RegistryRestorer(registry) }, log).RestoreOwner("mouse");

        Assert.True(report.Success);
        Assert.True(RegValue.Str("1").ValueEquals(registry.GetValue(key, "MouseSpeed")));
        Assert.Equal(0, reloaded.Count);
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void ApplyAndRollback_AbsentValue_RemovesValueAndCreatedKeys()
    {
        const string key = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR";
        registry.SetValue(@"HKLM\SOFTWARE\Policies\Microsoft\Windows", "Keep", RegValue.Dword(1));
        var log = new NullLog();
        var journal = new RollbackJournal(journalPath, log);

        new ChangeExecutor(ExecutionMode.Live, journal, log)
            .Execute(new RegistryValueChange(registry, key, "AllowGameDVR", RegValue.Dword(0), "Game DVR"), "dvr");
        Assert.True(registry.KeyExists(key));

        new RollbackService(journal, new IRestorer[] { new RegistryRestorer(registry) }, log).RestoreAll();

        Assert.Null(registry.GetValue(key, "AllowGameDVR"));
        Assert.False(registry.KeyExists(key));
        Assert.True(registry.KeyExists(@"HKLM\SOFTWARE\Policies\Microsoft\Windows"));
    }

    [Fact]
    [Trait("Category", "Portable")]
    public void Preview_DoesNotWrite()
    {
        const string key = @"HKCU\System\GameConfigStore";
        var log = new NullLog();
        var journal = new RollbackJournal(journalPath, log);

        ChangeResult result = new ChangeExecutor(ExecutionMode.Preview, journal, log)
            .Execute(new RegistryValueChange(registry, key, "GameDVR_Enabled", RegValue.Dword(0), "Game DVR"), "dvr");

        Assert.Equal(ChangeOutcome.Planned, result.Outcome);
        Assert.Equal("нет значения", result.Current);
        Assert.False(registry.KeyExists(key));
        Assert.False(File.Exists(journalPath));
    }

    [Fact]
    public void RealRegistry_ReadOnly_KnownValueExists()
    {
        // Только чтение настоящего раздела: номер сборки Windows.
        RegValue? build = new WindowsRegistry().GetValue(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber");
        Assert.NotNull(build);
        Assert.Equal(RegKind.String, build.Kind);
    }

    [Fact]
    public void Services_ReadOnly()
    {
        var services = new WindowsServiceManager();
        ServiceState? eventLog = services.Get("EventLog");
        Assert.NotNull(eventLog);
        Assert.Equal(ServiceStart.Automatic, eventLog.Start);
        Assert.True(eventLog.Running);
        Assert.Null(services.Get("Kalibr_No_Such_Service"));
    }
}
