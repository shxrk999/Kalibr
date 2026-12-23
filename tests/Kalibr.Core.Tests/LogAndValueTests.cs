using Kalibr.Core.Logging;
using Kalibr.Core.Operations;
using Kalibr.Core.Registry;

namespace Kalibr.Core.Tests;

public class LogAndValueTests
{
    [Fact]
    public void Log_FormatParseRoundTrip()
    {
        var entry = new LogEntry(new DateTime(2026, 11, 11, 15, 41, 37), LogKind.Error, "Не удалось: что-то");
        Assert.Equal(entry, ActionLog.Parse(ActionLog.Format(entry)));
        Assert.Null(ActionLog.Parse("мусор"));
    }

    [Fact]
    public void Log_ServiceEntriesAreNotActions_AndHistoryIsLoaded()
    {
        using var dir = new TempDir();
        string path = dir.File("log.txt");

        var first = new ActionLog(path);
        first.Service("Запуск программы");
        Assert.False(first.HasActions);

        first.Action("Применено: игровой режим");
        var second = new ActionLog(path);

        Assert.True(second.HasActions);
        Assert.Equal(2, second.Entries.Count);
    }

    [Fact]
    public void Log_MultilineTextBecomesOneLine()
    {
        using var dir = new TempDir();
        var log = new ActionLog(dir.File("log.txt"));
        log.Error("Ошибка", new InvalidOperationException("строка 1\r\nстрока 2"));
        Assert.Single(File.ReadAllLines(dir.File("log.txt")));
    }

    public static TheoryData<RegValue> Values() => new()
    {
        RegValue.Dword(0),
        RegValue.Dword(uint.MaxValue),
        RegValue.Qword(long.MinValue),
        RegValue.Str(string.Empty),
        RegValue.Str("Тёмная тема"),
        RegValue.Expand(@"%SystemRoot%\x"),
        RegValue.Multi("a", string.Empty, "в"),
        RegValue.Bin(0, 1, 2, 255),
        new RegValue(RegKind.None, new byte[] { 7 }),
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void RegValueCodec_RoundTrip(RegValue value)
    {
        var data = new Dictionary<string, string?>();
        RegValueCodec.Encode(value, data);
        Assert.True(value.ValueEquals(RegValueCodec.Decode(data)));
    }

    [Fact]
    public void RegValueCodec_Absent()
    {
        var data = new Dictionary<string, string?>();
        RegValueCodec.Encode(null, data);
        Assert.Null(RegValueCodec.Decode(data));
    }

    [Fact]
    public async Task OperationRunner_ErrorDoesNotThrow_AndIsReported()
    {
        var log = new FakeLog();
        var runner = new OperationRunner(log);
        string? failed = null;
        runner.Failed += (title, message) => failed = message;

        bool ok = await runner.RunAsync("Проверка", new Action<OperationContext>(_ => throw new InvalidOperationException("сбой")));

        Assert.False(ok);
        Assert.Equal("сбой", failed);
        Assert.Single(log.Errors);
        Assert.False(runner.IsBusy);
    }

    [Fact]
    public async Task OperationRunner_OneOperationAtATime()
    {
        var runner = new OperationRunner(new FakeLog());
        var gate = new TaskCompletionSource();
        Task<bool> first = runner.RunAsync("Первая", _ => gate.Task);

        Assert.True(runner.IsBusy);
        Assert.False(await runner.RunAsync("Вторая", _ => Task.CompletedTask));

        gate.SetResult();
        Assert.True(await first);
    }
}
