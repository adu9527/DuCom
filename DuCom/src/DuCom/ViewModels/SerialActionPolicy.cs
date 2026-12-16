namespace DuCom.ViewModels;

/// <summary>
/// Stable result codes for the offline serial action pre-check. The set is deliberately small and
/// grouped: authorization failures collapse into a single code so a caller cannot use the reply as
/// an oracle for grant state, device existence or lease ownership.
/// </summary>
internal static class SerialActionCodes
{
    internal const string Ok = "OK";
    internal const string InvalidArgument = "INVALID_ARGUMENT";
    internal const string PermissionDenied = "PERMISSION_DENIED";
    internal const string InvalidBaudRate = "INVALID_BAUD_RATE";
    internal const string InvalidMode = "INVALID_MODE";
    internal const string InvalidNewline = "INVALID_NEWLINE";
    internal const string InputTooLong = "INPUT_TOO_LONG";
    internal const string InvalidText = "INVALID_TEXT";
    internal const string InvalidHex = "INVALID_HEX";
    internal const string PayloadEmpty = "PAYLOAD_EMPTY";
    internal const string PayloadTooLarge = "PAYLOAD_TOO_LARGE";
    internal const string RequestInFlight = "REQUEST_IN_FLIGHT";
    internal const string DuplicateRequest = "DUPLICATE_REQUEST";
    internal const string ResultUnknown = "RESULT_UNKNOWN";
    internal const string PortNotFound = "PORT_NOT_FOUND";
    internal const string DeviceMismatch = "DEVICE_MISMATCH";
    internal const string DeviceGenerationChanged = "DEVICE_GENERATION_CHANGED";
    internal const string AmbiguousSession = "AMBIGUOUS_SESSION";
    internal const string SessionNotFound = "SESSION_NOT_FOUND";
    internal const string SessionNotOpen = "SESSION_NOT_OPEN";
    internal const string SessionAlreadyOpen = "SESSION_ALREADY_OPEN";
    internal const string SessionGenerationChanged = "SESSION_GENERATION_CHANGED";
    internal const string LeaseUnknown = "LEASE_UNKNOWN";
    internal const string PortLeased = "PORT_LEASED";
    internal const string SessionBusy = "SESSION_BUSY";
}

internal enum SerialActionKind
{
    Open,
    Close,
    SendText,
    SendHex,
}

/// <summary>Read access is never write access; only <see cref="Write"/> can authorize an action.</summary>
internal enum SerialActionGrantScope
{
    None,
    Read,
    Write,
}

/// <summary>
/// Injected lease fact. <see cref="HeldByCaller"/> mirrors SerialLeaseCoordinator.CanUse returning
/// true for the current owner; it is supplied by the host and never inferred from IsBusy.
/// </summary>
internal enum SerialActionLeaseOwnership
{
    Unknown,
    Free,
    HeldByCaller,
    HeldByOther,
}

internal enum SerialActionRequestState
{
    Fresh,
    InFlight,
    Completed,
    OutcomeUnknown,
}

/// <summary>
/// Explicit target. <paramref name="Pane"/> is nullable on purpose: an omitted side must be rejected
/// instead of silently defaulting to the left pane or to whatever the UI currently has selected.
/// </summary>
internal sealed record SerialActionTarget(string Port, SerialSnapshotPane? Pane);

/// <summary>
/// Injected write authorization bound to one port, one pane, one device identity, one device
/// generation and (for established sessions) one session generation. The record is never returned to
/// a caller: only its refusal is observable.
/// </summary>
internal sealed record SerialActionGrant(
    SerialActionGrantScope Scope,
    SerialActionTarget? Target,
    string? DeviceIdentity,
    int DeviceGeneration,
    int? SessionGeneration,
    IReadOnlySet<SerialActionKind>? Actions,
    DateTimeOffset ExpiresAt,
    bool Revoked = false);

/// <summary>
/// Pure policy rules for the offline pre-check. No state, no clock, no transport, no session.
/// </summary>
internal static class SerialActionPolicy
{
    internal const int MaxInputUtf16Units = 16_384;
    internal const int MaxPayloadBytes = 4_096;
    internal const int MinBaudRate = 1;
    internal const int MaxBaudRate = 4_000_000;
    internal const int MaxRequestIdLength = 64;
    internal const int MaxDeviceIdentityLength = 256;
    internal const int FirstGeneration = 1;

    /// <summary>Reuses the existing serial query port grammar instead of defining a second one.</summary>
    internal static bool TryCanonicalPort(string? value, out string canonical) =>
        SerialSnapshotCommands.TryParsePort(value, out canonical, out _);

    /// <summary>1..4000000 inclusive; 1500000 is inside the accepted range and must not be special-cased.</summary>
    internal static bool IsBaudRateSupported(int baudRate) => baudRate is >= MinBaudRate and <= MaxBaudRate;

    /// <summary>
    /// Structural shape check only: request identity, target syntax, generation ranges and request
    /// history enum. It inspects no environment fact and no send payload.
    /// </summary>
    internal static string? ValidateEnvelope(
        string? requestId,
        SerialActionTarget? target,
        string? deviceIdentity,
        int deviceGeneration,
        int? sessionGeneration,
        SerialActionRequestState state)
    {
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > MaxRequestIdLength)
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (target is null || target.Pane is not (SerialSnapshotPane.Left or SerialSnapshotPane.Right))
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (!TryCanonicalPort(target.Port, out _))
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (string.IsNullOrWhiteSpace(deviceIdentity) || deviceIdentity.Length > MaxDeviceIdentityLength)
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (deviceGeneration < FirstGeneration)
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (sessionGeneration is { } generation && generation < FirstGeneration)
        {
            return SerialActionCodes.InvalidArgument;
        }

        if (state is not (SerialActionRequestState.Fresh or SerialActionRequestState.InFlight
            or SerialActionRequestState.Completed or SerialActionRequestState.OutcomeUnknown))
        {
            return SerialActionCodes.InvalidArgument;
        }

        return null;
    }

    /// <summary>
    /// Ordered authorization. Returns null when the grant authorizes exactly this action against
    /// exactly this target, device identity, device generation and session generation. Every refusal
    /// uses <see cref="SerialActionCodes.PermissionDenied"/> so missing, read-scoped, revoked, expired,
    /// mismatched and out-of-scope grants are not distinguishable from outside.
    /// </summary>
    internal static string? Authorize(
        SerialActionKind action,
        SerialActionTarget target,
        string deviceIdentity,
        int deviceGeneration,
        int? sessionGeneration,
        SerialActionGrant? grant,
        DateTimeOffset now)
    {
        if (grant is null || grant.Scope != SerialActionGrantScope.Write || grant.Revoked)
        {
            return SerialActionCodes.PermissionDenied;
        }

        // The grant is dead at its expiry instant; it is valid strictly before it.
        if (now >= grant.ExpiresAt)
        {
            return SerialActionCodes.PermissionDenied;
        }

        if (grant.Actions is null || !grant.Actions.Contains(action))
        {
            return SerialActionCodes.PermissionDenied;
        }

        if (grant.Target is null ||
            !TryCanonicalPort(grant.Target.Port, out string grantPort) ||
            !TryCanonicalPort(target.Port, out string requestPort) ||
            !string.Equals(grantPort, requestPort, StringComparison.Ordinal))
        {
            return SerialActionCodes.PermissionDenied;
        }

        if (grant.Target.Pane != target.Pane)
        {
            return SerialActionCodes.PermissionDenied;
        }

        if (!string.Equals(grant.DeviceIdentity, deviceIdentity, StringComparison.Ordinal))
        {
            return SerialActionCodes.PermissionDenied;
        }

        if (grant.DeviceGeneration != deviceGeneration)
        {
            return SerialActionCodes.PermissionDenied;
        }

        // An open request carries no session generation, so a session-bound grant cannot authorize it.
        if (grant.SessionGeneration != sessionGeneration)
        {
            return SerialActionCodes.PermissionDenied;
        }

        return null;
    }

    /// <summary>
    /// True only while no write can have been observed for this request: an in-flight, completed or
    /// outcome-unknown request must never be replayed automatically.
    /// </summary>
    internal static bool IsRetryPermitted(string code) =>
        code is not (SerialActionCodes.Ok
            or SerialActionCodes.RequestInFlight
            or SerialActionCodes.DuplicateRequest
            or SerialActionCodes.ResultUnknown);

    /// <summary>
    /// Maps an injected lease fact to a refusal. Unknown facts (absent, conflicting or invalid) are a
    /// refusal, not a licence: an idle port is not an unleased port.
    /// </summary>
    internal static string? ClassifyLease(SerialActionLeaseOwnership ownership) => ownership switch
    {
        SerialActionLeaseOwnership.Free => null,
        // External actions never inherit a plugin activation's owner privilege.
        SerialActionLeaseOwnership.HeldByCaller => SerialActionCodes.PortLeased,
        SerialActionLeaseOwnership.HeldByOther => SerialActionCodes.PortLeased,
        _ => SerialActionCodes.LeaseUnknown,
    };
}
