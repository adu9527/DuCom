using System.Security.Cryptography;
using System.Text.Json;
using DuCom.Automation;

namespace DuCom.ViewModels;

/// <summary>
/// Hard limits and exact UTF-8 accounting for the offline log page candidate.
/// These numbers are candidate policy, not a production protocol guarantee.
/// </summary>
internal static class LogPageBudget
{
    internal const int MaximumResponseBytes = 32 * 1024;
    internal const int MaximumPageSegments = 100;
    internal const int MaximumSnapshotSegments = 256;
    internal const int MaximumSegmentCharacters = 16 * 1024;
    internal const int MaximumSnapshotCharacters = 256 * 1024;
    internal const int CursorTokenLength = 25;
    internal const int CursorTableCapacity = 1_024;

    private static readonly JsonSerializerOptions JsonOptions = JsonSerializerOptions.Web;

    internal static int MeasureJsonString(string text) =>
        JsonSerializer.SerializeToUtf8Bytes(text, JsonOptions).Length;

    /// <summary>
    /// Measures the complete Reply envelope with an empty line array. The final page size is
    /// this value plus each JSON string literal plus one comma between adjacent strings.
    /// </summary>
    internal static int MeasureEnvelope(Request request, int count, bool truncated, int cursorLength)
    {
        string? cursor = cursorLength == 0 ? null : new string('x', cursorLength);
        Reply reply = Reply.Ok(request, new
        {
            lines = Array.Empty<string>(),
            count,
            truncated,
            nextCursor = cursor,
        });
        return JsonSerializer.SerializeToUtf8Bytes(reply, JsonOptions).Length;
    }

    internal static int MeasurePage(int envelopeBytes, int segmentBytes, int segmentCount) =>
        envelopeBytes + segmentBytes + Math.Max(0, segmentCount - 1);

    // Base uses count=1 and truncated=true. JSON false takes one extra byte.
    internal static int AdjustEnvelope(int baseline, int count, bool truncated) =>
        baseline + (count >= 100 ? 2 : count >= 10 ? 1 : 0) + (truncated ? 0 : 1);

    internal static bool IsValidOpaqueId(string? value)
    {
        if (value is not { Length: >= 1 and <= 64 })
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryParseLimit(string? value, out int limit)
    {
        limit = 0;
        if (value is not { Length: >= 1 and <= 3 } || value[0] == '0')
        {
            return false;
        }

        int parsed = 0;
        foreach (char character in value)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }

            parsed = (parsed * 10) + (character - '0');
        }

        if (parsed is < 1 or > MaximumPageSegments)
        {
            return false;
        }

        limit = parsed;
        return true;
    }

    /// <summary>
    /// Rejects unpaired UTF-16 surrogates before any JSON serializer can replace or escape
    /// them. Complete surrogate pairs are valid and are never split by this candidate.
    /// </summary>
    internal static bool IsValidUtf16(string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                {
                    return false;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Per-grant bounded cursor lookup. A cursor is not an authorization credential.
/// </summary>
internal sealed class LogPageCursorTable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Binding> _bindings = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private static string NewToken() => "c" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));

    internal string Issue(string handle, long generation, long position)
    {
        lock (_gate)
        {
            string token = NewToken();
            _bindings[token] = new Binding(handle, generation, position);
            _order.Enqueue(token);
            while (_order.Count > LogPageBudget.CursorTableCapacity)
            {
                _bindings.Remove(_order.Dequeue());
            }

            return token;
        }
    }

    internal bool TryResolve(string token, out Binding binding)
    {
        lock (_gate)
        {
            return _bindings.TryGetValue(token, out binding);
        }
    }

    internal void Reset()
    {
        lock (_gate)
        {
            _bindings.Clear();
            _order.Clear();
        }
    }

    internal readonly record struct Binding(string Handle, long Generation, long Position);
}
