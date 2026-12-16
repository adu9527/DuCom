namespace DuCom.ViewModels;

/// <summary>
/// Stable codes for the simulated build-result decision. A code never implies that a real compiler,
/// downloader or burning tool ran; every decision is derived from caller-supplied synthetic facts.
/// </summary>
internal static class AbBuildDecisionCodes
{
    internal const string InvalidArgument = "INVALID_ARGUMENT";
    internal const string BuildNotStarted = "BUILD_NOT_STARTED";
    internal const string BuildRejected = "BUILD_REJECTED";
    internal const string BuildAwaitingConfirmation = "BUILD_AWAITING_CONFIRMATION";
    internal const string BuildInProgress = "BUILD_IN_PROGRESS";
    internal const string BuildFailed = "BUILD_FAILED";
    internal const string BuildCancelled = "BUILD_CANCELLED";
    internal const string BuildTimedOut = "BUILD_TIMED_OUT";
    internal const string BuildResultUnknown = "BUILD_RESULT_UNKNOWN";
    internal const string ArtifactMissing = "ARTIFACT_MISSING";
    internal const string ArtifactEmpty = "ARTIFACT_EMPTY";
    internal const string ArtifactOnlyStale = "ARTIFACT_ONLY_STALE";
    internal const string ArtifactTimestampOnly = "ARTIFACT_TIMESTAMP_ONLY";
    internal const string ArtifactDigestChanged = "ARTIFACT_DIGEST_CHANGED";
    internal const string TargetMismatch = "TARGET_MISMATCH";
    internal const string StaleGeneration = "RESULT_STALE_GENERATION";
    internal const string BuildSucceededSimulated = "BUILD_SUCCEEDED_SIMULATED";
}

/// <summary>Pre-run disposition supplied by the simulated host.</summary>
internal enum AbBuildRequestDisposition
{
    NotRequested,
    Rejected,
    AwaitingConfirmation,
    ApprovedSimulated,
}

/// <summary>Run state observed at the start and at the end of one simulated task.</summary>
internal enum AbBuildRunState
{
    NotStarted,
    Running,
    Completed,
    Failed,
    Cancelled,
    TimedOut,
    Unknown,
}

/// <summary>
/// Primary decision state. <see cref="DigestChanged"/> is deliberately distinct from
/// <see cref="SucceededSimulated"/>: changed content is evidence, not permission to report a build
/// success without a simulated output claim that matches the observed artifact.
/// </summary>
internal enum AbBuildDecisionState
{
    InvalidInput,
    NotStarted,
    Rejected,
    AwaitingConfirmation,
    InProgress,
    Failed,
    Cancelled,
    TimedOut,
    Unknown,
    ArtifactMissing,
    ArtifactEmpty,
    OnlyStaleArtifact,
    TimestampOnly,
    DigestChanged,
    TargetMismatch,
    StaleGeneration,
    SucceededSimulated,
}

/// <summary>Artifact evidence used by the decision. It is never a download or release verdict.</summary>
internal enum AbArtifactEvidence
{
    NotApplicable,
    Unverifiable,
    Missing,
    Empty,
    OnlyStale,
    TimestampOnly,
    DigestChanged,
    SizeChanged,
    NewArtifact,
}

/// <summary>
/// Synthetic artifact metadata. <see cref="ContentDigest"/> is a 64-character SHA-256-style hex
/// digest supplied by the caller; this type never reads a file or computes a digest.
/// </summary>
internal sealed record AbArtifactMetadata(
    bool Exists,
    string? TargetName,
    long? SizeBytes,
    string? ContentDigest,
    DateTimeOffset? ModifiedAt);

/// <summary>
/// One simulated build result envelope. Task and result generations make late results from another
/// task explicit; target names are exact identifiers, never UI-selected fallbacks.
/// </summary>
internal sealed record AbBuildDecisionRequest(
    int TaskGeneration,
    int ResultGeneration,
    string TargetName,
    AbBuildRequestDisposition Disposition,
    AbBuildRunState StartState,
    AbBuildRunState EndState,
    int? ExitCode,
    bool CancellationRequested,
    bool CancellationConfirmed,
    bool TimedOut,
    AbArtifactMetadata? BeforeArtifact,
    AbArtifactMetadata? AfterArtifact,
    string? SimulatedDigest,
    long? SimulatedSizeBytes);

/// <summary>
/// Immutable decision. It carries no process, command line, script, port or burning instruction and
/// never asserts that a download happened. <see cref="CanReportBuildSucceededSimulated"/> is true only
/// for <see cref="AbBuildDecisionState.SucceededSimulated"/> and is still a simulation-only claim.
/// </summary>
internal sealed record AbBuildDecisionResult(
    string Code,
    AbBuildDecisionState State,
    AbArtifactEvidence ArtifactEvidence,
    bool IsTerminal,
    bool AppliesToTask,
    bool AutomaticRetryPermitted,
    bool CanReportBuildSucceededSimulated,
    bool DownloadOutcomeInferred,
    int TaskGeneration,
    int ResultGeneration,
    string? TargetName,
    bool SimulationOnly,
    bool RequiresManualReview);

/// <summary>
/// Pure build-result decision function. It starts no process, reads no file, creates no command line
/// and never retries. A zero exit code alone is not success; a late event never overrides a confirmed
/// cancellation or a timeout; content change never proves a download.
/// </summary>
internal static class AbBuildDecision
{
    internal const int MaxTargetNameLength = 128;
    internal const int DigestLength = 64;

    internal static AbBuildDecisionResult Evaluate(AbBuildDecisionRequest? request)
    {
        if (request is null)
        {
            return Invalid(null, 0, 0);
        }

        if (!IsSafeTargetName(request.TargetName))
        {
            return Invalid(null, request.TaskGeneration, request.ResultGeneration);
        }

        if (request.TaskGeneration < 1
            || request.ResultGeneration < 1
            || !IsValidDisposition(request.Disposition)
            || !IsValidRunState(request.StartState)
            || !IsValidRunState(request.EndState)
            || !IsValidSize(request.SimulatedSizeBytes)
            || !IsValidDigest(request.SimulatedDigest)
            || ValidateSnapshot(request.BeforeArtifact) is not null
            || ValidateSnapshot(request.AfterArtifact) is not null)
        {
            return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
        }

        // Pre-run dispositions are task context, not a late result. They are decided before the
        // generation gate so a rejected or never-requested task cannot acquire run evidence.
        if (request.Disposition is not AbBuildRequestDisposition.ApprovedSimulated)
        {
            if (request.StartState != AbBuildRunState.NotStarted
                || request.EndState != AbBuildRunState.NotStarted
                || request.ExitCode is not null
                || request.CancellationRequested
                || request.CancellationConfirmed
                || request.TimedOut)
            {
                return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
            }

            return request.Disposition switch
            {
                AbBuildRequestDisposition.NotRequested => Create(
                    AbBuildDecisionCodes.BuildNotStarted,
                    AbBuildDecisionState.NotStarted,
                    AbArtifactEvidence.NotApplicable,
                    isTerminal: true,
                    appliesToTask: true,
                    request.TaskGeneration,
                    request.ResultGeneration,
                    request.TargetName),
                AbBuildRequestDisposition.Rejected => Create(
                    AbBuildDecisionCodes.BuildRejected,
                    AbBuildDecisionState.Rejected,
                    AbArtifactEvidence.NotApplicable,
                    isTerminal: true,
                    appliesToTask: true,
                    request.TaskGeneration,
                    request.ResultGeneration,
                    request.TargetName),
                AbBuildRequestDisposition.AwaitingConfirmation => Create(
                    AbBuildDecisionCodes.BuildAwaitingConfirmation,
                    AbBuildDecisionState.AwaitingConfirmation,
                    AbArtifactEvidence.NotApplicable,
                    isTerminal: false,
                    appliesToTask: true,
                    request.TaskGeneration,
                    request.ResultGeneration,
                    request.TargetName),
                _ => Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration),
            };
        }

        if (request.StartState is not (AbBuildRunState.NotStarted or AbBuildRunState.Running))
        {
            return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
        }

        if (request.StartState == AbBuildRunState.Running && request.EndState == AbBuildRunState.NotStarted)
        {
            return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
        }

        if (request.EndState is AbBuildRunState.NotStarted or AbBuildRunState.Running
            && request.ExitCode is not null)
        {
            return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
        }

        // Any result from another task generation is discarded before it can flip a terminal state.
        if (request.ResultGeneration != request.TaskGeneration)
        {
            return Create(
                AbBuildDecisionCodes.StaleGeneration,
                AbBuildDecisionState.StaleGeneration,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: false,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        // A confirmed cancellation is terminal even when a late completion carries exit code 0.
        if (request.CancellationConfirmed)
        {
            return Create(
                AbBuildDecisionCodes.BuildCancelled,
                AbBuildDecisionState.Cancelled,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        // Timeout is a terminal unknown result, not a failure and not a licence to retry or accept a
        // late success. It is evaluated before an unconfirmed cancellation.
        if (request.TimedOut || request.EndState == AbBuildRunState.TimedOut)
        {
            return Create(
                AbBuildDecisionCodes.BuildTimedOut,
                AbBuildDecisionState.TimedOut,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        // A cancellation that was requested but not confirmed is not a cancellation. If the run
        // appears completed, the attribution is ambiguous and must remain unknown.
        if (request.EndState == AbBuildRunState.Cancelled)
        {
            return Create(
                AbBuildDecisionCodes.BuildResultUnknown,
                AbBuildDecisionState.Unknown,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        if (request.CancellationRequested && request.EndState == AbBuildRunState.Completed)
        {
            return Create(
                AbBuildDecisionCodes.BuildResultUnknown,
                AbBuildDecisionState.Unknown,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        return request.EndState switch
        {
            AbBuildRunState.NotStarted => Create(
                AbBuildDecisionCodes.BuildNotStarted,
                AbBuildDecisionState.NotStarted,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName),
            AbBuildRunState.Running => Create(
                AbBuildDecisionCodes.BuildInProgress,
                AbBuildDecisionState.InProgress,
                AbArtifactEvidence.NotApplicable,
                isTerminal: false,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName),
            AbBuildRunState.Failed => Create(
                AbBuildDecisionCodes.BuildFailed,
                AbBuildDecisionState.Failed,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName),
            AbBuildRunState.Unknown => Create(
                AbBuildDecisionCodes.BuildResultUnknown,
                AbBuildDecisionState.Unknown,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName),
            AbBuildRunState.Completed => EvaluateCompleted(request),
            _ => Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration),
        };
    }

    private static AbBuildDecisionResult EvaluateCompleted(AbBuildDecisionRequest request)
    {
        // A completed state without an observed exit code is not success.
        if (request.ExitCode is null)
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, AbArtifactEvidence.Unverifiable);
        }

        if (request.ExitCode != 0)
        {
            return Create(
                AbBuildDecisionCodes.BuildFailed,
                AbBuildDecisionState.Failed,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        AbArtifactMetadata? after = request.AfterArtifact;
        if (after is null)
        {
            // The artifact was not observed at all; that is not the same as "the file is absent".
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, AbArtifactEvidence.Unverifiable);
        }

        if (!after.Exists)
        {
            return Create(
                AbBuildDecisionCodes.ArtifactMissing,
                AbBuildDecisionState.ArtifactMissing,
                AbArtifactEvidence.Missing,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        AbArtifactMetadata? before = request.BeforeArtifact;
        if (before is null)
        {
            // Without a pre-build snapshot there is no baseline, so freshness cannot be proven.
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, AbArtifactEvidence.Unverifiable);
        }

        // Target attribution must be exact. An absent label is not proof that the artifact belongs
        // to the requested target.
        if (!string.Equals(after.TargetName, request.TargetName, StringComparison.Ordinal)
            || before.Exists && !string.Equals(before.TargetName, request.TargetName, StringComparison.Ordinal))
        {
            return Create(
                AbBuildDecisionCodes.TargetMismatch,
                AbBuildDecisionState.TargetMismatch,
                AbArtifactEvidence.NotApplicable,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        if (after.SizeBytes is null)
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, AbArtifactEvidence.Unverifiable);
        }

        if (after.SizeBytes == 0)
        {
            return Create(
                AbBuildDecisionCodes.ArtifactEmpty,
                AbBuildDecisionState.ArtifactEmpty,
                AbArtifactEvidence.Empty,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        if (before.Exists && before.SizeBytes is null)
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, AbArtifactEvidence.Unverifiable);
        }

        if (before.Exists
            && before.ContentDigest is not null
            && after.ContentDigest is not null
            && string.Equals(before.ContentDigest, after.ContentDigest, StringComparison.OrdinalIgnoreCase)
            && before.SizeBytes != after.SizeBytes)
        {
            // A content hash cannot be identical for two different sizes.
            return Invalid(request.TargetName, request.TaskGeneration, request.ResultGeneration);
        }

        AbArtifactEvidence evidence;
        bool contentChanged;

        if (!before.Exists)
        {
            evidence = AbArtifactEvidence.NewArtifact;
            contentChanged = true;
        }
        else if (before.ContentDigest is not null && after.ContentDigest is not null)
        {
            if (!string.Equals(before.ContentDigest, after.ContentDigest, StringComparison.OrdinalIgnoreCase))
            {
                evidence = AbArtifactEvidence.DigestChanged;
                contentChanged = true;
            }
            else if (TimestampChanged(before, after))
            {
                evidence = AbArtifactEvidence.TimestampOnly;
                contentChanged = false;
            }
            else
            {
                evidence = AbArtifactEvidence.OnlyStale;
                contentChanged = false;
            }
        }
        else if (before.SizeBytes != after.SizeBytes)
        {
            // Size-only change is not enough to bind the artifact to this build.
            evidence = AbArtifactEvidence.SizeChanged;
            contentChanged = false;
        }
        else if (TimestampChanged(before, after))
        {
            evidence = AbArtifactEvidence.TimestampOnly;
            contentChanged = false;
        }
        else
        {
            evidence = AbArtifactEvidence.OnlyStale;
            contentChanged = false;
        }

        if (evidence == AbArtifactEvidence.OnlyStale)
        {
            return Create(
                AbBuildDecisionCodes.ArtifactOnlyStale,
                AbBuildDecisionState.OnlyStaleArtifact,
                evidence,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        if (evidence == AbArtifactEvidence.TimestampOnly)
        {
            return Create(
                AbBuildDecisionCodes.ArtifactTimestampOnly,
                AbBuildDecisionState.TimestampOnly,
                evidence,
                isTerminal: true,
                appliesToTask: true,
                request.TaskGeneration,
                request.ResultGeneration,
                request.TargetName);
        }

        if (!contentChanged)
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, evidence);
        }

        bool hasClaim = request.SimulatedDigest is not null || request.SimulatedSizeBytes is not null;
        if (!hasClaim)
        {
            // Content changed, but no simulated output claim ties it to this build. DigestChanged is a
            // distinct observation, not a success.
            if (evidence == AbArtifactEvidence.DigestChanged)
            {
                return Create(
                    AbBuildDecisionCodes.ArtifactDigestChanged,
                    AbBuildDecisionState.DigestChanged,
                    evidence,
                    isTerminal: true,
                    appliesToTask: true,
                    request.TaskGeneration,
                    request.ResultGeneration,
                    request.TargetName);
            }

            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, evidence);
        }

        if (request.SimulatedDigest is not null
            && (after.ContentDigest is null
                || !string.Equals(after.ContentDigest, request.SimulatedDigest, StringComparison.OrdinalIgnoreCase)))
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, evidence);
        }

        if (request.SimulatedSizeBytes is not null && after.SizeBytes != request.SimulatedSizeBytes)
        {
            return Unknown(request, AbBuildDecisionCodes.BuildResultUnknown, evidence);
        }

        return Create(
            AbBuildDecisionCodes.BuildSucceededSimulated,
            AbBuildDecisionState.SucceededSimulated,
            evidence,
            isTerminal: true,
            appliesToTask: true,
            request.TaskGeneration,
            request.ResultGeneration,
            request.TargetName);
    }

    private static bool TimestampChanged(AbArtifactMetadata before, AbArtifactMetadata after) =>
        before.ModifiedAt is { } beforeTime
        && after.ModifiedAt is { } afterTime
        && beforeTime != afterTime;

    private static AbBuildDecisionResult Unknown(
        AbBuildDecisionRequest request,
        string code,
        AbArtifactEvidence evidence) =>
        Create(
            code,
            AbBuildDecisionState.Unknown,
            evidence,
            isTerminal: true,
            appliesToTask: true,
            request.TaskGeneration,
            request.ResultGeneration,
            request.TargetName);

    private static AbBuildDecisionResult Invalid(string? targetName, int taskGeneration, int resultGeneration) =>
        new(
            AbBuildDecisionCodes.InvalidArgument,
            AbBuildDecisionState.InvalidInput,
            AbArtifactEvidence.NotApplicable,
            IsTerminal: true,
            AppliesToTask: false,
            AutomaticRetryPermitted: false,
            CanReportBuildSucceededSimulated: false,
            DownloadOutcomeInferred: false,
            TaskGeneration: taskGeneration,
            ResultGeneration: resultGeneration,
            TargetName: targetName,
            SimulationOnly: true,
            RequiresManualReview: true);

    private static AbBuildDecisionResult Create(
        string code,
        AbBuildDecisionState state,
        AbArtifactEvidence evidence,
        bool isTerminal,
        bool appliesToTask,
        int taskGeneration,
        int resultGeneration,
        string? targetName) =>
        new(
            code,
            state,
            evidence,
            isTerminal,
            appliesToTask,
            // No build decision authorizes an automatic retry. A retry needs a new explicit user
            // request and a new task generation.
            AutomaticRetryPermitted: false,
            CanReportBuildSucceededSimulated: state == AbBuildDecisionState.SucceededSimulated,
            DownloadOutcomeInferred: false,
            taskGeneration,
            resultGeneration,
            targetName,
            SimulationOnly: true,
            RequiresManualReview: true);

    private static string? ValidateSnapshot(AbArtifactMetadata? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (snapshot.TargetName is not null && !IsSafeTargetName(snapshot.TargetName))
        {
            return AbBuildDecisionCodes.InvalidArgument;
        }

        if (!IsValidSize(snapshot.SizeBytes) || !IsValidDigest(snapshot.ContentDigest))
        {
            return AbBuildDecisionCodes.InvalidArgument;
        }

        if (!snapshot.Exists
            && (snapshot.SizeBytes is not null
                || snapshot.ContentDigest is not null
                || snapshot.ModifiedAt is not null))
        {
            return AbBuildDecisionCodes.InvalidArgument;
        }

        return null;
    }

    private static bool IsValidDisposition(AbBuildRequestDisposition disposition) =>
        disposition is AbBuildRequestDisposition.NotRequested
            or AbBuildRequestDisposition.Rejected
            or AbBuildRequestDisposition.AwaitingConfirmation
            or AbBuildRequestDisposition.ApprovedSimulated;

    private static bool IsValidRunState(AbBuildRunState state) =>
        state is AbBuildRunState.NotStarted
            or AbBuildRunState.Running
            or AbBuildRunState.Completed
            or AbBuildRunState.Failed
            or AbBuildRunState.Cancelled
            or AbBuildRunState.TimedOut
            or AbBuildRunState.Unknown;

    private static bool IsValidSize(long? size) => size is null or >= 0;

    private static bool IsValidDigest(string? digest)
    {
        if (digest is null)
        {
            return true;
        }

        if (digest.Length != DigestLength)
        {
            return false;
        }

        foreach (char character in digest)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeTargetName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTargetNameLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || string.Equals(value, ".", StringComparison.Ordinal)
            || string.Equals(value, "..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || character is '\\' or '/' or ':')
            {
                return false;
            }
        }

        return true;
    }
}
