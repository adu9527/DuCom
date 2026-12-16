using System.Text.Json;
using DuCom.Automation;

namespace DuCom.ViewModels;

internal enum LogPageGrantState
{
    Missing,
    Active,
    Revoked,
}

/// <summary>A single display segment. Segments are the page unit, not logical lines.</summary>
internal sealed record LogPageSegment(string Text, bool IsPublic);

/// <summary>
/// One bounded, injected view of a synthetic log. Sequence numbers are segment order, not
/// file offsets, logical line numbers or runtime identifiers.
/// </summary>
internal sealed record LogPageSnapshot(
    long Generation,
    long FirstSequence,
    IReadOnlyList<LogPageSegment> Segments, bool HasEarlier = false);

/// <summary>
/// Host-owned authorization and data boundary. The candidate never infers a target from the
/// active serial session, a COM name, a path or an internal runtime identifier.
/// </summary>
internal interface ILogPageSource
{
    bool IsEnabled { get; }

    LogPageGrantState CheckGrant(string handle);

    LogPageSnapshot ReadSnapshot(string handle);
}

/// <summary>
/// Page only through an explicitly granted source. No fallback to the active tab.
/// </summary>
internal static class LogPageCommands
{
    internal const string TailId = "log.tail";
    internal const string NextId = "log.next";
    internal const string TailUsage = "log tail <handle> <limit>";
    internal const string NextUsage = "log next <handle> <cursor> <limit>";

    private const string InvalidArgument = "INVALID_ARGUMENT";
    private const string PermissionDenied = "PERMISSION_DENIED";
    private const string AuthorizationRevoked = PermissionDenied;
    private const string CursorExpired = "CURSOR_EXPIRED";
    private const string SessionChanged = CursorExpired;
    private const string SnapshotTooLarge = "SNAPSHOT_TOO_LARGE";
    private const string LineTooLarge = "LINE_TOO_LARGE";
    private const string InvalidContent = "INVALID_CONTENT";

    internal static CommandSpec[] Create(ILogPageSource source, LogPageCursorTable cursors)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cursors);

        // No explicit host opt-in means the IDs are neither discoverable nor executable.
        if (!source.IsEnabled)
        {
            return [];
        }

        return
        [
            new(TailId, TailUsage, request => Tail(request, source, cursors), CommandAccess.ReadOnly),
            new(NextId, NextUsage, request => Next(request, source, cursors), CommandAccess.ReadOnly),
        ];
    }

    private static Reply Tail(Request request, ILogPageSource source, LogPageCursorTable cursors)
    {
        if (request.Arguments is not [string handle, string limitText] ||
            !LogPageBudget.IsValidOpaqueId(handle) ||
            !LogPageBudget.TryParseLimit(limitText, out int limit))
        {
            return Reply.Error(request, InvalidArgument);
        }

        if (!CheckGrant(request, source, handle, out Reply? denied))
        {
            return denied!;
        }

        LogPageSnapshot snapshot = ReadSnapshot(source, handle);
        if (!ValidateSnapshot(request, snapshot, out LogPageSnapshot validated, out Reply? failure))
        {
            return failure!;
        }

        snapshot = validated;

        if (snapshot.Segments.Count == 0)
        {
            return Page(request, [], truncated: false, nextCursor: null);
        }

        int includedBytes = 0;
        int includedCount = 0;
        int index = snapshot.Segments.Count - 1;
        int envelope = LogPageBudget.MeasureEnvelope(request, 1, true, LogPageBudget.CursorTokenLength);

        // Walk from the newest segment backwards. The newest segment is the first required
        // record for tail; if it cannot fit, fail instead of skipping it.
        for (; index >= 0 && includedCount < limit; index--)
        {
            LogPageSegment segment = snapshot.Segments[index];
            if (!segment.IsPublic)
            {
                return Reply.Error(request, PermissionDenied);
            }

            int segmentBytes = LogPageBudget.MeasureJsonString(segment.Text);
            int nextCount = includedCount + 1;
            int envelopeBytes = LogPageBudget.AdjustEnvelope(envelope, nextCount, index > 0 || snapshot.HasEarlier);
            if (LogPageBudget.MeasurePage(envelopeBytes, includedBytes + segmentBytes, nextCount) >
                LogPageBudget.MaximumResponseBytes)
            {
                if (includedCount == 0) return Reply.Error(request, LineTooLarge);
                break;
            }

            includedBytes += segmentBytes;
            includedCount = nextCount;
        }

        int start = index + 1;
        string[] lines = new string[includedCount];
        for (int offset = 0; offset < includedCount; offset++)
        {
            lines[offset] = snapshot.Segments[start + offset].Text;
        }

        string nextCursor = cursors.Issue(handle, snapshot.Generation, NextSequence(snapshot));
        return Page(request, lines, truncated: start > 0 || snapshot.HasEarlier, nextCursor);
    }

    private static Reply Next(Request request, ILogPageSource source, LogPageCursorTable cursors)
    {
        if (request.Arguments is not [string handle, string cursor, string limitText] ||
            !LogPageBudget.IsValidOpaqueId(handle) ||
            !LogPageBudget.IsValidOpaqueId(cursor) ||
            !LogPageBudget.TryParseLimit(limitText, out int limit))
        {
            return Reply.Error(request, InvalidArgument);
        }

        if (!CheckGrant(request, source, handle, out Reply? denied))
        {
            return denied!;
        }

        // Resolve the cursor before reading content so a token bound to another handle cannot
        // cause even a bounded snapshot copy for this handle.
        if (!cursors.TryResolve(cursor, out LogPageCursorTable.Binding binding) ||
            !string.Equals(binding.Handle, handle, StringComparison.Ordinal))
        {
            return Reply.Error(request, CursorExpired);
        }

        LogPageSnapshot snapshot = ReadSnapshot(source, handle);
        if (!ValidateSnapshot(request, snapshot, out LogPageSnapshot validated, out Reply? failure))
        {
            return failure!;
        }

        snapshot = validated;

        if (binding.Generation != snapshot.Generation)
        {
            return Reply.Error(request, SessionChanged);
        }

        long nextSequence = NextSequence(snapshot);
        if (binding.Position < snapshot.FirstSequence || binding.Position > nextSequence)
        {
            // A gap means the segment at the cursor position has already been evicted.
            return Reply.Error(request, CursorExpired);
        }

        int startIndex = (int)(binding.Position - snapshot.FirstSequence);
        int includedBytes = 0;
        int includedCount = 0;
        int index = startIndex;
        int envelope = LogPageBudget.MeasureEnvelope(request, 1, true, LogPageBudget.CursorTokenLength);

        // Return the earliest prefix after the cursor. The first required segment must fit;
        // it is never skipped to make a smaller page.
        for (; index < snapshot.Segments.Count && includedCount < limit; index++)
        {
            LogPageSegment segment = snapshot.Segments[index];
            if (!segment.IsPublic)
            {
                return Reply.Error(request, PermissionDenied);
            }

            int segmentBytes = LogPageBudget.MeasureJsonString(segment.Text);
            int nextCount = includedCount + 1;
            int envelopeBytes = LogPageBudget.AdjustEnvelope(envelope, nextCount, index + 1 < snapshot.Segments.Count);
            if (LogPageBudget.MeasurePage(envelopeBytes, includedBytes + segmentBytes, nextCount) >
                LogPageBudget.MaximumResponseBytes)
            {
                if (includedCount == 0)
                {
                    return Reply.Error(request, LineTooLarge);
                }

                break;
            }

            includedBytes += segmentBytes;
            includedCount = nextCount;
        }

        bool truncated = index < snapshot.Segments.Count;
        string nextCursor = includedCount == 0
            ? cursor
            : cursors.Issue(handle, snapshot.Generation, binding.Position + includedCount);

        string[] lines = new string[includedCount];
        for (int offset = 0; offset < includedCount; offset++)
        {
            lines[offset] = snapshot.Segments[startIndex + offset].Text;
        }

        return Page(request, lines, truncated, nextCursor);
    }

    private static bool CheckGrant(
        Request request,
        ILogPageSource source,
        string handle,
        out Reply? denied)
    {
        switch (source.CheckGrant(handle))
        {
            case LogPageGrantState.Active:
                denied = null;
                return true;
            case LogPageGrantState.Revoked:
                denied = Reply.Error(request, AuthorizationRevoked);
                return false;
            default:
                // Missing and unknown states are deliberately indistinguishable.
                denied = Reply.Error(request, PermissionDenied);
                return false;
        }
    }

    private static LogPageSnapshot ReadSnapshot(ILogPageSource source, string handle) =>
        source.ReadSnapshot(handle) ??
        throw new InvalidOperationException("The log page source returned no snapshot.");

    private static bool ValidateSnapshot(
        Request request,
        LogPageSnapshot snapshot,
        out LogPageSnapshot validated,
        out Reply? failure)
    {
        validated = snapshot;
        if (snapshot.Segments is null)
        {
            throw new InvalidOperationException("The log page snapshot has no segment list.");
        }

        if (snapshot.FirstSequence < 0 ||
            snapshot.FirstSequence > long.MaxValue - snapshot.Segments.Count)
        {
            throw new InvalidOperationException("The log page snapshot has an invalid sequence range.");
        }

        if (snapshot.Segments.Count > LogPageBudget.MaximumSnapshotSegments)
        {
            failure = Reply.Error(request, SnapshotTooLarge);
            return false;
        }

        LogPageSegment[] segments = new LogPageSegment[snapshot.Segments.Count];
        long totalCharacters = 0;
        for (int index = 0; index < segments.Length; index++)
        {
            LogPageSegment segment = snapshot.Segments[index];
            if (segment is null || segment.Text is null)
            {
                throw new InvalidOperationException("The log page snapshot contains a null segment.");
            }

            if (segment.Text.Length > LogPageBudget.MaximumSegmentCharacters)
            {
                failure = Reply.Error(request, SnapshotTooLarge);
                return false;
            }

            totalCharacters += segment.Text.Length;
            if (totalCharacters > LogPageBudget.MaximumSnapshotCharacters)
            {
                failure = Reply.Error(request, SnapshotTooLarge);
                return false;
            }

            if (!LogPageBudget.IsValidUtf16(segment.Text))
            {
                failure = Reply.Error(request, InvalidContent);
                return false;
            }

            segments[index] = segment;
        }

        validated = snapshot with { Segments = segments };
        failure = null;
        return true;
    }

    private static long NextSequence(LogPageSnapshot snapshot) =>
        snapshot.FirstSequence + snapshot.Segments.Count;

    private static Reply Page(
        Request request,
        string[] lines,
        bool truncated,
        string? nextCursor)
    {
        Reply reply = Reply.Ok(request, new
        {
            lines,
            count = lines.Length,
            truncated,
            nextCursor,
        });

        // Defense in depth: selection above already accounts for the exact envelope. This
        // final check guarantees the transport invariant even if a future change drifts.
        return JsonSerializer.SerializeToUtf8Bytes(reply, JsonSerializerOptions.Web).Length <=
               LogPageBudget.MaximumResponseBytes
            ? reply
            : Reply.Error(request, "COMMAND_FAILED");
    }
}
