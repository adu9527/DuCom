using System.Text;
using DuCom.Core.Sending;

namespace DuCom.ViewModels;

/// <summary>Injected device fact for one port. <see cref="IsVisible"/> is already filtered by the host.</summary>
internal sealed record SerialActionDevice(string Port, string DeviceIdentity, int Generation, bool IsVisible);

/// <summary>Injected session fact. The target carries the explicit port and pane.</summary>
internal sealed record SerialActionSession(
    SerialActionTarget Target,
    string DeviceIdentity,
    int DeviceGeneration,
    int SessionGeneration,
    bool IsOpen,
    bool IsBusy);

/// <summary>Injected lease fact. Conflicting or missing facts are treated as unknown.</summary>
internal sealed record SerialActionLeaseFact(string Port, SerialActionLeaseOwnership Ownership);

/// <summary>
/// Injected snapshot of the facts the pre-check is allowed to read, plus the injected clock. Constructed
/// by the host from facts it already owns; this type never opens a port, reads a device or queries I/O.
/// </summary>
internal sealed record SerialActionEnvironment(
    IReadOnlyList<SerialActionDevice> Devices,
    IReadOnlyList<SerialActionSession> Sessions,
    IReadOnlyList<SerialActionLeaseFact> Leases,
    DateTimeOffset Now);

internal sealed record SerialOpenPreviewRequest(
    string RequestId,
    SerialActionTarget Target,
    string DeviceIdentity,
    int DeviceGeneration,
    int BaudRate,
    SerialActionRequestState State = SerialActionRequestState.Fresh);

internal sealed record SerialClosePreviewRequest(
    string RequestId,
    SerialActionTarget Target,
    string DeviceIdentity,
    int DeviceGeneration,
    int SessionGeneration,
    SerialActionRequestState State = SerialActionRequestState.Fresh);

internal sealed record SerialSendPreviewRequest(
    string RequestId,
    SerialActionTarget Target,
    string DeviceIdentity,
    int DeviceGeneration,
    int SessionGeneration,
    SendMode Mode,
    string Text,
    NewlinePolicy Newline,
    SerialActionRequestState State = SerialActionRequestState.Fresh);

/// <summary>
/// Result of a pre-check. It is not an execution ticket: it carries no credential, no payload content
/// and no device identity, and the whole decision must be re-evaluated at the moment of execution.
/// </summary>
internal sealed record SerialActionPreviewResult(
    SerialActionKind Action,
    string Code,
    bool CanProceed,
    bool RetryPermitted,
    DateTimeOffset EvaluatedAt,
    SerialActionTarget? Target,
    SendMode? Mode,
    int? PayloadBytes);

/// <summary>
/// Offline pre-check for the four serial actions. Pure functions: no CommandSpec, no IPC, no registry
/// entry, no IWorkspaceSession, no transport, no static request table.
/// </summary>
internal static class SerialActionPreview
{
    // Strict UTF-8: lone surrogates are rejected instead of being replaced with U+FFFD.
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static SerialActionPreviewResult Open(
        SerialOpenPreviewRequest request,
        SerialActionGrant? grant,
        SerialActionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        DateTimeOffset now = environment.Now;

        if (SerialActionPolicy.ValidateEnvelope(request.RequestId, request.Target, request.DeviceIdentity, request.DeviceGeneration, null, request.State) is string structural)
        {
            return Reject(SerialActionKind.Open, structural, now);
        }

        if (SerialActionPolicy.Authorize(SerialActionKind.Open, request.Target, request.DeviceIdentity, request.DeviceGeneration, null, grant, now) is string denied)
        {
            return Reject(SerialActionKind.Open, denied, now);
        }

        if (ReplayGuard(request.State) is string replay)
        {
            return Reject(SerialActionKind.Open, replay, now);
        }

        if (!SerialActionPolicy.IsBaudRateSupported(request.BaudRate))
        {
            return Reject(SerialActionKind.Open, SerialActionCodes.InvalidBaudRate, now);
        }

        string port = Canonical(request.Target);
        SerialSnapshotPane pane = request.Target.Pane!.Value;

        if (ResolveDevice(port, request.DeviceIdentity, request.DeviceGeneration, environment) is string device)
        {
            return Reject(SerialActionKind.Open, device, now);
        }

        if (ResolveSession(port, pane, environment, out SerialActionSession? existing) is string ambiguous)
        {
            return Reject(SerialActionKind.Open, ambiguous, now);
        }

        // A closed session may be reopened; an open one is already the result of this action.
        if (existing is { IsOpen: true })
        {
            return Reject(SerialActionKind.Open, SerialActionCodes.SessionAlreadyOpen, now);
        }

        if (SerialActionPolicy.ClassifyLease(ReadLeaseOwnership(port, environment)) is string lease)
        {
            return Reject(SerialActionKind.Open, lease, now);
        }

        if (existing is { IsBusy: true })
        {
            return Reject(SerialActionKind.Open, SerialActionCodes.SessionBusy, now);
        }

        return Accept(SerialActionKind.Open, port, pane, now);
    }

    internal static SerialActionPreviewResult Close(
        SerialClosePreviewRequest request,
        SerialActionGrant? grant,
        SerialActionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        DateTimeOffset now = environment.Now;

        if (SerialActionPolicy.ValidateEnvelope(request.RequestId, request.Target, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, request.State) is string structural)
        {
            return Reject(SerialActionKind.Close, structural, now);
        }

        if (SerialActionPolicy.Authorize(SerialActionKind.Close, request.Target, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, grant, now) is string denied)
        {
            return Reject(SerialActionKind.Close, denied, now);
        }

        if (ReplayGuard(request.State) is string replay)
        {
            return Reject(SerialActionKind.Close, replay, now);
        }

        string port = Canonical(request.Target);
        SerialSnapshotPane pane = request.Target.Pane!.Value;

        if (ResolveDevice(port, request.DeviceIdentity, request.DeviceGeneration, environment) is string device)
        {
            return Reject(SerialActionKind.Close, device, now);
        }

        if (ResolveSession(port, pane, environment, out SerialActionSession? session) is string ambiguous)
        {
            return Reject(SerialActionKind.Close, ambiguous, now);
        }

        if (session is null)
        {
            return Reject(SerialActionKind.Close, SerialActionCodes.SessionNotFound, now);
        }

        if (SessionBindingFailure(session, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, requireOpen: true) is string binding)
        {
            return Reject(SerialActionKind.Close, binding, now);
        }

        if (SerialActionPolicy.ClassifyLease(ReadLeaseOwnership(port, environment)) is string lease)
        {
            return Reject(SerialActionKind.Close, lease, now);
        }

        if (session.IsBusy)
        {
            return Reject(SerialActionKind.Close, SerialActionCodes.SessionBusy, now);
        }

        return Accept(SerialActionKind.Close, port, pane, now);
    }

    internal static SerialActionPreviewResult SendText(
        SerialSendPreviewRequest request,
        SerialActionGrant? grant,
        SerialActionEnvironment environment) =>
        Send(SerialActionKind.SendText, SendMode.Str, request, grant, environment);

    internal static SerialActionPreviewResult SendHex(
        SerialSendPreviewRequest request,
        SerialActionGrant? grant,
        SerialActionEnvironment environment) =>
        Send(SerialActionKind.SendHex, SendMode.Hex, request, grant, environment);

    private static SerialActionPreviewResult Send(
        SerialActionKind action,
        SendMode requiredMode,
        SerialSendPreviewRequest request,
        SerialActionGrant? grant,
        SerialActionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        DateTimeOffset now = environment.Now;

        if (SerialActionPolicy.ValidateEnvelope(request.RequestId, request.Target, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, request.State) is string structural)
        {
            return Reject(action, structural, now);
        }

        // Authorization precedes every read of the send fields: mode, newline and text.
        if (SerialActionPolicy.Authorize(action, request.Target, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, grant, now) is string denied)
        {
            return Reject(action, denied, now);
        }

        if (ReplayGuard(request.State) is string replay)
        {
            return Reject(action, replay, now);
        }

        if (request.Mode != requiredMode)
        {
            return Reject(action, SerialActionCodes.InvalidMode, now);
        }

        if (request.Newline is not (NewlinePolicy.None or NewlinePolicy.Cr or NewlinePolicy.Lf or NewlinePolicy.CrLf))
        {
            return Reject(action, SerialActionCodes.InvalidNewline, now);
        }

        if (request.Text is null)
        {
            return Reject(action, SerialActionCodes.InvalidArgument, now);
        }

        // Size limits are applied before decoding: the unit cap protects the encoder, the byte cap is
        // the actual transport limit. They are not interchangeable.
        if (request.Text.Length > SerialActionPolicy.MaxInputUtf16Units)
        {
            return Reject(action, SerialActionCodes.InputTooLong, now);
        }

        if (MeasurePayload(requiredMode, request.Text, request.Newline, out int payloadBytes) is string payloadCode)
        {
            return Reject(action, payloadCode, now);
        }

        string port = Canonical(request.Target);
        SerialSnapshotPane pane = request.Target.Pane!.Value;

        if (ResolveDevice(port, request.DeviceIdentity, request.DeviceGeneration, environment) is string device)
        {
            return Reject(action, device, now);
        }

        if (ResolveSession(port, pane, environment, out SerialActionSession? session) is string ambiguous)
        {
            return Reject(action, ambiguous, now);
        }

        if (session is null)
        {
            return Reject(action, SerialActionCodes.SessionNotFound, now);
        }

        if (SessionBindingFailure(session, request.DeviceIdentity, request.DeviceGeneration, request.SessionGeneration, requireOpen: true) is string binding)
        {
            return Reject(action, binding, now);
        }

        if (SerialActionPolicy.ClassifyLease(ReadLeaseOwnership(port, environment)) is string lease)
        {
            return Reject(action, lease, now);
        }

        if (session.IsBusy)
        {
            return Reject(action, SerialActionCodes.SessionBusy, now);
        }

        return Accept(action, port, pane, now, requiredMode, payloadBytes);
    }

    /// <summary>
    /// Open and state checks for an established session: the session must be open, bound to the same
    /// device identity and device generation, and produced by the expected session generation.
    /// </summary>
    private static string? SessionBindingFailure(
        SerialActionSession session,
        string deviceIdentity,
        int deviceGeneration,
        int sessionGeneration,
        bool requireOpen)
    {
        if (requireOpen && !session.IsOpen)
        {
            return SerialActionCodes.SessionNotOpen;
        }

        if (!string.Equals(session.DeviceIdentity, deviceIdentity, StringComparison.Ordinal))
        {
            return SerialActionCodes.DeviceMismatch;
        }

        if (session.DeviceGeneration != deviceGeneration)
        {
            return SerialActionCodes.DeviceGenerationChanged;
        }

        if (session.SessionGeneration != sessionGeneration)
        {
            return SerialActionCodes.SessionGenerationChanged;
        }

        return null;
    }

    /// <summary>
    /// A port is resolvable only when it is discovered and visible. A hidden port and an absent port
    /// return the same code, and conflicting duplicate records are not a licence to guess.
    /// </summary>
    private static string? ResolveDevice(string port, string deviceIdentity, int deviceGeneration, SerialActionEnvironment environment)
    {
        SerialActionDevice? match = null;
        foreach (SerialActionDevice? candidate in environment.Devices)
        {
            if (candidate is null ||
                !SerialActionPolicy.TryCanonicalPort(candidate.Port, out string candidatePort) ||
                !string.Equals(candidatePort, port, StringComparison.Ordinal))
            {
                continue;
            }

            if (!candidate.IsVisible)
            {
                return SerialActionCodes.PortNotFound;
            }

            if (match is not null && !SameDevice(match, candidate))
            {
                return SerialActionCodes.DeviceMismatch;
            }

            match = candidate;
        }

        if (match is null)
        {
            return SerialActionCodes.PortNotFound;
        }

        if (!string.Equals(match.DeviceIdentity, deviceIdentity, StringComparison.Ordinal))
        {
            return SerialActionCodes.DeviceMismatch;
        }

        return match.Generation != deviceGeneration ? SerialActionCodes.DeviceGenerationChanged : null;
    }

    private static bool SameDevice(SerialActionDevice left, SerialActionDevice right) =>
        string.Equals(left.DeviceIdentity, right.DeviceIdentity, StringComparison.Ordinal) &&
        left.Generation == right.Generation;

    /// <summary>
    /// Resolves exactly one session for the explicit port and pane. No fallback to the selected session
    /// and no first-match selection: two sessions on the same side are ambiguous.
    /// </summary>
    private static string? ResolveSession(
        string port,
        SerialSnapshotPane pane,
        SerialActionEnvironment environment,
        out SerialActionSession? match)
    {
        match = null;
        foreach (SerialActionSession? candidate in environment.Sessions)
        {
            if (candidate?.Target is null ||
                !SerialActionPolicy.TryCanonicalPort(candidate.Target.Port, out string candidatePort) ||
                !string.Equals(candidatePort, port, StringComparison.Ordinal) ||
                candidate.Target.Pane != pane)
            {
                continue;
            }

            if (match is not null)
            {
                match = null;
                return SerialActionCodes.AmbiguousSession;
            }

            match = candidate;
        }

        return null;
    }

    /// <summary>
    /// Lease ownership for one port. Absent, conflicting or invalid facts are unknown, never free.
    /// </summary>
    private static SerialActionLeaseOwnership ReadLeaseOwnership(string port, SerialActionEnvironment environment)
    {
        bool found = false;
        SerialActionLeaseOwnership state = SerialActionLeaseOwnership.Unknown;
        foreach (SerialActionLeaseFact? fact in environment.Leases)
        {
            if (fact is null ||
                !SerialActionPolicy.TryCanonicalPort(fact.Port, out string factPort) ||
                !string.Equals(factPort, port, StringComparison.Ordinal))
            {
                continue;
            }

            SerialActionLeaseOwnership normalized = fact.Ownership switch
            {
                SerialActionLeaseOwnership.Free => SerialActionLeaseOwnership.Free,
                SerialActionLeaseOwnership.HeldByCaller => SerialActionLeaseOwnership.HeldByCaller,
                SerialActionLeaseOwnership.HeldByOther => SerialActionLeaseOwnership.HeldByOther,
                _ => SerialActionLeaseOwnership.Unknown,
            };

            if (!found)
            {
                state = normalized;
                found = true;
            }
            else if (state != normalized)
            {
                return SerialActionLeaseOwnership.Unknown;
            }
        }

        return found ? state : SerialActionLeaseOwnership.Unknown;
    }

    /// <summary>
    /// Encodes through the existing SendPayloadEncoder exactly once and reports the real byte count, or
    /// the refusal code. Input length is never treated as a byte count.
    /// </summary>
    private static string? MeasurePayload(SendMode mode, string text, NewlinePolicy newline, out int payloadBytes)
    {
        if (mode == SendMode.Hex)
        {
            return MeasureHex(text, newline, out payloadBytes);
        }

        return MeasureText(text, newline, out payloadBytes);
    }

    private static string? MeasureText(string text, NewlinePolicy newline, out int payloadBytes)
    {
        payloadBytes = 0;
        if (text.Length == 0)
        {
            return SerialActionCodes.PayloadEmpty;
        }

        byte[] encoded;
        try
        {
            encoded = SendPayloadEncoder.EncodeString(text, StrictUtf8, newline);
        }
        catch (EncoderFallbackException)
        {
            return SerialActionCodes.InvalidText;
        }

        if (encoded.Length > SerialActionPolicy.MaxPayloadBytes)
        {
            return SerialActionCodes.PayloadTooLarge;
        }

        payloadBytes = encoded.Length;
        return null;
    }

    private static string? MeasureHex(string text, NewlinePolicy newline, out int payloadBytes)
    {
        payloadBytes = 0;
        if (IsBlank(text))
        {
            return SerialActionCodes.PayloadEmpty;
        }

        byte[] encoded;
        try
        {
            encoded = SendPayloadEncoder.EncodeHex(text, newline);
        }
        catch (FormatException)
        {
            return SerialActionCodes.InvalidHex;
        }

        if (encoded.Length > SerialActionPolicy.MaxPayloadBytes)
        {
            return SerialActionCodes.PayloadTooLarge;
        }

        payloadBytes = encoded.Length;
        return null;
    }

    // The shared encoder drops whitespace, so whitespace-only input is an empty payload there too.
    private static bool IsBlank(string text)
    {
        foreach (char character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Replay, in-flight and outcome-unknown dominate every environment check: a later state change must
    /// never turn an unresolved or already executed request into an authorized resend.
    /// </summary>
    private static string? ReplayGuard(SerialActionRequestState state) => state switch
    {
        SerialActionRequestState.InFlight => SerialActionCodes.RequestInFlight,
        SerialActionRequestState.OutcomeUnknown => SerialActionCodes.ResultUnknown,
        SerialActionRequestState.Completed => SerialActionCodes.DuplicateRequest,
        _ => null,
    };

    private static string Canonical(SerialActionTarget target) =>
        SerialActionPolicy.TryCanonicalPort(target.Port, out string canonical) ? canonical : target.Port;

    private static SerialActionPreviewResult Accept(
        SerialActionKind action,
        string port,
        SerialSnapshotPane pane,
        DateTimeOffset now,
        SendMode? mode = null,
        int? payloadBytes = null) =>
        new(action, SerialActionCodes.Ok, true, false, now, new SerialActionTarget(port, pane), mode, payloadBytes);

    private static SerialActionPreviewResult Reject(SerialActionKind action, string code, DateTimeOffset now) =>
        new(action, code, false, SerialActionPolicy.IsRetryPermitted(code), now, null, null, null);
}
