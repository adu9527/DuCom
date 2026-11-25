using DuCom.Core.Diagnostics;
using DuCom.Core.Logging;
using DuCom.Core.Parsing;
using DuCom.Core.Pipeline;
using DuCom.Core.Storage;

namespace DuCom.Core.Sessions;

public sealed class ReceiveSessionSink(
    SessionLogWriter logWriter,
    BudgetedLineStore lineStore,
    LoadMetrics metrics,
    SessionTapHub? displayTaps = null,
    SessionRawTapHub? rawTaps = null) : IReceiveBlockSink, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _formatterLock = new(1, 1);
    private readonly AnsiTextSanitizer _logSanitizer = new();
    private StatefulReceiveFormatter? _formatter;
    private ReceiveFormattingProfile? _activeProfile;
    private FormattedLine? _pendingLine;
    private long? _softWrappedLogicalId;
    private bool _logHasOpenLine;
    private bool _logStrLineWasInterrupted;

    public FormattedLine? PendingLine
    {
        get
        {
            lock (_gate)
            {
                return _pendingLine;
            }
        }
    }

    public async ValueTask ProcessAsync(ReceiveBlock block, CancellationToken cancellationToken)
    {
        rawTaps?.PublishReceive(block.Memory, block.ReceivedAtUtc);
        await _formatterLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SwitchProfileAsync(block.FormattingProfile, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<FormattedLine> lines = _formatter!.Append(block.Memory.Span, block.ReceivedAtUtc);
            block.DiagnosticFormattedLines = lines.Count;
            await CommitAsync(lines, commitUnterminated: false, cancellationToken).ConfigureAwait(false);
            displayTaps?.PublishReceive(block.Memory.Span, block.ReceivedAtUtc, block.FormattingProfile);
            metrics.AddFormattedLogBlock();
        }
        finally
        {
            _formatterLock.Release();
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _formatterLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_formatter is not null)
            {
                await CommitAsync(_formatter.Flush(), commitUnterminated: true, cancellationToken).ConfigureAwait(false);
                _softWrappedLogicalId = null;
            }
        }
        finally
        {
            _formatterLock.Release();
        }
    }

    internal async Task<bool> RecordTransmitAsync(string text, DateTimeOffset sentAtUtc)
    {
        // Serialize the TX record with RX formatting, without flushing the STR decoder.
        await _formatterLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string separator = _logHasOpenLine ? "\r\n" : string.Empty;
            if (!await logWriter.WriteAsync(new FormattedLogRecord(separator + text + "\r\n")).ConfigureAwait(false))
            {
                return false;
            }

            if (_formatter?.TryFinishHexLine(out _) is true)
            {
                if (_softWrappedLogicalId is { } id)
                {
                    lineStore.CompleteContinuation(id);
                }
                _softWrappedLogicalId = null;
            }
            else if (_activeProfile?.DisplayMode == ReceiveDisplayMode.Str && _softWrappedLogicalId is { } strId)
            {
                lineStore.CompleteContinuation(strId);
            }

            _logStrLineWasInterrupted |= _logHasOpenLine && _activeProfile?.DisplayMode == ReceiveDisplayMode.Str;
            _logHasOpenLine = false;
            lineStore.Append(LineDirection.Tx, sentAtUtc, text, isTerminated: true);
            displayTaps?.PublishTransmit(text, sentAtUtc);
            metrics.AddLineRecords(1);
            return true;
        }
        finally
        {
            _formatterLock.Release();
        }
    }

    private async Task SwitchProfileAsync(ReceiveFormattingProfile profile, CancellationToken cancellationToken)
    {
        if (_activeProfile is { } active && active with { ReplyBoundarySequence = profile.ReplyBoundarySequence } == profile)
        {
            if (active.ReplyBoundarySequence != profile.ReplyBoundarySequence) _formatter!.RequestLineBreak();
            _activeProfile = profile;
            return;
        }

        if (_formatter is not null)
        {
            await CommitAsync(_formatter.Flush(), commitUnterminated: true, cancellationToken).ConfigureAwait(false);
            _softWrappedLogicalId = null;
            _logStrLineWasInterrupted = false;
        }

        _formatter = profile.CreateFormatter();
        _activeProfile = profile;
    }

    public ValueTask DisposeAsync()
    {
        _formatterLock.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task CommitAsync(
        IReadOnlyList<FormattedLine> lines,
        bool commitUnterminated,
        CancellationToken cancellationToken)
    {
        List<FormattedLogRecord>? logRecords = null;
        foreach (FormattedLine line in lines)
        {
            if (line.IsTerminated || line.IsSoftWrapped || commitUnterminated)
            {
                if (!line.CompletesDisplayLine)
                {
                    if (_softWrappedLogicalId is { } id && line.IsTerminated && line.Text.Length == 0)
                    {
                        lineStore.CompleteContinuation(id);
                    }
                    else
                    {
                        _softWrappedLogicalId = lineStore.AppendReceiveSegment(
                            _softWrappedLogicalId, line.ReceivedAtUtc, line.Text, line.IsTerminated);
                    }
                }

                metrics.AddLineRecords(1);
                string sanitizedText = _logSanitizer.Sanitize(line.Text);
                // The separator before TX already ended this RX row. If only its CR/LF
                // arrives afterward, don't turn it into a blank row below the TX record.
                string logText = line.IsTerminated && !(_logStrLineWasInterrupted && sanitizedText.Length == 0)
                    ? sanitizedText + "\r\n"
                    : sanitizedText;
                if (line.IsTerminated || sanitizedText.Length > 0)
                {
                    _logStrLineWasInterrupted = false;
                }
                if (logText.Length > 0)
                {
                    _logHasOpenLine = !line.IsTerminated;
                }
                (logRecords ??= new List<FormattedLogRecord>(lines.Count)).Add(new FormattedLogRecord(logText));

                lock (_gate)
                {
                    _pendingLine = null;
                }

                if (line.IsTerminated || line.EndsDisplayLine || commitUnterminated && !line.IsSoftWrapped)
                {
                    _softWrappedLogicalId = null;
                }
            }
            else
            {
                lock (_gate)
                {
                    _pendingLine = line;
                }
            }
        }

        if (logRecords is not null &&
            !await logWriter.WriteBatchAsync(logRecords, cancellationToken).ConfigureAwait(false))
        {
            throw new IOException("Formatted log writer rejected accepted receive lines.");
        }
    }
}
