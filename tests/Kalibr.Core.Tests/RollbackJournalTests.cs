using Kalibr.Core.Rollback;
using Kalibr.Core.State;

namespace Kalibr.Core.Tests;

public class RollbackJournalTests
{
    private static RollbackEntry Entry(string target, string value) => new()
    {
        Kind = "registry",
        Target = target,
        Title = "Проверка",
        Data = { ["value"] = value },
    };

    [Fact]
    public void IndependentInstances_KeepChangesAndOwnersAcrossConcurrentWrites()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var first = new RollbackJournal(path, new FakeLog());
        var second = new RollbackJournal(path, new FakeLog());
        first.Record(Entry("common", "original"), "one");
        Parallel.For(0, 12, i =>
        {
            var journal = i % 2 == 0 ? first : second;
            journal.Record(Entry("item" + i, "v"), "owner" + i);
            journal.Record(Entry("common", "later"), "owner" + i);
        });

        Assert.Equal(13, first.Count);
        Assert.Equal(13, second.Find("registry", "common")!.Owners.Count);
        Assert.Equal("original", second.Find("registry", "common")!.Data["value"]);
        first.Remove("registry", "item0");
        second.AddOwner("registry", "item1", "two");
        Assert.Null(first.Find("registry", "item0"));
        Assert.Single(first.ForOwner("two"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"Version\":1,\"Entries\":[null]}")]
    [InlineData("{\"Version\":2,\"Entries\":[]}")]
    public void InvalidOrNewerJournal_IsNeverOverwritten(string contents)
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        File.WriteAllText(path, contents);
        var journal = new RollbackJournal(path, new FakeLog());
        Assert.Throws<InvalidDataException>(() => journal.Record(Entry("a", "1"), "one"));
        Assert.Equal(contents, File.ReadAllText(path));
    }

    [Fact]
    public void LockedPrimary_IsNotTreatedAsCorruptionAndBackupIsNotReplayed()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        journal.Record(Entry("1", "x"), "one");
        journal.Record(Entry("2", "y"), "two");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => journal.Record(Entry("3", "z"), "three"));
        }
        Assert.Equal(2, journal.Count);
        Assert.Empty(Directory.GetFiles(dir.Path, "rollback.json.corrupt-*"));
    }

    [Fact]
    public void MalformedSettings_ArePreservedBeforeFirstSuccessfulUpdate()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        const string broken = "{\"AppliedTweaks\":null}";
        File.WriteAllText(path, broken);
        var state = new AppStateStore(path);
        Assert.Empty(state.Current.AppliedTweaks);
        Assert.Equal(broken, File.ReadAllText(path));
        state.Update(s => s.LastBuild = "1");
        Assert.Equal(broken, File.ReadAllText(Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt-*"))));
        Assert.Equal("1", new AppStateStore(path).Current.LastBuild);
    }

    [Fact]
    public void Settings_MergeIndependentUpdatesAndDoNotPublishAFailedWrite()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        var first = new AppStateStore(path);
        var second = new AppStateStore(path);
        first.Update(s => s.MarkApplied("one", []));
        second.Update(s => s.LastBuild = "1");
        Assert.Contains("one", second.Current.AppliedTweaks);
        Directory.CreateDirectory(path + ".tmp");
        Assert.ThrowsAny<UnauthorizedAccessException>(() => second.Update(s => s.MarkAllRestored()));
        Assert.Contains("one", second.Current.AppliedTweaks);
        Assert.Equal("1", new AppStateStore(path).Current.LastBuild);
    }

    [Fact]
    public void FirstRecordWins_RepeatedApplyDoesNotOverwriteOriginal()
    {
        using var dir = new TempDir();
        var journal = new RollbackJournal(dir.File("rollback.json"), new FakeLog());

        Assert.Equal(RecordResult.Added, journal.Record(Entry(@"HKCU\A::X", "исходное"), "tweak1"));
        Assert.Equal(RecordResult.Existing, journal.Record(Entry(@"HKCU\A::X", "уже изменённое"), "tweak1"));

        RollbackEntry entry = Assert.Single(journal.Snapshot());
        Assert.Equal("исходное", entry.Data["value"]);
    }

    [Fact]
    public void SecondOwnerIsAddedWithoutOverwriting()
    {
        using var dir = new TempDir();
        var journal = new RollbackJournal(dir.File("rollback.json"), new FakeLog());

        journal.Record(Entry(@"HKCU\A::X", "1"), "tweak1");
        journal.Record(Entry(@"hkcu\a::x", "2"), "tweak2");

        RollbackEntry entry = Assert.Single(journal.Snapshot());
        Assert.Equal(new[] { "tweak1", "tweak2" }, entry.Owners);
        Assert.Equal("1", entry.Data["value"]);
    }

    [Fact]
    public void SurvivesReload_WithCyrillicAndNulls()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        var original = Entry(@"HKCU\Раздел::Имя", "значение");
        original.Data["empty"] = null;
        journal.Record(original, "tweak");

        var reloaded = new RollbackJournal(path, new FakeLog());

        RollbackEntry entry = Assert.Single(reloaded.Snapshot());
        Assert.Equal(@"HKCU\Раздел::Имя", entry.Target);
        Assert.Equal("значение", entry.Data["value"]);
        Assert.Null(entry.Data["empty"]);
        Assert.Contains("Раздел", File.ReadAllText(path));
    }

    [Fact]
    public void SaveLeavesNoTemporaryFile_AndKeepsBackup()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        journal.Record(Entry(@"HKCU\A::X", "1"), "t");
        journal.Record(Entry(@"HKCU\A::Y", "2"), "t");

        Assert.False(File.Exists(path + ".tmp"));
        Assert.True(File.Exists(path + ".bak"));
    }

    [Fact]
    public void CorruptedFile_IsRecoveredFromBackup()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        journal.Record(Entry(@"HKCU\A::X", "1"), "t");
        journal.Record(Entry(@"HKCU\A::Y", "2"), "t");

        // Сбой посреди записи основного файла.
        File.WriteAllText(path, "{ \"Version\": 1, \"Entries\": [ {\"Kind\": ");
        var log = new FakeLog();
        var reloaded = new RollbackJournal(path, log);

        Assert.Equal(new[] { @"HKCU\A::X", @"HKCU\A::Y" }, reloaded.Snapshot().Select(e => e.Target));
        Assert.NotEmpty(log.Errors);
        Assert.NotEmpty(Directory.GetFiles(dir.Path, "rollback.json.corrupt-*"));
    }

    [Fact]
    public void BlockedPrimaryReplacementDoesNotLeavePhantomBackupEntries()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        journal.Record(Entry("real", "before"), "owner");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => journal.Record(Entry("phantom", "2"), "owner"));
        }
        File.WriteAllText(path, "{");
        Assert.Equal("real", Assert.Single(journal.Snapshot()).Target);
        Assert.False(File.Exists(path + ".bak.previous"));
    }

    [Fact]
    public void FirstChangeSurvivesCorruptionAndUndoDoesNotReappear()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        var journal = new RollbackJournal(path, new FakeLog());
        journal.Record(Entry("first", "before"), "owner");
        File.WriteAllText(path, "{");
        Assert.Equal("before", Assert.Single(journal.Snapshot()).Data["value"]);
        journal.Remove("registry", "first");
        File.WriteAllText(path, "{");
        Assert.Empty(new RollbackJournal(path, new FakeLog()).Snapshot());
    }

    [Fact]
    public void BackupUnavailablePreventsNewChanges()
    {
        using var dir = new TempDir();
        string path = dir.File("rollback.json");
        Directory.CreateDirectory(path + ".bak");
        var journal = new RollbackJournal(path, new FakeLog());
        var failure = Record.Exception(() => journal.Record(Entry("x", "1"), "owner"));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void OlderSettingsKeepGpuSelectionOwnersAndUnknownFieldsDuringUpgrade()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        File.WriteAllText(path, """
            {"LastBuild":"old","AppliedTweaks":["power-plan"],"SkippedTargets":{"power-plan":["reg|usb"]},
             "Gpu":{"CoreOffset":25,"MemoryOffset":100,"ApplyAtLogon":true,"ExtraMode":3},"Other":{"Enabled":true}}
            """);
        new AppStateStore(path).Update(state => state.LastBuild = "new");
        var reloaded = new AppStateStore(path).Current;
        Assert.Equal("new", reloaded.LastBuild);
        Assert.Contains("power-plan", reloaded.AppliedTweaks);
        Assert.Contains("reg|usb", reloaded.SkippedFor("power-plan"));
        Assert.NotNull(reloaded.Gpu);
        Assert.True(reloaded.Gpu.ApplyAtLogon);
        Assert.Equal(100, reloaded.Gpu.MemoryOffset);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(json.RootElement.GetProperty("Other").GetProperty("Enabled").GetBoolean());
        Assert.Equal(3, json.RootElement.GetProperty("Gpu").GetProperty("ExtraMode").GetInt32());
    }

    [Fact]
    public void CorruptSettingsRecoverSelectionWithoutAutomaticallyEnablingOverclock()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        var state = new AppStateStore(path);
        state.Update(s => s.Gpu = new() { ApplyAtLogon = true, CoreOffset = 25, FanManual = true });
        state.Update(s => s.MarkApplied("mouse", []));
        File.WriteAllText(path, "{");
        var recovered = new AppStateStore(path);
        Assert.Contains("mouse", recovered.Current.AppliedTweaks);
        Assert.Equal(25, recovered.Current.Gpu?.CoreOffset);
        Assert.False(recovered.Current.Gpu?.ApplyAtLogon);
        Assert.False(recovered.Current.Gpu?.FanManual);
        recovered.Update(s => s.LastBuild = "new");
        Assert.Contains("mouse", new AppStateStore(path).Current.AppliedTweaks);
        Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public void MissingPrimarySettingsRecoverWithoutReenablingAutomaticTuning()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        var state = new AppStateStore(path);
        Assert.Null(state.RecoveryMessage);
        state.Update(s => s.Gpu = new() { ApplyAtLogon = true, MemoryOffset = 100 });
        File.Delete(path);
        var recovered = new AppStateStore(path);
        Assert.NotNull(recovered.RecoveryMessage);
        Assert.Equal(100, recovered.Current.Gpu?.MemoryOffset);
        Assert.False(recovered.Current.Gpu?.ApplyAtLogon);
    }

    [Fact]
    public void RemoveOwner_ReturnsRemainingCount()
    {
        using var dir = new TempDir();
        var journal = new RollbackJournal(dir.File("rollback.json"), new FakeLog());
        journal.Record(Entry(@"HKCU\A::X", "1"), "a");
        journal.Record(Entry(@"HKCU\A::X", "1"), "b");

        Assert.Equal(1, journal.RemoveOwner("registry", @"HKCU\A::X", "a"));
        Assert.Equal(new[] { "b" }, journal.Snapshot()[0].Owners);
    }
}
