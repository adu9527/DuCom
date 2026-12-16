using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class SerialActionPolicyTests
{
    [Theory]
    [InlineData((int)SerialActionKind.Open)]
    [InlineData((int)SerialActionKind.Close)]
    [InlineData((int)SerialActionKind.SendText)]
    [InlineData((int)SerialActionKind.SendHex)]
    public void AWriteGrantBoundToTheSameTargetAuthorizesTheAction(int actionValue)
    {
        SerialActionKind action = (SerialActionKind)actionValue;
        int? sessionGeneration = action == SerialActionKind.Open ? null : SerialActionFixtures.SessionGeneration;

        string? code = SerialActionPolicy.Authorize(
            action,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            sessionGeneration,
            SerialActionFixtures.Grant(sessionGeneration: sessionGeneration),
            SerialActionFixtures.Now);

        Assert.Null(code);
    }

    [Theory]
    [InlineData((int)SerialActionKind.Open)]
    [InlineData((int)SerialActionKind.Close)]
    [InlineData((int)SerialActionKind.SendText)]
    [InlineData((int)SerialActionKind.SendHex)]
    public void AMissingGrantIsDeniedForEveryAction(int actionValue)
    {
        SerialActionKind action = (SerialActionKind)actionValue;
        int? sessionGeneration = action == SerialActionKind.Open ? null : SerialActionFixtures.SessionGeneration;

        string? code = SerialActionPolicy.Authorize(
            action,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            sessionGeneration,
            grant: null,
            SerialActionFixtures.Now);

        Assert.Equal("PERMISSION_DENIED", code);
    }

    [Theory]
    [InlineData((int)SerialActionGrantScope.Read)]
    [InlineData((int)SerialActionGrantScope.None)]
    public void ReadOrMissingScopeNeverAuthorizesASerialAction(int scopeValue)
    {
        SerialActionGrantScope scope = (SerialActionGrantScope)scopeValue;
        foreach (SerialActionKind action in SerialActionFixtures.AllActions)
        {
            int? sessionGeneration = action == SerialActionKind.Open ? null : SerialActionFixtures.SessionGeneration;

            string? code = SerialActionPolicy.Authorize(
                action,
                SerialActionFixtures.Target(),
                SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration,
                sessionGeneration,
                SerialActionFixtures.Grant(scope: scope, sessionGeneration: sessionGeneration),
                SerialActionFixtures.Now);

            Assert.Equal("PERMISSION_DENIED", code);
        }
    }

    [Theory]
    [InlineData((int)SerialActionKind.Open)]
    [InlineData((int)SerialActionKind.Close)]
    [InlineData((int)SerialActionKind.SendText)]
    [InlineData((int)SerialActionKind.SendHex)]
    public void ARevokedGrantIsDeniedForEveryAction(int actionValue)
    {
        SerialActionKind action = (SerialActionKind)actionValue;
        int? sessionGeneration = action == SerialActionKind.Open ? null : SerialActionFixtures.SessionGeneration;

        string? code = SerialActionPolicy.Authorize(
            action,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            sessionGeneration,
            SerialActionFixtures.Grant(sessionGeneration: sessionGeneration, revoked: true),
            SerialActionFixtures.Now);

        Assert.Equal("PERMISSION_DENIED", code);
    }

    public static IEnumerable<object[]> ExpiryOffsets()
    {
        yield return [1L, true];
        yield return [0L, false];
        yield return [-1L, false];
    }

    [Theory]
    [MemberData(nameof(ExpiryOffsets))]
    public void AGrantIsValidStrictlyBeforeItsExpiryInstant(long offsetTicks, bool allowed)
    {
        SerialActionGrant grant = SerialActionFixtures.Grant(
            sessionGeneration: SerialActionFixtures.SessionGeneration,
            expiresAt: SerialActionFixtures.Now.AddTicks(offsetTicks));

        string? code = SerialActionPolicy.Authorize(
            SerialActionKind.SendText,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            SerialActionFixtures.SessionGeneration,
            grant,
            SerialActionFixtures.Now);

        Assert.Equal(allowed, code is null);
        if (!allowed)
        {
            Assert.Equal("PERMISSION_DENIED", code);
        }
    }

    [Fact]
    public void AnActionOutsideTheGrantedSetIsDenied()
    {
        SerialActionGrant closeOnly = SerialActionFixtures.Grant(
            actions: [SerialActionKind.Close],
            sessionGeneration: SerialActionFixtures.SessionGeneration);

        Assert.Null(SerialActionPolicy.Authorize(
            SerialActionKind.Close,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            SerialActionFixtures.SessionGeneration,
            closeOnly,
            SerialActionFixtures.Now));

        Assert.Equal("PERMISSION_DENIED", SerialActionPolicy.Authorize(
            SerialActionKind.SendText,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            SerialActionFixtures.SessionGeneration,
            closeOnly,
            SerialActionFixtures.Now));
    }

    [Fact]
    public void TheGrantTargetPortIsComparedInCanonicalForm()
    {
        SerialActionGrant lowerCaseGrant = SerialActionFixtures.Grant(
            target: SerialActionFixtures.Target("com3"),
            sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionGrant upperCaseGrant = SerialActionFixtures.Grant(
            target: SerialActionFixtures.Target("COM3"),
            sessionGeneration: SerialActionFixtures.SessionGeneration);

        Assert.Null(SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target("COM3"), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, lowerCaseGrant, SerialActionFixtures.Now));

        Assert.Null(SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target("com3"), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, upperCaseGrant, SerialActionFixtures.Now));
    }

    [Fact]
    public void AGrantForAnotherPortOrAnotherPaneIsDenied()
    {
        SerialActionGrant otherPort = SerialActionFixtures.Grant(
            target: SerialActionFixtures.Target("COM4"),
            sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionGrant otherPane = SerialActionFixtures.Grant(
            target: SerialActionFixtures.Target(pane: SerialSnapshotPane.Right),
            sessionGeneration: SerialActionFixtures.SessionGeneration);

        Assert.Equal("PERMISSION_DENIED", SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, otherPort, SerialActionFixtures.Now));

        Assert.Equal("PERMISSION_DENIED", SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, otherPane, SerialActionFixtures.Now));
    }

    [Fact]
    public void AGrantBoundToAnotherDeviceOrGenerationIsDenied()
    {
        SerialActionGrant otherIdentity = SerialActionFixtures.Grant(
            identity: SerialActionFixtures.OtherIdentity,
            sessionGeneration: SerialActionFixtures.SessionGeneration);
        SerialActionGrant otherDeviceGeneration = SerialActionFixtures.Grant(
            deviceGeneration: SerialActionFixtures.DeviceGeneration + 1,
            sessionGeneration: SerialActionFixtures.SessionGeneration);

        Assert.Equal("PERMISSION_DENIED", SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, otherIdentity, SerialActionFixtures.Now));

        Assert.Equal("PERMISSION_DENIED", SerialActionPolicy.Authorize(
            SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, otherDeviceGeneration, SerialActionFixtures.Now));
    }

    [Fact]
    public void ASessionBoundGrantCannotAuthorizeAnOpen()
    {
        SerialActionGrant sessionBound = SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration);

        string? code = SerialActionPolicy.Authorize(
            SerialActionKind.Open,
            SerialActionFixtures.Target(),
            SerialActionFixtures.Identity,
            SerialActionFixtures.DeviceGeneration,
            sessionGeneration: null,
            sessionBound,
            SerialActionFixtures.Now);

        Assert.Equal("PERMISSION_DENIED", code);
    }

    [Fact]
    public void AStructurallyBrokenGrantIsDeniedInsteadOfThrowing()
    {
        SerialActionGrant noActions = SerialActionFixtures.Grant(nullActions: true);
        SerialActionGrant noTarget = SerialActionFixtures.Grant(nullTarget: true);
        SerialActionGrant unparsablePort = SerialActionFixtures.Grant(target: new SerialActionTarget("USB1", SerialSnapshotPane.Left));

        foreach (SerialActionGrant grant in new[] { noActions, noTarget, unparsablePort })
        {
            string? code = SerialActionPolicy.Authorize(
                SerialActionKind.Open,
                SerialActionFixtures.Target(),
                SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration,
                sessionGeneration: null,
                grant,
                SerialActionFixtures.Now);

            Assert.Equal("PERMISSION_DENIED", code);
        }
    }

    [Theory]
    [InlineData("OK", false)]
    [InlineData("REQUEST_IN_FLIGHT", false)]
    [InlineData("DUPLICATE_REQUEST", false)]
    [InlineData("RESULT_UNKNOWN", false)]
    [InlineData("PERMISSION_DENIED", true)]
    [InlineData("SESSION_BUSY", true)]
    [InlineData("PORT_LEASED", true)]
    [InlineData("LEASE_UNKNOWN", true)]
    [InlineData("SESSION_NOT_OPEN", true)]
    [InlineData("DEVICE_MISMATCH", true)]
    [InlineData("PAYLOAD_TOO_LARGE", true)]
    public void ARetryIsPermittedOnlyWhileNoWriteCanHaveBeenObserved(string code, bool permitted)
    {
        Assert.Equal(permitted, SerialActionPolicy.IsRetryPermitted(code));
    }

    [Theory]
    [InlineData((int)SerialActionLeaseOwnership.Free, null)]
    [InlineData((int)SerialActionLeaseOwnership.HeldByCaller, "PORT_LEASED")]
    [InlineData((int)SerialActionLeaseOwnership.HeldByOther, "PORT_LEASED")]
    [InlineData((int)SerialActionLeaseOwnership.Unknown, "LEASE_UNKNOWN")]
    [InlineData(9, "LEASE_UNKNOWN")]
    public void LeaseOwnershipIsClassifiedWithoutGuessing(int ownershipValue, string? code)
    {
        Assert.Equal(code, SerialActionPolicy.ClassifyLease((SerialActionLeaseOwnership)ownershipValue));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(9_600, true)]
    [InlineData(115_200, true)]
    [InlineData(921_600, true)]
    [InlineData(1_500_000, true)]
    [InlineData(4_000_000, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(4_000_001, false)]
    public void TheBaudRateRangeIsOneToOneThousandAndFourMillion(int baudRate, bool supported)
    {
        Assert.Equal(supported, SerialActionPolicy.IsBaudRateSupported(baudRate));
    }

    [Fact]
    public void EveryAuthorizationFailureUsesTheSameCode()
    {
        string?[] codes =
        [
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration, null, SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(scope: SerialActionGrantScope.Read, sessionGeneration: SerialActionFixtures.SessionGeneration), SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration, revoked: true), SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration, expiresAt: SerialActionFixtures.Now), SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(actions: [SerialActionKind.Close], sessionGeneration: SerialActionFixtures.SessionGeneration), SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target("COM9"), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(sessionGeneration: SerialActionFixtures.SessionGeneration), SerialActionFixtures.Now),
            SerialActionPolicy.Authorize(SerialActionKind.SendText, SerialActionFixtures.Target(), SerialActionFixtures.Identity,
                SerialActionFixtures.DeviceGeneration, SerialActionFixtures.SessionGeneration,
                SerialActionFixtures.Grant(identity: SerialActionFixtures.OtherIdentity, sessionGeneration: SerialActionFixtures.SessionGeneration), SerialActionFixtures.Now),
        ];

        Assert.All(codes, code => Assert.Equal("PERMISSION_DENIED", code));
        Assert.Single(codes.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public void PublishedCodesAreStableShapedAndDistinct()
    {
        string[] codes =
        [
            SerialActionCodes.Ok,
            SerialActionCodes.InvalidArgument,
            SerialActionCodes.PermissionDenied,
            SerialActionCodes.InvalidBaudRate,
            SerialActionCodes.InvalidMode,
            SerialActionCodes.InvalidNewline,
            SerialActionCodes.InputTooLong,
            SerialActionCodes.InvalidText,
            SerialActionCodes.InvalidHex,
            SerialActionCodes.PayloadEmpty,
            SerialActionCodes.PayloadTooLarge,
            SerialActionCodes.RequestInFlight,
            SerialActionCodes.DuplicateRequest,
            SerialActionCodes.ResultUnknown,
            SerialActionCodes.PortNotFound,
            SerialActionCodes.DeviceMismatch,
            SerialActionCodes.DeviceGenerationChanged,
            SerialActionCodes.AmbiguousSession,
            SerialActionCodes.SessionNotFound,
            SerialActionCodes.SessionNotOpen,
            SerialActionCodes.SessionAlreadyOpen,
            SerialActionCodes.SessionGenerationChanged,
            SerialActionCodes.LeaseUnknown,
            SerialActionCodes.PortLeased,
            SerialActionCodes.SessionBusy,
        ];

        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.Matches("^[A-Z][A-Z_]*$", code));
    }
}
