using System.Text.Json;
using DuCom.Core.Sending;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

/// <summary>
/// Hand-written synthetic facts for the offline serial action pre-check. Nothing here touches a port,
/// a device, a session, a log or a grant service; expectations in the tests are literal values.
/// </summary>
internal static class SerialActionFixtures
{
    internal const string Identity = "usb:VID_1234+PID_5678+SN_SYNTHETIC-0001";
    internal const string OtherIdentity = "usb:VID_1234+PID_5678+SN_SYNTHETIC-0002";
    internal const int DeviceGeneration = 7;
    internal const int SessionGeneration = 12;

    internal static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(8));
    internal static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);
    internal static readonly SerialActionKind[] AllActions =
        [SerialActionKind.Open, SerialActionKind.Close, SerialActionKind.SendText, SerialActionKind.SendHex];

    internal static SerialActionTarget Target(string port = "COM3", SerialSnapshotPane? pane = SerialSnapshotPane.Left) =>
        new(port, pane);

    internal static SerialActionGrant Grant(
        SerialActionKind[]? actions = null,
        SerialActionGrantScope scope = SerialActionGrantScope.Write,
        SerialActionTarget? target = null,
        string? identity = Identity,
        int deviceGeneration = DeviceGeneration,
        int? sessionGeneration = null,
        DateTimeOffset? expiresAt = null,
        bool revoked = false,
        bool nullActions = false,
        bool nullTarget = false) =>
        new(scope, nullTarget ? null : target ?? Target(), identity, deviceGeneration, sessionGeneration,
            nullActions ? null : new HashSet<SerialActionKind>(actions ?? AllActions), expiresAt ?? ExpiresAt, revoked);

    internal static SerialActionDevice Device(
        string port = "COM3",
        string identity = Identity,
        int generation = DeviceGeneration,
        bool visible = true) => new(port, identity, generation, visible);

    internal static SerialActionSession Session(
        string port = "COM3",
        SerialSnapshotPane pane = SerialSnapshotPane.Left,
        bool isOpen = true,
        bool isBusy = false,
        string identity = Identity,
        int deviceGeneration = DeviceGeneration,
        int sessionGeneration = SessionGeneration) =>
        new(Target(port, pane), identity, deviceGeneration, sessionGeneration, isOpen, isBusy);

    internal static SerialActionLeaseFact Lease(
        SerialActionLeaseOwnership ownership,
        string port = "COM3") => new(port, ownership);

    internal static SerialActionEnvironment Environment(
        SerialActionDevice[]? devices = null,
        SerialActionSession[]? sessions = null,
        SerialActionLeaseFact[]? leases = null,
        DateTimeOffset? now = null) =>
        new(devices ?? [Device()], sessions ?? [], leases ?? [Lease(SerialActionLeaseOwnership.Free)], now ?? Now);

    internal static SerialOpenPreviewRequest OpenRequest(
        string requestId = "req-open",
        string port = "COM3",
        SerialSnapshotPane? pane = SerialSnapshotPane.Left,
        string identity = Identity,
        int deviceGeneration = DeviceGeneration,
        int baudRate = 115_200,
        SerialActionRequestState state = SerialActionRequestState.Fresh) =>
        new(requestId, Target(port, pane), identity, deviceGeneration, baudRate, state);

    internal static SerialClosePreviewRequest CloseRequest(
        string requestId = "req-close",
        string port = "COM3",
        SerialSnapshotPane? pane = SerialSnapshotPane.Left,
        string identity = Identity,
        int deviceGeneration = DeviceGeneration,
        int sessionGeneration = SessionGeneration,
        SerialActionRequestState state = SerialActionRequestState.Fresh) =>
        new(requestId, Target(port, pane), identity, deviceGeneration, sessionGeneration, state);

    internal static SerialSendPreviewRequest SendRequest(
        string text,
        SendMode mode = SendMode.Str,
        NewlinePolicy newline = NewlinePolicy.None,
        string requestId = "req-send",
        string port = "COM3",
        SerialSnapshotPane? pane = SerialSnapshotPane.Left,
        string identity = Identity,
        int deviceGeneration = DeviceGeneration,
        int sessionGeneration = SessionGeneration,
        SerialActionRequestState state = SerialActionRequestState.Fresh) =>
        new(requestId, Target(port, pane), identity, deviceGeneration, sessionGeneration, mode, text, newline, state);

    internal static void AssertAccepted(
        SerialActionPreviewResult result,
        SerialActionKind action,
        string port = "COM3",
        SerialSnapshotPane pane = SerialSnapshotPane.Left,
        SendMode? mode = null,
        int? payloadBytes = null)
    {
        Assert.Equal(action, result.Action);
        Assert.Equal("OK", result.Code);
        Assert.True(result.CanProceed);
        Assert.False(result.RetryPermitted);
        Assert.NotNull(result.Target);
        Assert.Equal(port, result.Target!.Port);
        Assert.Equal(pane, result.Target.Pane);
        Assert.Equal(mode, result.Mode);
        Assert.Equal(payloadBytes, result.PayloadBytes);
    }

    internal static void AssertRejected(
        SerialActionPreviewResult result,
        SerialActionKind action,
        string code,
        bool retryPermitted = true)
    {
        Assert.Equal(action, result.Action);
        Assert.Equal(code, result.Code);
        Assert.False(result.CanProceed);
        Assert.Equal(retryPermitted, result.RetryPermitted);
        Assert.Null(result.Target);
        Assert.Null(result.Mode);
        Assert.Null(result.PayloadBytes);
    }
}

public sealed class SerialActionPreviewTests
{
    [Fact]
    public void OpenSucceedsForConfirmedVisibleDevice()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(), SerialActionFixtures.Grant(), SerialActionFixtures.Environment());

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Open);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9600)]
    [InlineData(115_200)]
    [InlineData(921_600)]
    [InlineData(1_500_000)]
    [InlineData(4_000_000)]
    public void OpenAcceptsEveryBaudRateInsideTheDeclaredRange(int baudRate)
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(baudRate: baudRate),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment());

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Open);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4_000_001)]
    public void OpenRejectsBaudRateOutsideTheDeclaredRange(int baudRate)
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(baudRate: baudRate),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "INVALID_BAUD_RATE");
    }

    [Fact]
    public void UnauthorizedOpenIsRejectedBeforeTheBaudRateIsInspected()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(baudRate: 0), grant: null, SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "PERMISSION_DENIED");
    }

    [Fact]
    public void OpenReportsTheCanonicalPortNameForALowerCaseTarget()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(port: "com3"),
            SerialActionFixtures.Grant(target: SerialActionFixtures.Target("com3")),
            SerialActionFixtures.Environment(devices: [SerialActionFixtures.Device("com3")]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Open, port: "COM3");
    }

    [Fact]
    public void OpenSucceedsForAnExistingClosedSession()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isOpen: false)]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Open);
    }

    [Fact]
    public void OpenRejectsAnAlreadyOpenSession()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isOpen: true)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "SESSION_ALREADY_OPEN");
    }

    [Fact]
    public void OpenCannotDistinguishAHiddenPortFromAnAbsentPort()
    {
        SerialActionPreviewResult hidden = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(devices: [SerialActionFixtures.Device(visible: false)]));

        SerialActionPreviewResult absent = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(devices: []));

        SerialActionFixtures.AssertRejected(hidden, SerialActionKind.Open, "PORT_NOT_FOUND");
        SerialActionFixtures.AssertRejected(absent, SerialActionKind.Open, "PORT_NOT_FOUND");
        Assert.Equal(hidden.Code, absent.Code);
    }

    [Fact]
    public void OpenRejectsAReusedPortNumberCarryingAnotherDevice()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(devices: [SerialActionFixtures.Device(identity: SerialActionFixtures.OtherIdentity)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "DEVICE_MISMATCH");
    }

    [Fact]
    public void OpenRejectsADeviceGenerationChange()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(devices: [SerialActionFixtures.Device(generation: 8)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "DEVICE_GENERATION_CHANGED");
    }

    [Fact]
    public void OpenRejectsConflictingDeviceRecordsForTheSamePort()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(devices:
            [
                SerialActionFixtures.Device(),
                SerialActionFixtures.Device(identity: SerialActionFixtures.OtherIdentity),
            ]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "DEVICE_MISMATCH");
    }

    [Fact]
    public void OpenRejectsTwoSessionsOnTheSameSide()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(sessions:
            [
                SerialActionFixtures.Session(isOpen: false),
                SerialActionFixtures.Session(isOpen: false, sessionGeneration: 13),
            ]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "AMBIGUOUS_SESSION");
    }

    [Theory]
    [InlineData((int)SerialActionLeaseOwnership.HeldByOther, "PORT_LEASED")]
    [InlineData((int)SerialActionLeaseOwnership.Unknown, "LEASE_UNKNOWN")]
    public void OpenRejectsALeasedPortOrAnUnreliableLeaseFact(int ownershipValue, string code)
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(leases: [SerialActionFixtures.Lease((SerialActionLeaseOwnership)ownershipValue)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, code);
    }

    [Fact]
    public void OpenRejectsAnAbsentLeaseFactInsteadOfAssumingItIsFree()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(leases: []));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "LEASE_UNKNOWN");
    }

    [Fact]
    public void OpenRejectsAConflictingLeaseFact()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(leases:
            [
                SerialActionFixtures.Lease(SerialActionLeaseOwnership.Free),
                SerialActionFixtures.Lease(SerialActionLeaseOwnership.HeldByOther),
            ]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "LEASE_UNKNOWN");
    }

    [Fact]
    public void OpenRejectsABusySession()
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isOpen: false, isBusy: true)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "SESSION_BUSY");
    }

    [Theory]
    [InlineData((int)SerialActionRequestState.InFlight, "REQUEST_IN_FLIGHT")]
    [InlineData((int)SerialActionRequestState.Completed, "DUPLICATE_REQUEST")]
    [InlineData((int)SerialActionRequestState.OutcomeUnknown, "RESULT_UNKNOWN")]
    public void OpenRejectsReplayedOrUnresolvedRequestsWithoutPermittingRetry(
        int stateValue,
        string code)
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(state: (SerialActionRequestState)stateValue),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, code, retryPermitted: false);
    }

    [Fact]
    public void CloseSucceedsForABoundOpenSession()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Close);
    }

    [Fact]
    public void CloseRejectsAClosedSession()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isOpen: false)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Close, "SESSION_NOT_OPEN");
    }

    [Fact]
    public void CloseRejectsAMissingSessionWithoutFallingBackToTheOtherPane()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(pane: SerialSnapshotPane.Right),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration, target: SerialActionFixtures.Target(pane: SerialSnapshotPane.Right)),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(pane: SerialSnapshotPane.Left)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Close, "SESSION_NOT_FOUND");
    }

    [Fact]
    public void CloseRejectsASessionGenerationChangeOnTheSamePort()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(sessionGeneration: 13)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Close, "SESSION_GENERATION_CHANGED");
    }

    [Fact]
    public void CloseRejectsAPortWhoseDeviceWasSwappedUnderTheSameComNumber()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(
                devices: [SerialActionFixtures.Device(identity: SerialActionFixtures.OtherIdentity)],
                sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Close, "DEVICE_MISMATCH");
    }

    [Fact]
    public void CloseRejectsALeasedOrBusySession()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);

        SerialActionPreviewResult leased = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(),
            grant,
            SerialActionFixtures.Environment(
                sessions: [SerialActionFixtures.Session()],
                leases: [SerialActionFixtures.Lease(SerialActionLeaseOwnership.HeldByOther)]));

        SerialActionPreviewResult busy = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(),
            grant,
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isBusy: true)]));

        SerialActionFixtures.AssertRejected(leased, SerialActionKind.Close, "PORT_LEASED");
        SerialActionFixtures.AssertRejected(busy, SerialActionKind.Close, "SESSION_BUSY");
    }

    [Fact]
    public void CloseRejectsACompletedRequestAsADuplicate()
    {
        SerialActionPreviewResult result = SerialActionPreview.Close(
            SerialActionFixtures.CloseRequest(state: SerialActionRequestState.Completed),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Close, "DUPLICATE_REQUEST", retryPermitted: false);
    }

    [Fact]
    public void SendTextCountsUtf8BytesAndAddsTheNewlineSeparately()
    {
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]);
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);

        SerialActionPreviewResult plain = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("中文"), grant, environment);
        SerialActionPreviewResult lf = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("中文", newline: NewlinePolicy.Lf), grant, environment);

        SerialActionFixtures.AssertAccepted(plain, SerialActionKind.SendText, mode: SendMode.Str, payloadBytes: 6);
        SerialActionFixtures.AssertAccepted(lf, SerialActionKind.SendText, mode: SendMode.Str, payloadBytes: 7);
    }

    [Fact]
    public void SendTextDoesNotExpandEscapeSequences()
    {
        // Eight literal characters: backslash r backslash n backslash x 4 1.
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("\\r\\n\\x41"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.SendText, mode: SendMode.Str, payloadBytes: 8);
    }

    [Fact]
    public void SendTextCountsANonBmpPairAsFourBytesAndTwoUnits()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("\U0001F600"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.SendText, mode: SendMode.Str, payloadBytes: 4);
    }

    [Fact]
    public void SendTextRejectsAnUnpairedSurrogate()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("a\uD800b"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "INVALID_TEXT");
    }

    [Theory]
    [InlineData(4_095, NewlinePolicy.None, 4_095)]
    [InlineData(4_096, NewlinePolicy.None, 4_096)]
    [InlineData(4_094, NewlinePolicy.CrLf, 4_096)]
    [InlineData(4_095, NewlinePolicy.Cr, 4_096)]
    public void SendTextAcceptsPayloadsUpToTheByteLimit(int units, NewlinePolicy newline, int expectedBytes)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(new string('a', units), newline: newline),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.SendText, mode: SendMode.Str, payloadBytes: expectedBytes);
    }

    [Theory]
    [InlineData(4_097, NewlinePolicy.None)]
    [InlineData(4_095, NewlinePolicy.CrLf)]
    [InlineData(4_096, NewlinePolicy.CrLf)]
    public void SendTextRejectsPayloadsOverTheByteLimit(int units, NewlinePolicy newline)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(new string('a', units), newline: newline),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "PAYLOAD_TOO_LARGE");
    }

    [Fact]
    public void SendTextAppliesTheUnitLimitBeforeTheByteLimit()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]);

        SerialActionPreviewResult atUnitLimit = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(new string('a', 16_384)), grant, environment);
        SerialActionPreviewResult overUnitLimit = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(new string('a', 16_385)), grant, environment);

        SerialActionFixtures.AssertRejected(atUnitLimit, SerialActionKind.SendText, "PAYLOAD_TOO_LARGE");
        SerialActionFixtures.AssertRejected(overUnitLimit, SerialActionKind.SendText, "INPUT_TOO_LONG");
    }

    [Fact]
    public void SendTextRejectsAnEmptyPayloadEvenWhenANewlineWouldBeAdded()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]);

        SerialActionPreviewResult plain = SerialActionPreview.SendText(SerialActionFixtures.SendRequest(string.Empty), grant, environment);
        SerialActionPreviewResult withNewline = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(string.Empty, newline: NewlinePolicy.Lf), grant, environment);

        SerialActionFixtures.AssertRejected(plain, SerialActionKind.SendText, "PAYLOAD_EMPTY");
        SerialActionFixtures.AssertRejected(withNewline, SerialActionKind.SendText, "PAYLOAD_EMPTY");
    }

    [Fact]
    public void SendEntryPointsRejectAModeThatDoesNotMatchThem()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]);

        SerialActionPreviewResult hexOnText = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("0A", mode: SendMode.Hex), grant, environment);
        SerialActionPreviewResult undefinedMode = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("0A", mode: (SendMode)9), grant, environment);
        SerialActionPreviewResult textOnHex = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest("0A", mode: SendMode.Str), grant, environment);

        SerialActionFixtures.AssertRejected(hexOnText, SerialActionKind.SendText, "INVALID_MODE");
        SerialActionFixtures.AssertRejected(undefinedMode, SerialActionKind.SendText, "INVALID_MODE");
        SerialActionFixtures.AssertRejected(textOnHex, SerialActionKind.SendHex, "INVALID_MODE");
    }

    [Fact]
    public void SendRejectsAnUndefinedNewlinePolicy()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("0A", newline: (NewlinePolicy)7),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "INVALID_NEWLINE");
    }

    [Fact]
    public void SendRejectsAClosedSession()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isOpen: false)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "SESSION_NOT_OPEN");
    }

    [Fact]
    public void SendRejectsABusySession()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isBusy: true)]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "SESSION_BUSY");
    }

    [Fact]
    public void SendDistinguishesACallerOwnedLeaseFromAForeignOne()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);

        SerialActionPreviewResult owned = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            grant,
            SerialActionFixtures.Environment(
                sessions: [SerialActionFixtures.Session()],
                leases: [SerialActionFixtures.Lease(SerialActionLeaseOwnership.HeldByCaller)]));

        SerialActionPreviewResult foreign = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            grant,
            SerialActionFixtures.Environment(
                sessions: [SerialActionFixtures.Session()],
                leases: [SerialActionFixtures.Lease(SerialActionLeaseOwnership.HeldByOther)]));

        SerialActionFixtures.AssertRejected(owned, SerialActionKind.SendText, "PORT_LEASED");
        SerialActionFixtures.AssertRejected(foreign, SerialActionKind.SendText, "PORT_LEASED");
    }

    [Fact]
    public void SendRejectsAnIdlePortWhoseLeaseIsUnknown()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session(isBusy: false)], leases: []));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "LEASE_UNKNOWN");
    }

    [Theory]
    [InlineData((int)SerialActionRequestState.InFlight, "REQUEST_IN_FLIGHT")]
    [InlineData((int)SerialActionRequestState.Completed, "DUPLICATE_REQUEST")]
    [InlineData((int)SerialActionRequestState.OutcomeUnknown, "RESULT_UNKNOWN")]
    public void SendRejectsReplayedRequestsAndNeverPermitsAnAutomaticRetry(
        int stateValue,
        string code)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi", state: (SerialActionRequestState)stateValue),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, code, retryPermitted: false);
    }

    [Fact]
    public void AnUnauthorizedSendNeverReadsTheSendFields()
    {
        SerialActionPreviewResult illegalHex = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest("0G", mode: SendMode.Hex), grant: null, SerialActionFixtures.Environment());
        SerialActionPreviewResult undefinedMode = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("0A", mode: (SendMode)9), grant: null, SerialActionFixtures.Environment());
        SerialActionPreviewResult undefinedNewline = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("0A", newline: (NewlinePolicy)7), grant: null, SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(illegalHex, SerialActionKind.SendHex, "PERMISSION_DENIED");
        SerialActionFixtures.AssertRejected(undefinedMode, SerialActionKind.SendText, "PERMISSION_DENIED");
        SerialActionFixtures.AssertRejected(undefinedNewline, SerialActionKind.SendText, "PERMISSION_DENIED");
    }

    [Fact]
    public void AReadScopedGrantCannotAuthorizeASend()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(scope: SerialActionGrantScope.Read, sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "PERMISSION_DENIED");
    }

    [Fact]
    public void SendHexCountsBytesAndIgnoresSeparators()
    {
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]);
        SerialActionGrant grant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);

        SerialActionPreviewResult spaced = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest("0A 0B\t0C", mode: SendMode.Hex), grant, environment);
        SerialActionPreviewResult compact = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest("0a0b", mode: SendMode.Hex), grant, environment);
        SerialActionPreviewResult withNewline = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest("0A 0B", mode: SendMode.Hex, newline: NewlinePolicy.Lf), grant, environment);

        SerialActionFixtures.AssertAccepted(spaced, SerialActionKind.SendHex, mode: SendMode.Hex, payloadBytes: 3);
        SerialActionFixtures.AssertAccepted(compact, SerialActionKind.SendHex, mode: SendMode.Hex, payloadBytes: 2);
        SerialActionFixtures.AssertAccepted(withNewline, SerialActionKind.SendHex, mode: SendMode.Hex, payloadBytes: 3);
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("0A 0B 0")]
    [InlineData("0G")]
    [InlineData("0A ZZ")]
    public void SendHexRejectsIncompleteOrIllegalDigits(string text)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest(text, mode: SendMode.Hex),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendHex, "INVALID_HEX");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \t")]
    public void SendHexRejectsABlankPayload(string text)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest(text, mode: SendMode.Hex),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendHex, "PAYLOAD_EMPTY");
    }

    [Theory]
    [InlineData(4_095, NewlinePolicy.None, 4_095)]
    [InlineData(4_096, NewlinePolicy.None, 4_096)]
    [InlineData(4_094, NewlinePolicy.CrLf, 4_096)]
    public void SendHexAcceptsPayloadsUpToTheByteLimit(int bytes, NewlinePolicy newline, int expectedBytes)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest(new string('A', bytes * 2), mode: SendMode.Hex, newline: newline),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.SendHex, mode: SendMode.Hex, payloadBytes: expectedBytes);
    }

    [Theory]
    [InlineData(4_097, NewlinePolicy.None)]
    [InlineData(4_095, NewlinePolicy.CrLf)]
    public void SendHexRejectsPayloadsOverTheByteLimit(int bytes, NewlinePolicy newline)
    {
        SerialActionPreviewResult result = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest(new string('A', bytes * 2), mode: SendMode.Hex, newline: newline),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendHex, "PAYLOAD_TOO_LARGE");
    }

    [Fact]
    public void SendHexRejectsInputOverTheUnitLimitBeforeParsingDigits()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendHex(
            SerialActionFixtures.SendRequest(new string('A', 16_385), mode: SendMode.Hex),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendHex, "INPUT_TOO_LONG");
    }

    [Fact]
    public void LeftAndRightPanesAreIndependentTargets()
    {
        SerialActionEnvironment environment = SerialActionFixtures.Environment(sessions:
        [
            SerialActionFixtures.Session(pane: SerialSnapshotPane.Left, sessionGeneration: 12),
            SerialActionFixtures.Session(pane: SerialSnapshotPane.Right, sessionGeneration: 21),
        ]);

        SerialActionPreviewResult left = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("L", pane: SerialSnapshotPane.Left, sessionGeneration: 12),
            SerialActionFixtures.Grant(sessionGeneration: 12, target: SerialActionFixtures.Target(pane: SerialSnapshotPane.Left)),
            environment);
        SerialActionPreviewResult right = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("R", pane: SerialSnapshotPane.Right, sessionGeneration: 21),
            SerialActionFixtures.Grant(sessionGeneration: 21, target: SerialActionFixtures.Target(pane: SerialSnapshotPane.Right)),
            environment);
        SerialActionPreviewResult crossed = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("R", pane: SerialSnapshotPane.Right, sessionGeneration: 12),
            SerialActionFixtures.Grant(sessionGeneration: 12, target: SerialActionFixtures.Target(pane: SerialSnapshotPane.Right)),
            environment);

        SerialActionFixtures.AssertAccepted(left, SerialActionKind.SendText, pane: SerialSnapshotPane.Left, mode: SendMode.Str, payloadBytes: 1);
        SerialActionFixtures.AssertAccepted(right, SerialActionKind.SendText, pane: SerialSnapshotPane.Right, mode: SendMode.Str, payloadBytes: 1);
        SerialActionFixtures.AssertRejected(crossed, SerialActionKind.SendText, "SESSION_GENERATION_CHANGED");
    }

    [Fact]
    public void SendRejectsTwoSessionsOnTheSamePortAndSide()
    {
        SerialActionPreviewResult result = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions:
            [
                SerialActionFixtures.Session(),
                SerialActionFixtures.Session(sessionGeneration: 13),
            ]));

        SerialActionFixtures.AssertRejected(result, SerialActionKind.SendText, "AMBIGUOUS_SESSION");
    }

    [Fact]
    public void ResultDoesNotEchoThePayloadTheIdentityOrTheRequestId()
    {
        const string payload = "Secret-Payload-\u4E2D\u6587";
        const string requestId = "req-secret-7f3a";

        SerialActionPreviewResult accepted = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(payload, requestId: requestId),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        SerialActionPreviewResult rejected = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(payload, requestId: requestId),
            grant: null,
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        foreach (SerialActionPreviewResult result in new[] { accepted, rejected })
        {
            string serialized = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
            Assert.DoesNotContain(payload, serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret-Payload", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain(SerialActionFixtures.Identity, serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("SN_SYNTHETIC", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain(requestId, serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("usb:", serialized, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ResultShapeIsLimitedToTheDocumentedFields()
    {
        SerialActionPreviewResult accepted = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration),
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));
        SerialActionPreviewResult rejected = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi"),
            grant: null,
            SerialActionFixtures.Environment(sessions: [SerialActionFixtures.Session()]));

        string[] expected =
        [
            "action", "code", "canProceed", "retryPermitted", "evaluatedAt", "target", "mode", "payloadBytes",
        ];
        string[] targetFields = ["port", "pane"];

        Assert.Equal(expected, PropertyNames(accepted));
        Assert.Equal(expected, PropertyNames(rejected));
        Assert.Equal(targetFields, PropertyNames(JsonSerializer.SerializeToElement(accepted.Target, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void EvaluatedAtUsesTheInjectedClockOnly()
    {
        DateTimeOffset clock = SerialActionFixtures.Now.AddDays(3);

        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(),
            SerialActionFixtures.Grant(expiresAt: clock.AddMinutes(10)),
            SerialActionFixtures.Environment(now: clock));

        SerialActionFixtures.AssertAccepted(result, SerialActionKind.Open);
        Assert.Equal(clock, result.EvaluatedAt);
    }

    [Theory]
    [InlineData("COM0")]
    [InlineData("COM01")]
    [InlineData("COM")]
    [InlineData("com3 extra")]
    [InlineData("USB1")]
    [InlineData("COM1234567890")]
    [InlineData("")]
    public void StructuralValidationRejectsMalformedPorts(string port)
    {
        SerialActionPreviewResult result = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(port: port),
            SerialActionFixtures.Grant(target: SerialActionFixtures.Target(port)),
            SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(result, SerialActionKind.Open, "INVALID_ARGUMENT");
    }

    [Fact]
    public void StructuralValidationRejectsAnOmittedOrUndefinedPane()
    {
        SerialActionPreviewResult omitted = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(pane: null),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment());
        SerialActionPreviewResult undefined = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(pane: (SerialSnapshotPane)9),
            SerialActionFixtures.Grant(),
            SerialActionFixtures.Environment());

        SerialActionFixtures.AssertRejected(omitted, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(undefined, SerialActionKind.Open, "INVALID_ARGUMENT");
    }

    [Fact]
    public void StructuralValidationRejectsMalformedEnvelopeFacts()
    {
        SerialActionGrant grant = SerialActionFixtures.Grant();
        SerialActionEnvironment environment = SerialActionFixtures.Environment();

        SerialActionPreviewResult blankId = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(requestId: "  "), grant, environment);
        SerialActionPreviewResult longId = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(requestId: new string('r', 65)), grant, environment);
        SerialActionPreviewResult blankIdentity = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(identity: " "), grant, environment);
        SerialActionPreviewResult zeroDeviceGeneration = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(deviceGeneration: 0), grant, environment);
        SerialActionPreviewResult undefinedState = SerialActionPreview.Open(
            SerialActionFixtures.OpenRequest(state: (SerialActionRequestState)9), grant, environment);
        SerialActionGrant sessionGrant = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionPreviewResult zeroSessionGeneration = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest("hi", sessionGeneration: 0), sessionGrant, environment);
        SerialActionPreviewResult nullText = SerialActionPreview.SendText(
            SerialActionFixtures.SendRequest(null!), sessionGrant, environment);

        SerialActionFixtures.AssertRejected(blankId, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(longId, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(blankIdentity, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(zeroDeviceGeneration, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(undefinedState, SerialActionKind.Open, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(zeroSessionGeneration, SerialActionKind.SendText, "INVALID_ARGUMENT");
        SerialActionFixtures.AssertRejected(nullText, SerialActionKind.SendText, "INVALID_ARGUMENT");
    }

    private static string[] PropertyNames(JsonElement element) =>
        [.. element.EnumerateObject().Select(item => item.Name)];

    private static string[] PropertyNames(SerialActionPreviewResult result) =>
        PropertyNames(JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web));
}
