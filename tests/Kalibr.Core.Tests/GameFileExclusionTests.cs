using Kalibr.Core.Changes;
using Kalibr.Core.Rollback;
using Kalibr.Core.Security;

namespace Kalibr.Core.Tests;

public class GameFileExclusionTests
{
    private sealed class Files : IDefenderFileExclusions
    {
        private readonly HashSet<string> entries = new(StringComparer.OrdinalIgnoreCase);
        public bool Contains(string path) => entries.Contains(path);
        public void Add(string path) => entries.Add(path);
        public void Remove(string path) => entries.Remove(path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackPreservesPriorListEvenAfterFileIsDeleted(bool alreadyExcluded)
    {
        using var dir = new TempDir();
        string path = dir.File("game.exe");
        File.WriteAllBytes(path, []);
        var files = new Files();
        if (alreadyExcluded)
        {
            files.Add(path);
        }
        var change = new GameFileExclusion(files, path);
        var log = new FakeLog();
        var journal = new RollbackJournal(dir.File("rollback.json"), log);
        var executor = new ChangeExecutor(ExecutionMode.Live, journal, log);
        Assert.Equal(alreadyExcluded ? ChangeOutcome.AlreadyApplied : ChangeOutcome.Applied, executor.Execute(change, change.Kind).Outcome);
        Assert.True(change.IsApplied());
        Assert.Equal(ChangeOutcome.AlreadyApplied, executor.Execute(change, change.Kind).Outcome);
        File.Delete(path);
        var rollback = new RollbackService(journal, [new GameFileExclusionRestorer(files)], log);
        Assert.True(rollback.RestoreAll().Success);
        Assert.Equal(alreadyExcluded, files.Contains(path));
        Assert.Equal(0, journal.Count);
    }

    [Theory]
    [InlineData(@"C:\Games")]
    [InlineData(@"C:\Games\*.exe")]
    [InlineData(@"C:\%TEMP%\game.exe")]
    [InlineData(@"\\server\games\game.exe")]
    [InlineData(@"C:\Games\file:game.exe")]
    [InlineData("game.exe")]
    public void RejectsNonLiteralFileTargets(string path) =>
        Assert.Throws<ArgumentException>(() => new GameFileExclusion(new Files(), path));
}
