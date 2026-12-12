using DuCom.Core.Diagnostics;

namespace DuCom.Core.Tests.Diagnostics;

public sealed class DiagnosticFileLogTests
{
    [Fact]
    public void WritesTimestampLevelMessageAndException()
    {
        using TemporaryDirectory directory = new();
        using DiagnosticFileLog log = new(directory.Path, "ducom.log", maximumFileBytes: 1_024, retainedFileCount: 2);

        log.Information("Application starting.");
        log.Error("Startup failed.", new InvalidOperationException("test failure"));

        string text = ReadShared(Path.Combine(directory.Path, "ducom.log"));
        Assert.Contains("[INFO] [T", text);
        Assert.Contains("] Application starting.", text);
        Assert.Contains("[ERROR] [T", text);
        Assert.Contains("] Startup failed.", text);
        Assert.Contains("InvalidOperationException: test failure", text);
    }

    [Fact]
    public void QueuedWriteKeepsEventTimeAndThreadAndReportsUnavailableWriter()
    {
        using TemporaryDirectory directory = new();
        using DiagnosticFileLog log = new(directory.Path);
        DateTimeOffset eventTime = new(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(8));

        Assert.True(log.TryInformationAt("Queued event.", eventTime, 42));
        Assert.Contains("2026-01-02 03:04:05.000 +08:00 [INFO] [T42] Queued event.", ReadShared(log.FilePath));

        log.Dispose();
        Assert.False(log.TryInformationAt("Not written.", eventTime, 42));
        Assert.False(log.TryWarning("Not written."));
    }

    [Fact]
    public void RotatesOversizedFileAndRetainsConfiguredCount()
    {
        using TemporaryDirectory directory = new();
        string activePath = Path.Combine(directory.Path, "ducom.log");
        File.WriteAllText(activePath, new string('x', 128));
        File.WriteAllText($"{activePath}.1", "older");
        File.WriteAllText($"{activePath}.2", "oldest");

        using DiagnosticFileLog log = new(directory.Path, "ducom.log", maximumFileBytes: 64, retainedFileCount: 2);
        log.Information("new session");

        Assert.True(File.Exists(activePath));
        Assert.True(File.Exists($"{activePath}.1"));
        Assert.True(File.Exists($"{activePath}.2"));
        Assert.False(File.Exists($"{activePath}.3"));
        Assert.Equal(new string('x', 128), File.ReadAllText($"{activePath}.1"));
    }

    [Fact]
    public void RotatesWhenActiveFileExceedsLimitDuringCurrentRun()
    {
        using TemporaryDirectory directory = new();
        string activePath = Path.Combine(directory.Path, "ducom.log");
        using DiagnosticFileLog log = new(directory.Path, "ducom.log", maximumFileBytes: 64, retainedFileCount: 2);

        log.Information(new string('x', 128));
        log.Information("new segment");

        Assert.True(File.Exists($"{activePath}.1"));
        Assert.Contains(new string('x', 128), File.ReadAllText($"{activePath}.1"));
        Assert.Contains("new segment", ReadShared(activePath));
    }

    [Fact]
    public void PruneDirectoryRetainsOnlyNewestFilesWithinLimits()
    {
        using TemporaryDirectory directory = new();
        string oldest = Path.Combine(directory.Path, "ducom-20260101-1.log");
        string middle = Path.Combine(directory.Path, "ducom-20260102-2.log");
        string newest = Path.Combine(directory.Path, "ducom-20260103-3.log");
        File.WriteAllText(oldest, "oldest");
        File.WriteAllText(middle, "middle");
        File.WriteAllText(newest, "newest");
        File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddMinutes(-3));
        File.SetLastWriteTimeUtc(middle, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(newest, DateTime.UtcNow.AddMinutes(-1));

        DiagnosticFileLog.PruneDirectory(directory.Path, retainedFileCount: 2, maximumAge: TimeSpan.FromDays(1));

        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void RotationEnforcesBackupQuotaAndPreservesOtherActiveLogsAndForeignFiles()
    {
        using TemporaryDirectory directory = new();
        string foreign = Path.Combine(directory.Path, "notes.log.1");
        File.WriteAllText(foreign, new string('n', 500));
        string old = Path.Combine(directory.Path, "ducom-20260101-123000-1.log.3");
        File.WriteAllText(old, new string('o', 500));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        using DiagnosticFileLog other = new(directory.Path, "ducom-20260101-123000-2.log", maximumFileBytes: 10000, folderQuotaBytes: 0);
        other.Information(new string('a', 500));
        using DiagnosticFileLog log = new(directory.Path, "ducom.log", maximumFileBytes: 64, retainedFileCount: 3, folderQuotaBytes: 2000);
        Assert.True(File.Exists(old)); // Below startup quota; cleanup must happen on actual rotation.
        log.Information(new string('x', 2000));
        log.Information("second");
        log.Information(new string('y', 2000));
        log.Information("third");

        Assert.False(File.Exists(old));
        Assert.False(File.Exists(log.FilePath + ".2"));
        Assert.True(File.Exists(log.FilePath + ".1")); // Oversized latest complete backup is a soft-quota exception.
        Assert.Contains("third", ReadShared(log.FilePath));
        Assert.Contains(new string('a', 500), ReadShared(other.FilePath));
        Assert.True(File.Exists(foreign));
        other.Information("still active");
        Assert.Contains("still active", ReadShared(other.FilePath));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DuCom.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static string ReadShared(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
