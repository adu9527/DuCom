namespace DuCom.ViewModels;

internal sealed record AbSimulationKey(Guid Id, int Generation, string Target, string Output);
internal enum AbSimulationPhase { AwaitingReview, Rejected, Running, CancellationPending, Finished }
internal sealed record AbSimulationSnapshot(AbSimulationKey Key, AbSimulationPhase Phase,
    bool CancellationRequested, AbBuildDecisionResult? Result)
{
    internal bool SimulationOnly => true;
    internal bool IsTerminal => Phase is AbSimulationPhase.Finished or AbSimulationPhase.Rejected;
}

// One bounded slot, no worker/process/timer. A read or event advances the monotonic deadline.
// Only the coordinator holds the plan and can supply approval, baseline or cancellation evidence.
internal sealed class AbSimulationCoordinator(TimeProvider clock)
{
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly object _gate = new();
    private AbBuildPlan? _plan;
    private AbSimulationSnapshot? _current;
    private AbArtifactMetadata? _before;
    private long _started;
    private TimeSpan _budget;

    internal AbSimulationSnapshot? Schedule(string xml, string target, AbArtifactMetadata before, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(budget, TimeSpan.Zero);
        lock (_gate)
        {
            Tick();
            if (_current is { IsTerminal: false }) return null;
            var plan = new AbBuildPlan(xml, target, checked((_plan?.Generation ?? 0) + 1));
            if (!plan.AllowsSimulation) return null;
            var key = new AbSimulationKey(plan.Id, plan.Generation, plan.Inspection.TargetName!, plan.Inspection.OutputRelativePath!);
            if (before.TargetName is not null && before.TargetName != key.Target) return null;
            if (before.Exists && (before.TargetName is null || before.ContentDigest is null || before.SizeBytes is null)) return null;
            var check = AbBuildDecision.Evaluate(new(key.Generation, key.Generation, key.Target,
                AbBuildRequestDisposition.AwaitingConfirmation, AbBuildRunState.NotStarted, AbBuildRunState.NotStarted,
                null, false, false, false, before, null, null, null));
            if (!check.AppliesToTask) return null;
            _before = before;
            _budget = budget;
            _plan = plan;
            return _current = new(key, AbSimulationPhase.AwaitingReview, false, null);
        }
    }

    internal AbSimulationSnapshot? Read()
    {
        lock (_gate) { Tick(); return _current; }
    }

    internal bool Review(AbSimulationKey key, bool approved)
    {
        lock (_gate)
        {
            if (_current is not { Phase: AbSimulationPhase.AwaitingReview } s || key != s.Key) return false;
            _started = _clock.GetTimestamp();
            _current = s with { Phase = approved ? AbSimulationPhase.Running : AbSimulationPhase.Rejected };
            return true;
        }
    }

    internal bool RequestCancellation(AbSimulationKey key)
    {
        lock (_gate)
        {
            Tick();
            if (_current is not { Phase: AbSimulationPhase.Running } s || key != s.Key) return false;
            _current = s with { Phase = AbSimulationPhase.CancellationPending, CancellationRequested = true };
            return true;
        }
    }

    internal bool ConfirmCancellation(AbSimulationKey key)
    {
        lock (_gate)
        {
            Tick();
            return _current is { Phase: AbSimulationPhase.CancellationPending } s && s.Key == key &&
                Finish(s, AbBuildRunState.Cancelled);
        }
    }

    internal bool Complete(AbSimulationKey key, int? exitCode, AbArtifactMetadata? after, string? digest, long? size)
    {
        lock (_gate)
        {
            Tick();
            if (_current is not { Phase: AbSimulationPhase.Running or AbSimulationPhase.CancellationPending } s || key != s.Key)
                return false;
            if (after?.TargetName is { } target && target != key.Target) return false;
            return Finish(s, exitCode is null ? AbBuildRunState.Unknown : AbBuildRunState.Completed, exitCode, after, digest, size);
        }
    }

    private void Tick()
    {
        if (_current is { Phase: AbSimulationPhase.Running or AbSimulationPhase.CancellationPending } s &&
            _clock.GetElapsedTime(_started) >= _budget)
            Finish(s, AbBuildRunState.TimedOut);
    }

    private bool Finish(AbSimulationSnapshot s, AbBuildRunState end, int? exitCode = null,
        AbArtifactMetadata? after = null, string? digest = null, long? size = null)
    {
        var key = s.Key;
        var result = _plan!.Observe(key.Id, key.Output, new(key.Generation, key.Generation, key.Target,
            AbBuildRequestDisposition.ApprovedSimulated, AbBuildRunState.Running, end, exitCode,
            s.CancellationRequested, end == AbBuildRunState.Cancelled, end == AbBuildRunState.TimedOut,
            _before, after, digest, size));
        if (result is not { AppliesToTask: true, IsTerminal: true, SimulationOnly: true, DownloadOutcomeInferred: false }) return false;
        _current = s with { Phase = AbSimulationPhase.Finished, Result = result };
        return true;
    }
}
