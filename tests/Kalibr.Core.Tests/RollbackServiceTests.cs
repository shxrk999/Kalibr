using Kalibr.Core.Rollback;

namespace Kalibr.Core.Tests;

public class RollbackServiceTests
{
    private sealed class RecordingRestorer : IRestorer
    {
        public string Kind => "test";

        public List<string> Restored { get; } = new();

        public HashSet<string> Failing { get; } = new();

        public void Restore(RollbackEntry entry)
        {
            if (Failing.Contains(entry.Target))
            {
                throw new UnauthorizedAccessException("закрыто");
            }

            Restored.Add(entry.Target);
        }
    }

    private static (RollbackJournal Journal, RecordingRestorer Restorer, RollbackService Service, TempDir Dir) Create()
    {
        var dir = new TempDir();
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("rollback.json"), log);
        var restorer = new RecordingRestorer();
        return (journal, restorer, new RollbackService(journal, new[] { restorer }, log), dir);
    }

    private static RollbackEntry Entry(string target) => new() { Kind = "test", Target = target, Title = target };

    [Fact]
    public void NewRecordAfterConfirmation_AbortsBeforeRestoringAnything()
    {
        var (journal, restorer, service, dir) = Create();
        using (dir)
        {
            journal.Record(Entry("1"), "a");
            var confirmed = journal.Snapshot();
            journal.Record(Entry("2"), "a");
            Assert.Throws<InvalidOperationException>(() => service.RestoreAll(confirmed));
            Assert.Throws<InvalidOperationException>(() => service.RestoreOwner("a", confirmed));
            Assert.Empty(restorer.Restored);
            Assert.Equal(2, journal.Count);
        }
    }

    [Fact]
    public void OutdatedRestoreRequest_CannotDeleteNewOrSharedRecord()
    {
        var (journal, restorer, service, dir) = Create();
        using (dir)
        {
            journal.Record(Entry("1"), "a");
            var previous = journal.Snapshot();
            journal.AddOwner("test", "1", "b");
            Assert.False(service.RestoreEntries(previous).Success);
            journal.Remove("test", "1");
            journal.Record(new RollbackEntry { Kind = "test", Target = "1", Data = { ["v"] = "new" } }, "a");
            Assert.False(service.RestoreEntries(previous).Success);
            Assert.Empty(restorer.Restored);
            Assert.Equal("new", Assert.Single(journal.Snapshot()).Data["v"]);
        }
    }

    [Fact]
    public void RestoreAll_GoesInReverseOrder()
    {
        var (journal, restorer, service, dir) = Create();
        using (dir)
        {
            journal.Record(Entry("1"), "a");
            journal.Record(Entry("2"), "a");
            journal.Record(Entry("3"), "b");

            RestoreReport report = service.RestoreAll();

            Assert.True(report.Success);
            Assert.Equal(new[] { "3", "2", "1" }, restorer.Restored);
            Assert.Equal(0, journal.Count);
        }
    }

    [Fact]
    public void FailedEntries_StayInJournal()
    {
        var (journal, restorer, service, dir) = Create();
        using (dir)
        {
            journal.Record(Entry("1"), "a");
            journal.Record(Entry("2"), "a");
            restorer.Failing.Add("1");

            RestoreReport report = service.RestoreAll();

            Assert.False(report.Success);
            Assert.Equal(1, report.Restored);
            RollbackEntry left = Assert.Single(journal.Snapshot());
            Assert.Equal("1", left.Target);
        }
    }

    [Fact]
    public void RestoreOwner_KeepsValuesSharedWithOtherSettings()
    {
        var (journal, restorer, service, dir) = Create();
        using (dir)
        {
            journal.Record(Entry("shared"), "a");
            journal.Record(Entry("shared"), "b");
            journal.Record(Entry("own"), "a");

            RestoreReport report = service.RestoreOwner("a");

            Assert.Equal(1, report.Restored);
            Assert.Equal(1, report.Kept);
            Assert.Equal(new[] { "own" }, restorer.Restored);
            RollbackEntry left = Assert.Single(journal.Snapshot());
            Assert.Equal(new[] { "b" }, left.Owners);
        }
    }

    [Fact]
    public void UnknownKind_IsReportedNotThrown()
    {
        var (journal, _, service, dir) = Create();
        using (dir)
        {
            journal.Record(new RollbackEntry { Kind = "другое", Target = "x" }, "a");

            RestoreReport report = service.RestoreAll();

            Assert.Single(report.Failures);
            Assert.Equal(1, journal.Count);
        }
    }
}
