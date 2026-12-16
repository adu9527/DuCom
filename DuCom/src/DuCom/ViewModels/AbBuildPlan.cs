using System.Text;
using System.IO;

namespace DuCom.ViewModels;

// One inspection, one explicit target. Never carry XML or an executable command beyond inspection.
internal sealed class AbBuildPlan
{
    private readonly object _gate = new();
    private AbBuildDecisionResult? _terminal;
    internal AbProjectInspectionResult Inspection { get; }
    internal Guid Id { get; } = Guid.NewGuid();
    internal int Generation { get; }
    internal bool AllowsSimulation => Inspection.Succeeded && Inspection.OutputRelativePath is not null
        && Inspection.Findings == AbProjectFindings.NoBuildHooks &&
        (Inspection.TargetCompilerId ?? Inspection.ProjectCompilerId) == "riscv32-v3";

    internal AbBuildPlan(string xml, string target, int generation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        Generation = generation;
        Inspection = AbProjectInspection.Inspect(xml, target);
    }

    internal static async Task<string> ReadBoundedAsync(Stream input, CancellationToken token)
    {
        byte[] bytes = new byte[AbProjectInspection.MaxInputBytes + 1];
        int n = await input.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
        if (n == bytes.Length) throw new InvalidDataException();
        int start = bytes.AsSpan(0, n).StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        return new UTF8Encoding(false, true).GetString(bytes, start, n - start);
    }

    // Simulation only. A mismatched event must not finalize or poison a different plan.
    internal AbBuildDecisionResult? Observe(Guid id, string output, AbBuildDecisionRequest request)
    {
        lock (_gate)
        {
            if (!AllowsSimulation || id != Id || request.TaskGeneration != Generation || request.ResultGeneration != Generation ||
                output != Inspection.OutputRelativePath || request.TargetName != Inspection.TargetName) return null;
            if (_terminal is not null) return _terminal;
            var result = AbBuildDecision.Evaluate(request);
            if (result.CanReportBuildSucceededSimulated && (request.SimulatedDigest is null || request.SimulatedSizeBytes is null ||
                request.BeforeArtifact is { Exists: true, ContentDigest: null }))
                result = AbBuildDecision.Evaluate(request with { EndState = AbBuildRunState.Unknown, ExitCode = null });
            if (result.IsTerminal && result.AppliesToTask) _terminal = result;
            return result;
        }
    }
}
