using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using DuCom.Core.Diagnostics;
using DuCom.Core.Logging;
using DuCom.Core.Parsing;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Core.Sessions;
using DuCom.Core.Storage;

namespace DuCom.Core.Tests.Sessions;

public sealed class SerialSessionTests
{
    [Fact]
    public async Task ReceiveReachesLogAndLineStore()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM3");
        await using SerialSession session = CreateSession(transport, directory.Path);
        Assert.Equal(PortCommandResult.Succeeded, await session.OpenAsync());

        transport.Receive("hello\r\n"u8.ToArray());
        await WaitUntilAsync(() => session.Snapshot().Metrics.AcceptedBlocks == 1);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        SerialSessionSnapshot snapshot = session.Snapshot();
        StoredLine line = Assert.Single(snapshot.Lines.Lines);
        Assert.Equal(LineDirection.Rx, line.Direction);
        Assert.Equal("hello", line.Text);
        Assert.Equal("hello\r\n\r\n", ReadLogs(directory.Path));
        Assert.True(snapshot.Metrics.IsLogFormattingCoverageComplete);
        Assert.Null(snapshot.Fault);
    }

    [Fact]
    public async Task CloseFlushesUnterminatedReceiveLine()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM4");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        transport.Receive("partial"u8.ToArray());
        await WaitUntilAsync(() => session.Snapshot().Metrics.WrittenLogRecords == 1);
        Assert.Equal("partial", Assert.Single(session.Snapshot().Lines.Lines).Text);
        await WaitUntilAsync(() => ReadLogsShared(directory.Path) == "partial");
        Assert.Equal("partial", ReadLogsShared(directory.Path));
        await session.CloseAsync();

        StoredLine line = Assert.Single(session.Snapshot().Lines.Lines);
        Assert.Equal("partial", line.Text);
        Assert.False(line.IsTerminated);
        Assert.Equal("partial\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task LongUnterminatedReceiveIsBoundedForDisplayWithoutBreakingTheLogLine()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-LONG");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();
        string payload = new('x', 10_000);

        transport.Receive(Encoding.UTF8.GetBytes(payload));
        await WaitUntilAsync(() => session.Snapshot().Metrics.AcceptedBlocks == 1);
        await session.CloseAsync();

        SerialSessionSnapshot snapshot = session.Snapshot();
        Assert.True(snapshot.Lines.Lines.Count >= 3);
        Assert.True(snapshot.Lines.Lines.Select(line => line.LogicalId).Distinct().Count() >= 3);
        Assert.All(snapshot.Lines.Lines.GroupBy(line => line.LogicalId), group =>
            Assert.InRange(group.Sum(line => line.Text.Length), 1, 4_096));
        Assert.Equal(payload, string.Concat(snapshot.Lines.Lines.Select(line => line.Text)));
        Assert.Equal(payload + "\r\n", ReadLogs(directory.Path));
        Assert.True(snapshot.Metrics.IsLogFormattingCoverageComplete);
    }

    [Fact]
    public async Task LongStrLineKeepsOneTimestampAndStripsAnsiAcrossDisplayBoundaries()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-ANSI-LONG");
        await using SerialSession session = CreateSession(transport, directory.Path, timestampEnabled: true);
        await session.OpenAsync();
        string first = new('a', 496); // With the default 15-character timestamp, ESC is character 512.
        string middle = new('b', 3_579); // The next ESC is character 4096 including the timestamp.
        string last = new('c', 150);
        string payload = $"{first}\u001B[31m{middle}\u001B[m{last}\r\n";

        transport.Receive(Encoding.UTF8.GetBytes(payload));
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        IReadOnlyList<StoredLine> display = session.Snapshot().Lines.Lines;
        string prefix = $"[{display[0].TimestampUtc.ToLocalTime():HH:mm:ss.fff}] ";
        Assert.Equal(prefix + payload[..^2], string.Concat(display.Select(line => line.Text)));
        Assert.Equal(prefix + first + middle + last + "\r\n\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task StrNewlineAtDisplayBoundaryDoesNotCreateAnEmptyDisplayRow()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-DISPLAY-EDGE");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();
        string payload = new('a', 4_096);

        transport.Receive(Encoding.UTF8.GetBytes(payload));
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);
        transport.Receive("\r\n\r\nnext\r\n"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 2);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        Assert.Equal([payload, string.Empty, "next"], session.Snapshot().Lines.Lines.GroupBy(line => line.LogicalId)
            .Select(group => string.Concat(group.Select(line => line.Text))));
        Assert.Equal(payload + "\r\n\r\nnext\r\n\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task HexLogsSixteenBytesPerRowAndFlushesPartialRow()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-HEX-ROWS");
        await using SerialSession session = CreateSession(transport, directory.Path, ReceiveDisplayMode.Hex);
        await session.OpenAsync();
        byte[] payload = [.. Enumerable.Range(0, 34).Select(value => (byte)value)];
        int blocks = 0;
        foreach (byte[] chunk in payload.Chunk(7))
        {
            transport.Receive(chunk);
            blocks++;
            await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == blocks);
        }
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        string[] expected =
        [
            "00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F",
            "10 11 12 13 14 15 16 17 18 19 1A 1B 1C 1D 1E 1F",
            "20 21",
        ];
        Assert.Equal(expected, session.Snapshot().Lines.Lines.GroupBy(line => line.LogicalId)
            .Select(group => string.Concat(group.Select(line => line.Text))));
        Assert.Equal(string.Join("\r\n", expected) + "\r\n\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task SustainedHexReceiveEvictsOldRowsWithoutLosingNewDisplayOrLogData()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-HEX-BUDGET");
        await using SerialSession session = CreateSession(transport, directory.Path, ReceiveDisplayMode.Hex, lineBudgetBytes: 100);
        await session.OpenAsync();
        byte[] payload = [.. Enumerable.Range(0, 160).Select(value => (byte)value)];
        transport.Receive(payload);
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);

        LineStoreSnapshot full = session.Snapshot().Lines;
        Assert.Equal(8, full.EvictedLineCount);
        Assert.Equal(2, full.Lines.Count);
        StoredLine last = full.Lines[^1];
        transport.Receive([0xFE, 0xFF]);
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 2);
        Assert.Equal("FE FF", Assert.Single(session.GetLinesAfter(new LineCursor(last.LogicalId, last.SegmentIndex)).Lines).Text);
        Assert.Null(session.Status().Fault);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        string log = ReadLogs(directory.Path);
        string[] rows = log.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(11, rows.Length);
        Assert.Equal(Convert.ToHexString(payload) + "FEFF", string.Concat(rows).Replace(" ", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ReceiveDisplayMode.Hex, "03 04", "01 02 03 04\r\n\r\n")]
    [InlineData(ReceiveDisplayMode.Str, "cd", "abcd\r\n")]
    public async Task ClearDisplayDuringAnOpenLineDoesNotLoseItsNextReceiveSegment(
        ReceiveDisplayMode mode, string expectedDisplay, string expectedLog)
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-CLEAR-TAIL");
        await using SerialSession session = CreateSession(transport, directory.Path, mode);
        await session.OpenAsync();

        transport.Receive(mode == ReceiveDisplayMode.Hex ? [1, 2] : "ab"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);
        StoredLine previous = Assert.Single(session.Snapshot().Lines.Lines);
        session.ClearDisplay();
        Assert.Empty(session.Snapshot().Lines.Lines);

        transport.Receive(mode == ReceiveDisplayMode.Hex ? [3, 4] : "cd"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 2);
        StoredLine next = Assert.Single(session.GetLinesAfter(new LineCursor(previous.LogicalId, previous.SegmentIndex)).Lines);
        Assert.Equal(expectedDisplay, next.Text.TrimStart());
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());
        Assert.Equal(expectedLog, ReadLogs(directory.Path));
    }

    [Theory]
    [InlineData(ReceiveDisplayMode.Hex, "03 04", "01 02\r\nTX > ping\r\n03 04\r\n\r\n")]
    [InlineData(ReceiveDisplayMode.Str, "cd", "ab\r\nTX > ping\r\ncd\r\n")]
    public async Task ReceiveAfterTransmitIsVisibleAfterTheTransmitCursor(
        ReceiveDisplayMode mode, string expectedDisplay, string expectedLog)
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-TX-CURSOR");
        await using SerialSession session = CreateSession(transport, directory.Path, mode);
        await session.OpenAsync();
        transport.Receive(mode == ReceiveDisplayMode.Hex ? [1, 2] : "ab"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);
        await session.SendAsync(SendMode.Str, "ping", NewlinePolicy.None);
        StoredLine tx = session.Snapshot().Lines.Lines[^1];
        Assert.Equal(LineDirection.Tx, tx.Direction);

        transport.Receive(mode == ReceiveDisplayMode.Hex ? [3, 4] : "cd"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 2);
        StoredLine next = Assert.Single(session.GetLinesAfter(new LineCursor(tx.LogicalId, tx.SegmentIndex)).Lines);
        Assert.Equal(LineDirection.Rx, next.Direction);
        Assert.Equal(expectedDisplay, next.Text);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());
        Assert.Equal(expectedLog, ReadLogs(directory.Path));
    }

    [Fact]
    public async Task StrTransmitSeparatesAnOpenRxLineWithoutDuplicatingItsLaterTerminator()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-TX-STR-CRLF");
        await using SerialSession session = CreateSession(transport, directory.Path);
        List<string> displayed = [];
        session.DisplayTaps.Register(new SessionDisplayTap
        {
            Id = "tx-str",
            FormatSelector = () => SessionTapDisplayFormat.Str,
            Publish = displayed.Add,
        });
        await session.OpenAsync();
        transport.Receive("first\r"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 1);
        await session.SendAsync(SendMode.Str, "ping", NewlinePolicy.None);
        transport.Receive("\nnext\n"u8.ToArray());
        await WaitUntilAsync(() => session.Status().Metrics.FormattedLogBlocks == 2);
        Assert.Equal(PortCommandResult.Succeeded, await session.CloseAsync());

        Assert.Equal("first\r\nTX > ping\r\nnext", string.Concat(displayed));
        Assert.Equal("first\r\nTX > ping\r\nnext\r\n\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task ReceiveLogStripsAnsiWhileDisplayRetainsOriginalText()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-ANSI");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        transport.Receive("[DTIOT][\u001B[1;31mERR\u001B[m] failed\r\n"u8.ToArray());
        await WaitUntilAsync(() => session.Snapshot().Metrics.AcceptedBlocks == 1);
        await session.CloseAsync();

        Assert.Contains("\u001B[1;31mERR\u001B[m", session.Snapshot().Lines.Lines.Single().Text, StringComparison.Ordinal);
        Assert.Contains("[DTIOT][ERR] failed", ReadLogs(directory.Path), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', ReadLogs(directory.Path));
    }

    [Fact]
    public async Task StringAndHexSendsWriteAndRecordTx()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM5");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        await session.SendAsync(SendMode.Str, "ping", NewlinePolicy.CrLf);
        await session.SendAsync(SendMode.Hex, "a0 0b", NewlinePolicy.None);
        await session.CloseAsync();

        Assert.Equal(["70696E670D0A", "A00B"], transport.Writes.Select(Convert.ToHexString));
        Assert.Equal(
            ["TX > ping", "TX > A0 0B"],
            session.Snapshot().Lines.Lines.Select(line => line.Text));
        Assert.Equal("TX > ping\r\nTX > A0 0B\r\n\r\n", ReadLogs(directory.Path));
    }

    [Theory]
    [InlineData(SendMode.Str, "ping", true, "TX > ping", "70696E67")]
    [InlineData(SendMode.Hex, "a0 0b", false, "A0 0B", "A00B")]
    public async Task TxUsesTheSameConfiguredTimestampForDisplayLogAndTaps(
        SendMode mode, string input, bool sendPrefixEnabled, string displayText, string writtenHex)
    {
        const string format = "yyyy/MM/dd HH:mm:ss.fff";
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-TX-TIME");
        await using SerialSession session = CreateSession(transport, directory.Path, timestampEnabled: true,
            timestampFormat: format, sendPrefixEnabled: sendPrefixEnabled);
        await using RawTrafficSubscription rawTap = session.RawTaps.Subscribe(new RawTrafficSubscriptionOptions { Id = "tx-raw" });
        List<(string Text, DateTimeOffset Time)> displayed = [];
        session.DisplayTaps.Register(new SessionDisplayTap
        {
            Id = "tx-display",
            FormatSelector = () => SessionTapDisplayFormat.Str,
            Publish = _ => Assert.Fail("timestamp-aware callback should be preferred"),
            PublishTimestamped = (text, time) => displayed.Add((text, time)),
        });
        await session.OpenAsync();

        await session.SendAsync(mode, input, NewlinePolicy.None);
        StoredLine tx = Assert.Single(session.Snapshot().Lines.Lines);
        RawTrafficRecord raw = Assert.Single(rawTap.Snapshot().Records);
        string timestamp = tx.TimestampUtc.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
        string expected = $"[{timestamp}] {displayText}";
        Assert.Equal(writtenHex, Convert.ToHexString(Assert.Single(transport.Writes)));
        Assert.Equal(expected, tx.Text);
        Assert.Equal(tx.TimestampUtc, raw.TimestampUtc);
        Assert.Equal((expected + "\r\n", tx.TimestampUtc), Assert.Single(displayed));

        await session.CloseAsync();
        Assert.Equal(expected + "\r\n\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task FailedTransportWriteDoesNotRecordTx()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM6") { WriteException = new IOException("write failed") };
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        await Assert.ThrowsAsync<IOException>(async () =>
            await session.SendAsync(SendMode.Str, "lost", NewlinePolicy.None));
        await session.CloseAsync();

        Assert.Empty(session.Snapshot().Lines.Lines);
        Assert.Equal("\r\n", ReadLogs(directory.Path));
    }

    [Fact]
    public async Task SessionsKeepTransportLinesAndLogsIsolated()
    {
        using TemporaryDirectory firstDirectory = new();
        using TemporaryDirectory secondDirectory = new();
        FakeSerialTransport firstTransport = new("COM7");
        FakeSerialTransport secondTransport = new("COM8");
        await using SerialSession first = CreateSession(firstTransport, firstDirectory.Path);
        await using SerialSession second = CreateSession(secondTransport, secondDirectory.Path);
        await first.OpenAsync();
        await second.OpenAsync();

        firstTransport.Receive("first\n"u8.ToArray());
        secondTransport.Receive("second\n"u8.ToArray());
        await WaitUntilAsync(() => first.Snapshot().Metrics.AcceptedBlocks == 1);
        await WaitUntilAsync(() => second.Snapshot().Metrics.AcceptedBlocks == 1);
        await first.CloseAsync();
        await second.CloseAsync();

        Assert.Equal("first", Assert.Single(first.Snapshot().Lines.Lines).Text);
        Assert.Equal("second", Assert.Single(second.Snapshot().Lines.Lines).Text);
        Assert.Equal("first\r\n\r\n", ReadLogs(firstDirectory.Path));
        Assert.Equal("second\r\n\r\n", ReadLogs(secondDirectory.Path));
    }

    [Fact]
    public async Task LogStartFailureIsAnExplicitSessionFault()
    {
        using TemporaryDirectory directory = new();
        string filePath = Path.Combine(directory.Path, "not-a-directory");
        await File.WriteAllTextAsync(filePath, "x");
        FakeSerialTransport transport = new("COM9");
        await using SerialSession session = CreateSession(transport, filePath);

        Assert.Equal(PortCommandResult.Faulted, await session.OpenAsync());

        SerialSessionSnapshot snapshot = session.Snapshot();
        Assert.Equal(PortLifecycleState.Closed, snapshot.State.State);
        Assert.NotNull(snapshot.Fault);
        Assert.Equal("SessionLogWriter", snapshot.Fault.Source);
        Assert.Contains("not-a-directory", snapshot.Fault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, transport.OpenCount);
    }

    [Fact]
    public async Task TransportOpenFailureRollsBackPipelineAndLogWriter()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM11") { OpenException = new IOException("open failed") };
        await using SerialSession session = CreateSession(transport, directory.Path);

        Assert.Equal(PortCommandResult.Faulted, await session.OpenAsync());

        SerialSessionSnapshot snapshot = session.Snapshot();
        Assert.Equal(PortLifecycleState.Closed, snapshot.State.State);
        Assert.Contains("open failed", snapshot.Fault?.Message);
        Assert.Equal(1, transport.OpenCount);
        Assert.Empty(Directory.GetFiles(directory.Path, "*.txt"));
    }

    [Fact]
    public async Task RuntimeLogFailureIsVisibleInSessionSnapshot()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM12");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();
        Directory.Delete(directory.Path, true);

        transport.Receive("cannot-log\n"u8.ToArray());
        await WaitUntilAsync(() => session.Snapshot().Fault is not null);
        await session.CloseAsync();

        SerialSessionSnapshot snapshot = session.Snapshot();
        Assert.Equal("SessionLogWriter", snapshot.Fault?.Source);
        Assert.True(snapshot.Metrics.Faults > 0);
    }

    [Fact]
    public async Task DisposeIsIdempotent()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM10");
        SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(1, transport.DisposeCount);
        Assert.Equal(1, transport.CloseCount);
    }

    [Fact]
    public async Task ApplySettingsAsync_UpdatesOpenTransportWithoutClosingSession()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM13");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();
        SerialPortSettings updated = transport.Settings with { BaudRate = 3_000_000, DataBits = 7 };

        await session.ApplySettingsAsync(updated);

        Assert.Equal(updated, transport.Settings);
        Assert.Equal(0, transport.CloseCount);
        Assert.Equal(PortLifecycleState.Open, session.Status().State.State);
    }

    [Fact]
    public async Task ApplySettingsEncodingChangeKeepsQueuedBlocksOnCapturedEncoding()
    {
        using TemporaryDirectory directory = new();
        FakeSerialTransport transport = new("COM-PROFILE");
        await using SerialSession session = CreateSession(transport, directory.Path);
        await session.OpenAsync();

        transport.Receive([0xC3]);
        await WaitUntilAsync(() => session.Snapshot().Metrics.AcceptedBlocks == 1);
        await session.ApplySettingsAsync(session.Settings with { EncodingName = Encoding.Latin1.WebName });
        transport.Receive([0xE9, (byte)'\n']);
        await WaitUntilAsync(() => session.Snapshot().Metrics.AcceptedBlocks == 2);
        await session.CloseAsync();

        Assert.Equal("\uFFFDé\r\n\r\n", ReadLogs(directory.Path));
        Assert.Equal(2, session.Snapshot().Metrics.FormattedLogBlocks);
    }

    [Fact]
    public async Task TrafficTotalsKeepRawBytesAcrossSessionsAndExcludeFailedWrites()
    {
        using TemporaryDirectory directory = new();
        SerialTrafficCounters traffic = new();
        FakeSerialTransport firstTransport = new("COM5");
        FakeSerialTransport secondTransport = new("COM6") { WriteException = new IOException("write failed") };
        await using SerialSession first = CreateSession(firstTransport, directory.Path, traffic: traffic, loggingEnabled: false);
        await using SerialSession second = CreateSession(secondTransport, directory.Path, traffic: traffic);
        await first.OpenAsync();
        await second.OpenAsync();
        firstTransport.Receive([0x00, 0xFF, 0x0A]);
        secondTransport.Receive([0x01, 0x02]);
        await first.SendAsync(SendMode.Str, "é", NewlinePolicy.CrLf);
        await first.SendAsync(SendMode.Hex, "01 02", NewlinePolicy.None);
        await Assert.ThrowsAsync<IOException>(async () => await second.SendAsync(SendMode.Str, "lost", NewlinePolicy.None));
        await first.CloseAsync();
        await second.CloseAsync();

        Assert.Equal((6L, 5L), traffic.Snapshot());
    }

    private static SerialSession CreateSession(FakeSerialTransport transport, string logDirectory,
        ReceiveDisplayMode mode = ReceiveDisplayMode.Str, bool timestampEnabled = false,
        string timestampFormat = "HH:mm:ss.fff", bool sendPrefixEnabled = true, int lineBudgetBytes = 1024 * 1024,
        SerialTrafficCounters? traffic = null, bool loggingEnabled = true)
    {
        SerialPortSettings settings = SerialPortSettings.Default(transport.Settings.PortName);
        return new SerialSession(
            transport,
            settings,
            mode,
            timestampEnabled,
            new SessionLogWriterOptions(logDirectory, settings.PortName, Enabled: loggingEnabled),
            lineBudgetBytes,
            sendPrefixEnabled: sendPrefixEnabled,
            timestampFormat: timestampFormat,
            traffic: traffic);
    }

    private static string ReadLogs(string directory) => string.Concat(
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.txt").Order().Select(File.ReadAllText)
            : []);

    private static string ReadLogsShared(string directory) => string.Concat(
        Directory.GetFiles(directory, "*.txt").Order().Select(path =>
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class FakeSerialTransport(string portName) : ISerialTransport, ISerialSettingsTransport
    {
        private readonly ConcurrentQueue<byte[]> _received = new();

        public event EventHandler? DataAvailable;

        public event EventHandler<TransportDisconnectedEventArgs>? Disconnected
        {
            add { }
            remove { }
        }

        public SerialPortSettings Settings { get; private set; } = SerialPortSettings.Default(portName);

        public int BytesAvailable => _received.TryPeek(out byte[]? payload) ? payload.Length : 0;

        public List<byte[]> Writes { get; } = [];

        public Exception? WriteException { get; init; }

        public Exception? OpenException { get; init; }

        public int OpenCount { get; private set; }

        public int CloseCount { get; private set; }

        public int DisposeCount { get; private set; }

        public ValueTask OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            if (OpenException is not null)
            {
                throw OpenException;
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask CloseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CloseCount++;
            return ValueTask.CompletedTask;
        }

        public int Read(Span<byte> destination)
        {
            Assert.True(_received.TryDequeue(out byte[]? payload));
            payload.CopyTo(destination);
            return payload.Length;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriteException is not null)
            {
                throw WriteException;
            }

            Writes.Add(data.ToArray());
            return ValueTask.CompletedTask;
        }

        public void ApplySettings(SerialPortSettings settings)
        {
            if (!string.Equals(settings.PortName, Settings.PortName, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Port name cannot change.");
            }

            Settings = settings;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }

        public void Receive(byte[] payload)
        {
            _received.Enqueue(payload);
            DataAvailable?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DuCom.SessionTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
