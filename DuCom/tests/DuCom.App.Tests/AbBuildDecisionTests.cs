using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbBuildDecisionTests
{
    private static readonly string DigestA = new('a', 64);
    private static readonly string DigestB = new('b', 64);
    private static readonly string DigestC = new('c', 64);
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddSeconds(1);

    [Fact]
    public void NotRequestedReturnsNotStarted()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            disposition: AbBuildRequestDisposition.NotRequested,
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("BUILD_NOT_STARTED", result.Code);
        Assert.Equal(AbBuildDecisionState.NotStarted, result.State);
        Assert.True(result.IsTerminal);
        Assert.True(result.AppliesToTask);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void RejectedReturnsRejected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            disposition: AbBuildRequestDisposition.Rejected,
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("BUILD_REJECTED", result.Code);
        Assert.Equal(AbBuildDecisionState.Rejected, result.State);
        Assert.True(result.IsTerminal);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void AwaitingConfirmationIsNotTerminal()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            disposition: AbBuildRequestDisposition.AwaitingConfirmation,
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("BUILD_AWAITING_CONFIRMATION", result.Code);
        Assert.Equal(AbBuildDecisionState.AwaitingConfirmation, result.State);
        Assert.False(result.IsTerminal);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void ApprovedButNotStartedReturnsNotStarted()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("BUILD_NOT_STARTED", result.Code);
        Assert.Equal(AbBuildDecisionState.NotStarted, result.State);
    }

    [Fact]
    public void RunningReturnsInProgress()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Running,
            exitCode: null));

        Assert.Equal("BUILD_IN_PROGRESS", result.Code);
        Assert.Equal(AbBuildDecisionState.InProgress, result.State);
        Assert.False(result.IsTerminal);
    }

    [Fact]
    public void FailedEndStateReturnsFailedEvenWithFreshArtifact()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Failed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB)));

        Assert.Equal("BUILD_FAILED", result.Code);
        Assert.Equal(AbBuildDecisionState.Failed, result.State);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void NonZeroExitCodeReturnsFailedEvenWithFreshArtifact()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 2,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_FAILED", result.Code);
        Assert.Equal(AbBuildDecisionState.Failed, result.State);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void ConfirmedCancellationOverridesLateSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            cancelRequested: true,
            cancelConfirmed: true,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_CANCELLED", result.Code);
        Assert.Equal(AbBuildDecisionState.Cancelled, result.State);
        Assert.True(result.IsTerminal);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void CancellationRequestedWithoutConfirmationReturnsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            cancelRequested: true,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void UnconfirmedCancellationWithCompletedFailureIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 1,
            cancelRequested: true));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void CancelledEndStateWithoutConfirmationReturnsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Cancelled,
            exitCode: null,
            cancelRequested: true));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void TimeoutOverridesLateSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            timedOut: true,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_TIMED_OUT", result.Code);
        Assert.Equal(AbBuildDecisionState.TimedOut, result.State);
        Assert.True(result.IsTerminal);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void TimedOutEndStateReturnsTimedOut()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.TimedOut,
            exitCode: null));

        Assert.Equal("BUILD_TIMED_OUT", result.Code);
        Assert.Equal(AbBuildDecisionState.TimedOut, result.State);
    }

    [Fact]
    public void ConfirmedCancellationWinsOverFailure()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Failed,
            exitCode: 1,
            cancelRequested: true,
            cancelConfirmed: true));

        Assert.Equal("BUILD_CANCELLED", result.Code);
        Assert.Equal(AbBuildDecisionState.Cancelled, result.State);
    }

    [Fact]
    public void TimeoutWinsOverFailedEndState()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Failed,
            exitCode: 1,
            timedOut: true));

        Assert.Equal("BUILD_TIMED_OUT", result.Code);
        Assert.Equal(AbBuildDecisionState.TimedOut, result.State);
    }

    [Fact]
    public void TimeoutAndConfirmedCancellationPrefersCancellation()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            cancelRequested: true,
            cancelConfirmed: true,
            timedOut: true));

        Assert.Equal("BUILD_CANCELLED", result.Code);
        Assert.Equal(AbBuildDecisionState.Cancelled, result.State);
    }

    [Fact]
    public void UnknownEndStateReturnsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Unknown,
            exitCode: null));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void MissingAfterObservationIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: null));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.Equal(AbArtifactEvidence.Unverifiable, result.ArtifactEvidence);
    }

    [Fact]
    public void MissingArtifactReturnsArtifactMissing()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Missing()));

        Assert.Equal("ARTIFACT_MISSING", result.Code);
        Assert.Equal(AbBuildDecisionState.ArtifactMissing, result.State);
        Assert.Equal(AbArtifactEvidence.Missing, result.ArtifactEvidence);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void EmptyArtifactReturnsArtifactEmpty()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(size: 0, digest: DigestB)));

        Assert.Equal("ARTIFACT_EMPTY", result.Code);
        Assert.Equal(AbBuildDecisionState.ArtifactEmpty, result.State);
        Assert.Equal(AbArtifactEvidence.Empty, result.ArtifactEvidence);
    }

    [Fact]
    public void OnlyStaleArtifactIsDetected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, modified: T0),
            after: Artifact(digest: DigestA, modified: T0)));

        Assert.Equal("ARTIFACT_ONLY_STALE", result.Code);
        Assert.Equal(AbBuildDecisionState.OnlyStaleArtifact, result.State);
        Assert.Equal(AbArtifactEvidence.OnlyStale, result.ArtifactEvidence);
    }

    [Fact]
    public void TimestampOnlyIsDetected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, modified: T0),
            after: Artifact(digest: DigestA, modified: T1)));

        Assert.Equal("ARTIFACT_TIMESTAMP_ONLY", result.Code);
        Assert.Equal(AbBuildDecisionState.TimestampOnly, result.State);
        Assert.Equal(AbArtifactEvidence.TimestampOnly, result.ArtifactEvidence);
    }

    [Fact]
    public void DigestChangedWithoutClaimIsNotSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB)));

        Assert.Equal("ARTIFACT_DIGEST_CHANGED", result.Code);
        Assert.Equal(AbBuildDecisionState.DigestChanged, result.State);
        Assert.Equal(AbArtifactEvidence.DigestChanged, result.ArtifactEvidence);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void RunningStartWithValidResultSucceedsSimulated()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            start: AbBuildRunState.Running,
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_SUCCEEDED_SIMULATED", result.Code);
        Assert.Equal(AbBuildDecisionState.SucceededSimulated, result.State);
    }

    [Fact]
    public void DigestChangedWithMatchingClaimSucceedsSimulated()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_SUCCEEDED_SIMULATED", result.Code);
        Assert.Equal(AbBuildDecisionState.SucceededSimulated, result.State);
        Assert.Equal(AbArtifactEvidence.DigestChanged, result.ArtifactEvidence);
        Assert.True(result.CanReportBuildSucceededSimulated);
        Assert.False(result.DownloadOutcomeInferred);
    }

    [Fact]
    public void DigestChangedWithMismatchedDigestClaimIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestC,
            simulatedSize: 1024));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void DigestChangedWithMismatchedSizeClaimIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 999));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void ContentUnchangedCannotSucceedEvenWithMatchingClaim()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, modified: T0),
            after: Artifact(digest: DigestA, modified: T0),
            simulatedDigest: DigestA,
            simulatedSize: 1024));

        Assert.Equal("ARTIFACT_ONLY_STALE", result.Code);
        Assert.Equal(AbBuildDecisionState.OnlyStaleArtifact, result.State);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void TimestampOnlyCannotSucceedEvenWithMatchingClaim()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, modified: T0),
            after: Artifact(digest: DigestA, modified: T1),
            simulatedDigest: DigestA,
            simulatedSize: 1024));

        Assert.Equal("ARTIFACT_TIMESTAMP_ONLY", result.Code);
        Assert.Equal(AbBuildDecisionState.TimestampOnly, result.State);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void TargetMismatchIsDetected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB, target: "other")));

        Assert.Equal("TARGET_MISMATCH", result.Code);
        Assert.Equal(AbBuildDecisionState.TargetMismatch, result.State);
    }

    [Fact]
    public void MissingTargetAttributionIsTreatedAsMismatch()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB, target: null)));

        Assert.Equal("TARGET_MISMATCH", result.Code);
        Assert.Equal(AbBuildDecisionState.TargetMismatch, result.State);
    }

    [Fact]
    public void BeforeTargetMismatchIsDetected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, target: "other"),
            after: Artifact(digest: DigestB)));

        Assert.Equal("TARGET_MISMATCH", result.Code);
        Assert.Equal(AbBuildDecisionState.TargetMismatch, result.State);
    }

    [Fact]
    public void MissingBeforeTargetAttributionIsTreatedAsMismatch()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA, target: null),
            after: Artifact(digest: DigestB)));

        Assert.Equal("TARGET_MISMATCH", result.Code);
        Assert.Equal(AbBuildDecisionState.TargetMismatch, result.State);
    }

    [Fact]
    public void StaleGenerationIsRejected()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            taskGeneration: 7,
            resultGeneration: 6,
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("RESULT_STALE_GENERATION", result.Code);
        Assert.Equal(AbBuildDecisionState.StaleGeneration, result.State);
        Assert.True(result.IsTerminal);
        Assert.False(result.AppliesToTask);
        Assert.False(result.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void FutureGenerationIsAlsoStale()
    {
        AbBuildDecisionResult result = Evaluate(Request(taskGeneration: 7, resultGeneration: 8));

        Assert.Equal("RESULT_STALE_GENERATION", result.Code);
        Assert.Equal(AbBuildDecisionState.StaleGeneration, result.State);
        Assert.False(result.AppliesToTask);
    }

    [Fact]
    public void ExitZeroWithMissingArtifactIsNotSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Missing(),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("ARTIFACT_MISSING", result.Code);
        Assert.Equal(AbBuildDecisionState.ArtifactMissing, result.State);
    }

    [Fact]
    public void ExitZeroWithStaleArtifactIsNotSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestA),
            simulatedDigest: DigestA,
            simulatedSize: 1024));

        Assert.Equal("ARTIFACT_ONLY_STALE", result.Code);
        Assert.Equal(AbBuildDecisionState.OnlyStaleArtifact, result.State);
    }

    [Fact]
    public void ExitZeroWithNoBeforeSnapshotIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: null,
            after: Artifact(digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.Equal(AbArtifactEvidence.Unverifiable, result.ArtifactEvidence);
    }

    [Fact]
    public void ExitZeroWithNoExitCodeIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: null,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB)));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void FirstBuildWithMatchingClaimSucceedsSimulated()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Missing(),
            after: Artifact(digest: DigestB, size: 1024),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_SUCCEEDED_SIMULATED", result.Code);
        Assert.Equal(AbBuildDecisionState.SucceededSimulated, result.State);
        Assert.Equal(AbArtifactEvidence.NewArtifact, result.ArtifactEvidence);
    }

    [Fact]
    public void FirstBuildWithoutClaimIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Missing(),
            after: Artifact(digest: DigestB)));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.Equal(AbArtifactEvidence.NewArtifact, result.ArtifactEvidence);
    }

    [Fact]
    public void SizeOnlyChangeIsNotEnoughForSuccess()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(size: 100, digest: null, modified: T0),
            after: Artifact(size: 200, digest: null, modified: T1),
            simulatedSize: 200));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.Equal(AbArtifactEvidence.SizeChanged, result.ArtifactEvidence);
    }

    [Fact]
    public void DigestClaimWithoutObservedDigestIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Missing(),
            after: Artifact(size: 1024, digest: null),
            simulatedDigest: DigestB));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
    }

    [Fact]
    public void InconsistentSameDigestDifferentSizeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(size: 100, digest: DigestA),
            after: Artifact(size: 200, digest: DigestA)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void InvalidTargetNameIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(target: "..\\app"));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
        Assert.Null(result.TargetName);
    }

    [Fact]
    public void InvalidGenerationIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(taskGeneration: 0));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void InvalidDigestIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(simulatedDigest: "not-a-digest"));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void NegativeSizeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(simulatedSize: -1));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void NonexistentSnapshotWithSizeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            before: new AbArtifactMetadata(false, "app", 10, null, null),
            after: Artifact(digest: DigestB)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void NonexistentAfterSnapshotWithSizeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            before: Artifact(digest: DigestA),
            after: new AbArtifactMetadata(false, "app", 10, null, null)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void InvalidSnapshotDigestIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            before: Artifact(digest: "short"),
            after: Artifact(digest: DigestB)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void InvalidSnapshotSizeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            before: Artifact(size: -1, digest: DigestA),
            after: Artifact(digest: DigestB)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void StartStateCannotRegress()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            start: AbBuildRunState.Running,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void StartStateCannotBeTerminal()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            start: AbBuildRunState.Failed,
            end: AbBuildRunState.Completed,
            exitCode: 0));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void PreRunDispositionWithRunEvidenceIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            disposition: AbBuildRequestDisposition.Rejected,
            end: AbBuildRunState.Completed,
            exitCode: 0));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void PreRunDispositionWithCancellationIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            disposition: AbBuildRequestDisposition.Rejected,
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null,
            cancelConfirmed: true));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void RunningWithExitCodeIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Running,
            exitCode: 0));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void CancellationRequestedButFailedRemainsFailed()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Failed,
            exitCode: 1,
            cancelRequested: true));

        Assert.Equal("BUILD_FAILED", result.Code);
        Assert.Equal(AbBuildDecisionState.Failed, result.State);
    }

    [Fact]
    public void CancellationRequestedButRunningIsInProgress()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Running,
            exitCode: null,
            cancelRequested: true));

        Assert.Equal("BUILD_IN_PROGRESS", result.Code);
        Assert.Equal(AbBuildDecisionState.InProgress, result.State);
        Assert.False(result.IsTerminal);
    }

    [Fact]
    public void UnknownArtifactSizeIsUnknown()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(size: null, digest: DigestB)));

        Assert.Equal("BUILD_RESULT_UNKNOWN", result.Code);
        Assert.Equal(AbBuildDecisionState.Unknown, result.State);
        Assert.Equal(AbArtifactEvidence.Unverifiable, result.ArtifactEvidence);
    }

    [Fact]
    public void EmptyArtifactWinsOverMatchingClaim()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(size: 0, digest: DigestB),
            simulatedDigest: DigestB,
            simulatedSize: 0));

        Assert.Equal("ARTIFACT_EMPTY", result.Code);
        Assert.Equal(AbBuildDecisionState.ArtifactEmpty, result.State);
    }

    [Fact]
    public void DigestComparisonIsCaseInsensitive()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            end: AbBuildRunState.Completed,
            exitCode: 0,
            before: Artifact(digest: DigestA),
            after: Artifact(digest: DigestB.ToUpperInvariant()),
            simulatedDigest: DigestB,
            simulatedSize: 1024));

        Assert.Equal("BUILD_SUCCEEDED_SIMULATED", result.Code);
        Assert.Equal(AbBuildDecisionState.SucceededSimulated, result.State);
    }

    [Fact]
    public void StaleGenerationDoesNotOverrideConfirmedCancellation()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            taskGeneration: 7,
            resultGeneration: 6,
            end: AbBuildRunState.Completed,
            exitCode: 0,
            cancelRequested: true,
            cancelConfirmed: true));

        Assert.Equal("RESULT_STALE_GENERATION", result.Code);
        Assert.Equal(AbBuildDecisionState.StaleGeneration, result.State);
    }

    [Fact]
    public void PreRunDispositionIgnoresGenerationMismatch()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            taskGeneration: 7,
            resultGeneration: 6,
            disposition: AbBuildRequestDisposition.Rejected,
            start: AbBuildRunState.NotStarted,
            end: AbBuildRunState.NotStarted,
            exitCode: null));

        Assert.Equal("BUILD_REJECTED", result.Code);
        Assert.Equal(AbBuildDecisionState.Rejected, result.State);
    }

    [Fact]
    public void InvalidSnapshotTargetNameIsInvalid()
    {
        AbBuildDecisionResult result = Evaluate(Request(
            before: Artifact(digest: DigestA, target: "..\\app"),
            after: Artifact(digest: DigestB)));

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
    }

    [Fact]
    public void NullRequestIsInvalid()
    {
        AbBuildDecisionResult result = AbBuildDecision.Evaluate(null);

        Assert.Equal("INVALID_ARGUMENT", result.Code);
        Assert.Equal(AbBuildDecisionState.InvalidInput, result.State);
        Assert.True(result.SimulationOnly);
        Assert.True(result.RequiresManualReview);
    }

    [Fact]
    public void RepresentativeDecisionsNeverInferDownloadOrAutomaticRetry()
    {
        AbBuildDecisionResult[] decisions =
        [
            Evaluate(Request(disposition: AbBuildRequestDisposition.NotRequested, start: AbBuildRunState.NotStarted, end: AbBuildRunState.NotStarted, exitCode: null)),
            Evaluate(Request(disposition: AbBuildRequestDisposition.Rejected, start: AbBuildRunState.NotStarted, end: AbBuildRunState.NotStarted, exitCode: null)),
            Evaluate(Request(end: AbBuildRunState.Running, exitCode: null)),
            Evaluate(Request(end: AbBuildRunState.Failed, exitCode: 1)),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, cancelConfirmed: true)),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, timedOut: true)),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, before: Artifact(digest: DigestA), after: Missing())),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, before: Artifact(digest: DigestA), after: Artifact(digest: DigestA))),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, before: Artifact(digest: DigestA), after: Artifact(digest: DigestB))),
            Evaluate(Request(end: AbBuildRunState.Completed, exitCode: 0, before: Artifact(digest: DigestA), after: Artifact(digest: DigestB), simulatedDigest: DigestB)),
        ];

        foreach (AbBuildDecisionResult decision in decisions)
        {
            Assert.False(decision.DownloadOutcomeInferred);
            Assert.False(decision.AutomaticRetryPermitted);
            Assert.True(decision.SimulationOnly);
            Assert.True(decision.RequiresManualReview);
        }
    }

    private static AbBuildDecisionResult Evaluate(AbBuildDecisionRequest request) =>
        AbBuildDecision.Evaluate(request);

    private static AbBuildDecisionRequest Request(
        int taskGeneration = 1,
        int resultGeneration = 1,
        string target = "app",
        AbBuildRequestDisposition disposition = AbBuildRequestDisposition.ApprovedSimulated,
        AbBuildRunState start = AbBuildRunState.NotStarted,
        AbBuildRunState end = AbBuildRunState.Completed,
        int? exitCode = 0,
        bool cancelRequested = false,
        bool cancelConfirmed = false,
        bool timedOut = false,
        AbArtifactMetadata? before = null,
        AbArtifactMetadata? after = null,
        string? simulatedDigest = null,
        long? simulatedSize = null) =>
        new(
            taskGeneration,
            resultGeneration,
            target,
            disposition,
            start,
            end,
            exitCode,
            cancelRequested,
            cancelConfirmed,
            timedOut,
            before,
            after,
            simulatedDigest,
            simulatedSize);

    private static AbArtifactMetadata Artifact(
        long? size = 1024,
        string? digest = null,
        DateTimeOffset? modified = null,
        string? target = "app") =>
        new(true, target, size, digest, modified ?? T0);

    private static AbArtifactMetadata Missing(string? target = "app") =>
        new(false, target, null, null, null);
}
