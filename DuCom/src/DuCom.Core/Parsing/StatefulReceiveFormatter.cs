using System.Buffers;
using System.Text;

namespace DuCom.Core.Parsing;

public sealed class StatefulReceiveFormatter
{
    private const int HexBytesPerLine = 16;
    private const string HexDigits = "0123456789ABCDEF";
    internal const int MaximumDisplayLineCharacters = 4_096;
    private readonly Encoding _encoding;
    private readonly Decoder _decoder;
    private readonly ReceiveDisplayMode _mode;
    private readonly bool _timestampEnabled;
    private readonly string _timestampFormat;
    private readonly int _maximumLineCharacters;
    private readonly bool _escapeNullBytes;
    private readonly ReceiveNewlinePolicy _newlinePolicy;
    private readonly TimeSpan? _unterminatedLineIdleTimeout;
    private readonly StringBuilder _line = new();
    private DateTimeOffset? _lineReceivedAtUtc;
    private DateTimeOffset? _pendingInputReceivedAtUtc;
    private DateTimeOffset? _lastInputReceivedAtUtc;
    private bool _pendingCr;
    private int _hexValuesInLine;
    private int _lineCharacters;
    private bool _lineBreakRequested;
    private bool _atDisplayLineEnd;

    internal bool HasOpenLine => _lineReceivedAtUtc.HasValue;

    public void RequestLineBreak() => _lineBreakRequested = true;

    internal bool TryFinishHexLine(out FormattedLine line)
    {
        if (_hexValuesInLine > 0)
        {
            line = CompleteLine();
            return true;
        }

        line = default;
        return false;
    }

    public StatefulReceiveFormatter(
        Encoding encoding,
        ReceiveDisplayMode mode,
        bool timestampEnabled,
        int maximumLineCharacters = 512,
        string malformedInputReplacement = "\uFFFD",
        bool escapeNullBytes = true,
        ReceiveNewlinePolicy newlinePolicy = ReceiveNewlinePolicy.NormalizeCrLfCrLf,
        string timestampFormat = "HH:mm:ss.fff",
        TimeSpan? unterminatedLineIdleTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Encoding replacementEncoding = (Encoding)encoding.Clone();
        ArgumentNullException.ThrowIfNull(malformedInputReplacement);
        replacementEncoding.DecoderFallback = new DecoderReplacementFallback(malformedInputReplacement);
        _encoding = replacementEncoding;
        _decoder = replacementEncoding.GetDecoder();
        _mode = mode;
        _timestampEnabled = timestampEnabled;
        ArgumentException.ThrowIfNullOrWhiteSpace(timestampFormat);
        _timestampFormat = timestampFormat;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumLineCharacters);
        _maximumLineCharacters = maximumLineCharacters;
        _escapeNullBytes = escapeNullBytes;
        if (!Enum.IsDefined(newlinePolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(newlinePolicy));
        }

        _newlinePolicy = newlinePolicy;
        if (unterminatedLineIdleTimeout is { } idleTimeout)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTimeout, TimeSpan.Zero);
        }

        _unterminatedLineIdleTimeout = unterminatedLineIdleTimeout;
    }

    public IReadOnlyList<FormattedLine> Append(
        ReadOnlySpan<byte> bytes,
        DateTimeOffset receivedAtUtc)
    {
        if (bytes.IsEmpty)
        {
            return [];
        }

        DateTimeOffset? previousInputReceivedAtUtc = _lastInputReceivedAtUtc;
        _lastInputReceivedAtUtc = receivedAtUtc;

        if (_mode == ReceiveDisplayMode.Hex)
        {
            return AppendHex(bytes, receivedAtUtc, previousInputReceivedAtUtc);
        }

        return AppendStr(bytes, receivedAtUtc, previousInputReceivedAtUtc);
    }

    public IReadOnlyList<FormattedLine> Flush()
    {
        if (_mode == ReceiveDisplayMode.Hex)
        {
            return TryFinishHexLine(out FormattedLine line) ? [line] : [];
        }

        List<FormattedLine> lines = [];
        char[] characters = ArrayPool<char>.Shared.Rent(_encoding.GetMaxCharCount(0));
        try
        {
            int characterCount = _decoder.GetChars([], characters, flush: true);
            if (characterCount > 0)
            {
                ProcessCharacters(
                    characters.AsSpan(0, characterCount),
                    _pendingInputReceivedAtUtc ?? _lineReceivedAtUtc ?? _lastInputReceivedAtUtc ?? DateTimeOffset.UtcNow,
                    lines);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(characters);
        }

        _decoder.Reset();
        _pendingInputReceivedAtUtc = null;

        if (_pendingCr)
        {
            _pendingCr = false;
            lines.Add(CompleteLine());
        }
        else if (_lineReceivedAtUtc.HasValue && _line.Length > 0)
        {
            lines.Add(CurrentLine(isTerminated: false));
            ResetLine();
        }
        else if (_lineReceivedAtUtc.HasValue)
        {
            ResetLine();
        }

        return lines;
    }

    private List<FormattedLine> AppendHex(
        ReadOnlySpan<byte> bytes,
        DateTimeOffset receivedAtUtc,
        DateTimeOffset? previousInputReceivedAtUtc)
    {
        List<FormattedLine> lines = [];
        if (_hexValuesInLine > 0 && (_lineBreakRequested ||
            _unterminatedLineIdleTimeout is { } timeout && previousInputReceivedAtUtc is { } previous && receivedAtUtc - previous >= timeout))
        {
            lines.Add(CompleteLine());
        }
        _lineBreakRequested = false;

        foreach (byte value in bytes)
        {
            if (_hexValuesInLine == 0)
            {
                EnsureLineStarted(receivedAtUtc);
            }
            else
            {
                if (_line.Length > 0 && _line.Length + 3 > _maximumLineCharacters)
                {
                    lines.Add(SoftWrapLine());
                }
                _line.Append(' ');
            }

            _line.Append(HexDigits[value >> 4]).Append(HexDigits[value & 0x0F]);
            if (++_hexValuesInLine == HexBytesPerLine)
            {
                lines.Add(CompleteLine());
            }
        }

        if (_line.Length > 0)
        {
            lines.Add(SoftWrapLine());
        }

        return lines;
    }

    private List<FormattedLine> AppendStr(
        ReadOnlySpan<byte> bytes,
        DateTimeOffset receivedAtUtc,
        DateTimeOffset? previousInputReceivedAtUtc)
    {
        List<FormattedLine> lines = [];
        if (_lineReceivedAtUtc.HasValue &&
            !_pendingCr &&
            _pendingInputReceivedAtUtc is null &&
            bytes[0] is not ((byte)'\r') and not ((byte)'\n') &&
            (_lineBreakRequested || _unterminatedLineIdleTimeout.HasValue &&
            previousInputReceivedAtUtc.HasValue &&
            receivedAtUtc - previousInputReceivedAtUtc.Value >= _unterminatedLineIdleTimeout.Value))
        {
            // Some devices emit records without CR/LF. A meaningful receive idle period is
            // their only record boundary; unlike splitting every read, this preserves
            // high-speed messages that the driver delivers in multiple adjacent blocks.
            lines.Add(CompleteLine());
        }
        if (_pendingInputReceivedAtUtc is null) _lineBreakRequested = false;

        _pendingInputReceivedAtUtc ??= receivedAtUtc;
        char[] characters = ArrayPool<char>.Shared.Rent(_encoding.GetMaxCharCount(bytes.Length));
        try
        {
            int characterCount = _decoder.GetChars(bytes, characters, flush: false);
            if (characterCount == 0)
            {
                return lines;
            }

            ProcessCharacters(characters.AsSpan(0, characterCount), _pendingInputReceivedAtUtc.Value, lines);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(characters);
        }
        _pendingInputReceivedAtUtc = null;

        if (_line.Length > 0)
        {
            lines.Add(SoftWrapLine());
        }

        return lines;
    }

    private void ProcessCharacters(
        ReadOnlySpan<char> characters,
        DateTimeOffset receivedAtUtc,
        List<FormattedLine> lines)
    {
        if (_newlinePolicy != ReceiveNewlinePolicy.NormalizeCrLfCrLf)
        {
            throw new InvalidOperationException("Unsupported receive newline policy.");
        }

        foreach (char character in characters)
        {
            if (_pendingCr)
            {
                _pendingCr = false;
                lines.Add(CompleteLine());
                if (character == '\n')
                {
                    continue;
                }
            }

            if (character == '\r')
            {
                EnsureLineStarted(receivedAtUtc);
                _pendingCr = true;
            }
            else if (character == '\n')
            {
                EnsureLineStarted(receivedAtUtc);
                lines.Add(CompleteLine());
            }
            else
            {
                EnsureLineStarted(receivedAtUtc);
                _atDisplayLineEnd = false;
                if (character == '\0' && _escapeNullBytes)
                {
                    _line.Append("\\0");
                    _lineCharacters += 2;
                }
                else
                {
                    _line.Append(character);
                    _lineCharacters++;
                }

                if (!char.IsHighSurrogate(character))
                {
                    if (_lineCharacters >= MaximumDisplayLineCharacters)
                    {
                        lines.Add(SoftWrapLine() with { EndsDisplayLine = true });
                        _lineCharacters = 0;
                        _atDisplayLineEnd = true;
                    }
                    else if (_line.Length >= _maximumLineCharacters)
                    {
                        lines.Add(SoftWrapLine());
                    }
                }
            }
        }
    }

    private void EnsureLineStarted(DateTimeOffset receivedAtUtc)
    {
        if (_lineReceivedAtUtc.HasValue)
        {
            return;
        }

        _lineReceivedAtUtc = receivedAtUtc;
        if (_timestampEnabled)
        {
            _line.Append(DisplayTimestamp.Format(receivedAtUtc, _timestampFormat));
            _lineCharacters = _line.Length;
        }
    }

    private FormattedLine CompleteLine()
    {
        FormattedLine line = CurrentLine(isTerminated: true) with { CompletesDisplayLine = _atDisplayLineEnd };
        ResetLine();
        return line;
    }

    private FormattedLine SoftWrapLine()
    {
        FormattedLine line = new(_line.ToString(), false, _lineReceivedAtUtc!.Value, IsSoftWrapped: true);
        _line.Clear();
        return line;
    }

    private FormattedLine CurrentLine(bool isTerminated) =>
        new(_line.ToString(), isTerminated, _lineReceivedAtUtc!.Value);

    private void ResetLine()
    {
        _line.Clear();
        _lineReceivedAtUtc = null;
        _lineCharacters = 0;
        _hexValuesInLine = 0;
        _atDisplayLineEnd = false;
    }
}
