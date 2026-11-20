using System.Text;
using DuCom.Core.Diagnostics;
using DuCom.Core.Logging;

namespace DuCom.Core.Tests.Logging;

public sealed class SessionLogWriterTests
{
    [Fact]
    public async Task CloseDrainsEveryAcceptedRecord()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(directory.Path, "COM3", 1_024), metrics);
        await writer.StartAsync();

        for (int index = 0; index < 20; index++)
        {
            Assert.True(await writer.WriteAsync(new FormattedLogRecord($"line-{index}\r\n")));
        }

        await writer.StopAsync();

        string text = string.Concat(Directory.GetFiles(directory.Path, "*.txt").Order().Select(File.ReadAllText));
        Assert.Contains("line-0", text);
        Assert.Contains("line-19", text);
        Assert.Equal(20, metrics.Snapshot().WrittenLogRecords);
        Assert.Equal(0, metrics.Snapshot().FormattedLogBlocks);
        Assert.Null(writer.Fault);
    }

    [Fact]
    public async Task RotationCreatesCollisionSafeSegmentsWithoutLosingRecords()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(directory.Path, "COM3", 12, FileNameFormat: "{Port}-{Segment}"), metrics);
        await writer.StartAsync();

        await writer.WriteAsync(new FormattedLogRecord("12345678\r\n"));
        await writer.WriteAsync(new FormattedLogRecord("abcdefgh\r\n"));
        await writer.StopAsync();

        string[] files = Directory.GetFiles(directory.Path, "*.txt");
        Assert.Equal(2, files.Length);
        Assert.Equal("12345678\r\nabcdefgh\r\n", string.Concat(files.Order().Select(File.ReadAllText)));
    }

    [Fact]
    public async Task BatchPreservesSubrecordRotationBytesAndMetrics()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(
            new SessionLogWriterOptions(directory.Path, "COM3", 12, FileNameFormat: "batch-{Segment}"),
            metrics);
        await writer.StartAsync();

        FormattedLogRecord[] records =
        [
            new("12345678\r\n"),
            new("abcdefgh\r\n"),
            new("中文\r\n"),
        ];
        Assert.True(await writer.WriteBatchAsync(records));
        await writer.StopAsync();

        string[] files = Directory.GetFiles(directory.Path, "*.txt").Order().ToArray();
        Assert.Equal(3, files.Length);
        Assert.Equal(string.Concat(records.Select(record => record.Text)), string.Concat(files.Select(File.ReadAllText)));
        Assert.Equal(records.Length, metrics.Snapshot().WrittenLogRecords);
        Assert.Equal(records.Sum(record => Encoding.UTF8.GetByteCount(record.Text)), metrics.Snapshot().WrittenLogBytes);
    }

    [Fact]
    public async Task RotationCanBeDisabledAndFileNameFormatIsApplied()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        SessionLogWriterOptions options = new(
            directory.Path,
            "COM:3",
            RotationBytes: 4,
            FileNameFormat: "capture-{Port}-{Segment}",
            RotationEnabled: false);
        await using SessionLogWriter writer = new(options, metrics);
        await writer.StartAsync();

        await writer.WriteAsync(new FormattedLogRecord("12345678"));
        await writer.WriteAsync(new FormattedLogRecord("abcdefgh"));
        await writer.StopAsync();

        string[] files = Directory.GetFiles(directory.Path, "*.txt");
        Assert.Single(files);
        Assert.StartsWith("capture-COM_3-0000", Path.GetFileNameWithoutExtension(files[0]), StringComparison.Ordinal);
        Assert.Equal("12345678abcdefgh", File.ReadAllText(files[0]));
    }

    [Fact]
    public async Task DefaultFileNameFormatUsesReadableTimestampWithoutSegmentSuffix()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(directory.Path, "COM31"), metrics);
        await writer.StartAsync();

        Assert.True(await writer.WriteAsync(new FormattedLogRecord("data")));
        await writer.StopAsync();

        string fileName = Path.GetFileName(Assert.Single(Directory.GetFiles(directory.Path, "*.txt")));
        Assert.Matches(@"^COM31-\d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2}\.\d{3}\.txt$", fileName);
    }

    [Fact]
    public async Task DateSubdirectoryUsesReadableYearMonthDayFolder()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        DateTimeOffset before = DateTimeOffset.Now;
        await using SessionLogWriter writer = new(
            new SessionLogWriterOptions(directory.Path, "COM31", UseDateSubdirectory: true),
            metrics);

        await writer.StartAsync();
        Assert.True(await writer.WriteAsync(new FormattedLogRecord("data")));
        await writer.StopAsync();
        DateTimeOffset after = DateTimeOffset.Now;

        string[] files = Directory.GetFiles(directory.Path, "*.txt", SearchOption.AllDirectories);
        string file = Assert.Single(files);
        Assert.Equal(LogFolderLayout.SerialFolderName, Path.GetFileName(Path.GetDirectoryName(file)));
        string folder = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!)!;
        string beforeFolder = $"{before.Year:D4}-{before.Month:D2}-{before.Day:D2}";
        string afterFolder = $"{after.Year:D4}-{after.Month:D2}-{after.Day:D2}";
        Assert.True(folder == beforeFolder || folder == afterFolder, $"Unexpected date folder: {folder}");
    }

    [Fact]
    public async Task OutputDirectoryMatchesTheDirectoryContainingTheCurrentLogFile()
    {
        using TemporaryDirectory directory = new();
        SessionLogWriterOptions options = new(directory.Path, "COM31", UseDateSubdirectory: true);
        await using SessionLogWriter writer = new(options, new LoadMetrics());
        await writer.StartAsync();
        Assert.True(await writer.WriteAsync(new FormattedLogRecord("data")));
        await writer.StopAsync();

        string logFile = Assert.Single(Directory.GetFiles(directory.Path, "*.txt", SearchOption.AllDirectories));
        Assert.Equal(writer.OutputDirectory, Path.GetDirectoryName(logFile));
        Assert.Equal(logFile, writer.CurrentFilePath);
    }

    [Fact]
    public async Task SnapshotFlushesAndReturnsOnlyFilesCreatedByThisWriter()
    {
        using TemporaryDirectory directory = new();
        string oldFile = Path.Combine(directory.Path, "old.txt");
        await File.WriteAllTextAsync(oldFile, "old");
        await using SessionLogWriter writer = new(
            new SessionLogWriterOptions(directory.Path, "COM3", RotationBytes: 8, FileNameFormat: "run-{Segment}"),
            new LoadMetrics());
        await writer.StartAsync();

        Assert.True(await writer.WriteAsync(new FormattedLogRecord("12345678")));
        Assert.True(await writer.WriteAsync(new FormattedLogRecord("abcdefgh")));
        IReadOnlyList<SessionLogFileSnapshot> snapshot = await writer.CreateSnapshotAsync();

        Assert.Equal(2, snapshot.Count);
        Assert.DoesNotContain(snapshot, item => item.Path == oldFile);
        Assert.Equal("12345678abcdefgh", string.Concat(snapshot.Select(item => ReadSharedText(item.Path))));
        Assert.All(snapshot, item => Assert.Equal(8, item.Length));
    }

    [Fact]
    public async Task InvalidDirectoryProducesExplicitFaultAndRejectsWrites()
    {
        using TemporaryDirectory directory = new();
        string fileAsDirectory = Path.Combine(directory.Path, "not-a-directory");
        await File.WriteAllTextAsync(fileAsDirectory, "x");
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(fileAsDirectory, "COM3", 1_024), metrics);

        await writer.StartAsync();
        bool accepted = await writer.WriteAsync(new FormattedLogRecord("data"));
        await writer.StopAsync();

        Assert.False(accepted);
        Assert.NotNull(writer.Fault);
        Assert.True(metrics.Snapshot().Faults > 0);
    }

    [Fact]
    public async Task ShortDelayBatchFlushesInOrderBeforeClose()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(directory.Path, "COM3", 1_024), metrics);
        await writer.StartAsync();

        Assert.True(await writer.WriteAsync(new FormattedLogRecord("first\r\n")));
        Assert.True(await writer.WriteAsync(new FormattedLogRecord("second\r\n")));

        string path = await WaitForSingleLogFileAsync(directory.Path);
        await WaitUntilAsync(() => ReadSharedText(path) == "first\r\nsecond\r\n");

        Assert.Equal(2, metrics.Snapshot().WrittenLogRecords);
        Assert.Null(writer.Fault);
    }

    [Fact]
    public async Task LargeBatchPreservesOrderAndWrittenMetrics()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        await using SessionLogWriter writer = new(new SessionLogWriterOptions(directory.Path, "COM3", 1_000_000), metrics);
        await writer.StartAsync();

        string[] records = Enumerable.Range(0, 2_000).Select(index => $"{index:D4}\n").ToArray();
        foreach (string record in records)
        {
            Assert.True(await writer.WriteAsync(new FormattedLogRecord(record)));
        }

        await writer.StopAsync();

        Assert.Equal(string.Concat(records), string.Concat(Directory.GetFiles(directory.Path, "*.txt").Order().Select(File.ReadAllText)));
        Assert.Equal(records.Length, metrics.Snapshot().WrittenLogRecords);
        Assert.Equal(records.Sum(Encoding.UTF8.GetByteCount), metrics.Snapshot().WrittenLogBytes);
    }

    [Fact]
    public async Task MultipleBatchesUsePeriodicFlushInsteadOfFlushingEveryBatch()
    {
        using TemporaryDirectory directory = new();
        LoadMetrics metrics = new();
        RecordingObserver observer = new();
        SessionLogWriterOptions options = new(
            directory.Path,
            "COM3",
            1_000_000,
            FlushInterval: TimeSpan.FromMilliseconds(150));
        await using SessionLogWriter writer = new(options, metrics, observer);
        await writer.StartAsync();

        for (int index = 0; index < 10; index++)
        {
            Assert.True(await writer.WriteAsync(new FormattedLogRecord($"batch-{index}\r\n")));
            await Task.Delay(35);
        }

        await writer.StopAsync();

        Assert.InRange(observer.Count(SessionLogFlushReason.Periodic), 1, 4);
        Assert.Equal(1, observer.Count(SessionLogFlushReason.Close));
        Assert.Equal(0, observer.Count(SessionLogFlushReason.Fault));
        Assert.Equal(10, metrics.Snapshot().WrittenLogRecords);
    }

    [Fact]
    public async Task RotationAndCloseForceFlush()
    {
        using TemporaryDirectory directory = new();
        RecordingObserver observer = new();
        await using SessionLogWriter writer = new(
            new SessionLogWriterOptions(directory.Path, "COM3", RotationBytes: 8, FlushInterval: TimeSpan.FromSeconds(5)),
            new LoadMetrics(),
            observer);
        await writer.StartAsync();

        await writer.WriteAsync(new FormattedLogRecord("12345678"));
        await writer.WriteAsync(new FormattedLogRecord("abcdefgh"));
        await writer.StopAsync();

        Assert.Equal(1, observer.Count(SessionLogFlushReason.Rotation));
        Assert.Equal(1, observer.Count(SessionLogFlushReason.Close));
    }

    [Fact]
    public async Task RotationBypassAppendsDisconnectNewlineToCurrentFile()
    {
        using TemporaryDirectory directory = new();
        await using SessionLogWriter writer = new(
            new SessionLogWriterOptions(directory.Path, "COM3", RotationBytes: 8),
            new LoadMetrics());
        await writer.StartAsync();

        await writer.WriteAsync(new FormattedLogRecord("12345678"));
        await writer.WriteAsync(new FormattedLogRecord("\r\n", BypassRotation: true));
        await writer.StopAsync();

        string path = Assert.Single(Directory.GetFiles(directory.Path, "*.txt"));
        Assert.Equal("12345678\r\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(100)]
    public async Task RealRotationAboveDefaultQuotaRetainsLatestCompleteSegment(int rotationMiB)
    {
        using TemporaryDirectory directory = new();
        SessionLogWriterOptions options = new(directory.Path, "COM3", FileNameFormat: "owned-{Segment}");
        Assert.Equal(40L * 1024 * 1024, options.RotationBytes);
        if (rotationMiB != 40) options = options with { RotationBytes = rotationMiB * 1024L * 1024 };
        await using SessionLogWriter writer = new(options, new LoadMetrics());
        await writer.StartAsync();
        string chunk = new('x', 1024 * 1024);
        for (int segment = 0; segment < 2; segment++)
        {
            for (int index = 0; index < rotationMiB; index++) Assert.True(await writer.WriteAsync(new(chunk)));
        }
        Assert.True(await writer.WriteAsync(new("tail")));
        await writer.StopAsync();

        string[] files = Directory.GetFiles(directory.Path, "*.txt").Order().ToArray();
        Assert.Equal(2, files.Length);
        Assert.Equal(options.RotationBytes, new FileInfo(files[0]).Length);
        Assert.Equal("tail", File.ReadAllText(files[1]));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.ducom-owned"));
        Assert.Null(writer.Fault);
    }

    [Fact]
    public async Task QuotaProtectsLiveWritersAndCleansForeignTextFiles()
    {
        using TemporaryDirectory directory = new();
        // Foreign .txt files in a serial folder participate in the quota: oldest first, they
        // are deleted before any live writer's protected segments.
        string foreign = Path.Combine(directory.Path, "notes.txt");
        await File.WriteAllTextAsync(foreign, new string('n', 100));
        await using SessionLogWriter first = new(new(directory.Path, "COM1", 8, FileNameFormat: "{Port}-{Segment}", FolderQuotaBytes: 1), new LoadMetrics());
        await using SessionLogWriter second = new(new(directory.Path, "COM2", 8, FileNameFormat: "{Port}-{Segment}", FolderQuotaBytes: 1), new LoadMetrics());
        await first.StartAsync();
        await second.StartAsync();
        Assert.True(await first.WriteAsync(new("11111111")));
        Assert.True(await first.WriteAsync(new("22222222")));
        IReadOnlyList<SessionLogFileSnapshot> original = await first.CreateSnapshotAsync();
        for (int index = 0; index < 3; index++) Assert.True(await second.WriteAsync(new("abcdefgh")));
        _ = await second.CreateSnapshotAsync();
        Assert.All(original, file => Assert.True(File.Exists(file.Path)));
        Assert.True(await first.WriteAsync(new("!")));
        await first.StopAsync();
        await second.StopAsync();
        Assert.False(File.Exists(foreign));
        Assert.Null(first.Fault);
        Assert.Null(second.Fault);
    }

    [Fact]
    public async Task NewRunRetainsLatestCompleteSegmentAboveQuota()
    {
        using TemporaryDirectory directory = new();
        SessionLogWriterOptions options = new(directory.Path, "COM3", 8, FileNameFormat: "run-{Segment}", FolderQuotaBytes: 1);
        await using (SessionLogWriter previous = new(options, new LoadMetrics()))
        {
            await previous.StartAsync();
            Assert.True(await previous.WriteAsync(new("12345678")));
        }
        string previousPath = Assert.Single(Directory.GetFiles(directory.Path, "*.txt"));
        await using SessionLogWriter current = new(options, new LoadMetrics());
        await current.StartAsync();
        Assert.True(await current.WriteAsync(new("new")));
        _ = await current.CreateSnapshotAsync();
        Assert.Equal("12345678", File.ReadAllText(previousPath));
        Assert.Null(current.Fault);
    }

    [Fact]
    public async Task DisabledQuotaKeepsAllSegments()
    {
        using TemporaryDirectory directory = new();
        await using SessionLogWriter writer = new(new(directory.Path, "COM3", 8, FolderQuotaBytes: 0), new LoadMetrics());
        await writer.StartAsync();
        for (int index = 0; index < 3; index++) Assert.True(await writer.WriteAsync(new("12345678")));
        await writer.StopAsync();
        Assert.Equal(3, Directory.GetFiles(directory.Path, "*.txt").Length);
    }

    private static async Task<string> WaitForSingleLogFileAsync(string directoryPath)
    {
        string? path = null;
        await WaitUntilAsync(() =>
        {
            path = Directory.GetFiles(directoryPath, "*.txt").SingleOrDefault();
            return path is not null;
        });
        return path!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static string ReadSharedText(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DuCom.LogTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class RecordingObserver : ISessionLogWriterObserver
    {
        private readonly List<SessionLogFlushReason> _reasons = [];

        public void Flushed(SessionLogFlushReason reason)
        {
            lock (_reasons)
            {
                _reasons.Add(reason);
            }
        }

        public int Count(SessionLogFlushReason reason)
        {
            lock (_reasons)
            {
                return _reasons.Count(item => item == reason);
            }
        }
    }
}
