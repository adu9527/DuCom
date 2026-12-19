using System.Text.Json;

namespace DuCom.Automation;

/// <summary>Stable terminal and non-terminal job states exposed over the local control pipe.</summary>
public static class JobStates
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Cancelling = "Cancelling";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string TimedOut = "TimedOut";
    public const string OutcomeUnknown = "OutcomeUnknown";
}

public enum JobResultKind
{
    Succeeded,
    Failed,
    Cancelled,
    OutcomeUnknown,
}

/// <summary>
/// Host-authored result for one job. Failure messages must be safe for display and must not
/// contain exception details, credentials, file contents or device identifiers.
/// </summary>
public sealed record JobResult(JobResultKind Kind, string Code, string? Message, object? Data)
{
    public static JobResult Success(object? data = null, string? message = null) =>
        new(JobResultKind.Succeeded, "OK", message, data);

    public static JobResult Failure(string code, string? message = null) =>
        new(JobResultKind.Failed, string.IsNullOrWhiteSpace(code) ? "COMMAND_FAILED" : code, message, null);

    public static JobResult Cancelled() =>
        new(JobResultKind.Cancelled, "CANCELLED", null, null);

    public static JobResult Unknown(string code = "RESULT_UNKNOWN", string? message = null) =>
        new(JobResultKind.OutcomeUnknown, string.IsNullOrWhiteSpace(code) ? "RESULT_UNKNOWN" : code, message, null);
}

/// <summary>Bounded, process-local job state. No job history survives a host restart.</summary>
public sealed record JobSnapshot(
    string Id,
    string Kind,
    string State,
    string Code,
    int? Progress,
    string? Message,
    bool Mutating,
    bool IsTerminal,
    JsonElement? Result,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc)
{
    public static bool IsTerminalState(string state) =>
        state is JobStates.Succeeded or JobStates.Failed or JobStates.Cancelled
            or JobStates.TimedOut or JobStates.OutcomeUnknown;
}

/// <summary>
/// Independent lifecycle for work that may exceed the short command budget. Job state is kept
/// in a bounded in-memory table; only terminal jobs can be evicted. Cancellation is a request,
/// and timeouts/unknown outcomes are never replayed automatically.
/// </summary>
public sealed class JobManager
{
    public const int DefaultCapacity = 256;

    private sealed class Entry
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public required bool Mutating { get; init; }
        public required DateTimeOffset CreatedAtUtc { get; init; }
        public required CancellationTokenSource Cancellation { get; init; }
        public string State { get; set; } = JobStates.Queued;
        public string Code { get; set; } = "IN_PROGRESS";
        public int? Progress { get; set; }
        public string? Message { get; set; }
        public JsonElement? Result { get; set; }
        public DateTimeOffset? CompletedAtUtc { get; set; }
        public bool CancelRequested { get; set; }
        public Task Completion { get; set; } = Task.CompletedTask;
    }

    private readonly int _capacity;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _completed = new();

    public JobManager(int capacity = DefaultCapacity, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);
        _capacity = capacity;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Starts work and returns immediately with a queued snapshot. Returns null when the bounded
    /// table is full of active/unevicted jobs. The delegate receives a cancellation token linked
    /// to cancellation requests and the optional timeout.
    /// </summary>
    public JobSnapshot? Start(
        string kind,
        Func<CancellationToken, Task<JobResult>> work,
        bool mutating = false,
        TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(work);
        if (timeout is { } budget && budget <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        Entry entry;
        lock (_gate)
        {
            if (_entries.Count >= _capacity && !TryEvictLocked()) return null;
            entry = new Entry
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = kind,
                Mutating = mutating,
                CreatedAtUtc = _clock.GetUtcNow(),
                Cancellation = new CancellationTokenSource(),
            };
            _entries.Add(entry.Id, entry);
            entry.Completion = Task.Run(() => RunAsync(entry, work, timeout));
        }

        return Snapshot(entry);
    }

    public JobSnapshot? Read(string id)
    {
        if (!TryNormalizeId(id, out string normalized)) return null;
        lock (_gate)
        {
            return _entries.TryGetValue(normalized, out Entry? entry) ? Snapshot(entry) : null;
        }
    }

    public IReadOnlyList<JobSnapshot> List()
    {
        lock (_gate)
        {
            return [.. _entries.Values
                .OrderByDescending(entry => entry.CreatedAtUtc)
                .ThenBy(entry => entry.Id, StringComparer.Ordinal)
                .Select(Snapshot)];
        }
    }

    /// <summary>
    /// Requests cancellation. A terminal job is returned unchanged. A running job reports
    /// Cancelling until its worker observes cancellation or returns a result.
    /// </summary>
    public JobSnapshot? Cancel(string id)
    {
        if (!TryNormalizeId(id, out string normalized)) return null;
        CancellationTokenSource? cancellation = null;
        JobSnapshot? snapshot;
        lock (_gate)
        {
            if (!_entries.TryGetValue(normalized, out Entry? entry)) return null;
            if (JobSnapshot.IsTerminalState(entry.State))
            {
                return Snapshot(entry);
            }

            entry.CancelRequested = true;
            entry.State = JobStates.Cancelling;
            entry.Code = "CANCELLATION_REQUESTED";
            snapshot = Snapshot(entry);
            cancellation = entry.Cancellation;
        }

        try { cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
        return snapshot;
    }

    public async Task<JobSnapshot?> WaitAsync(string id, CancellationToken token = default)
    {
        Task completion;
        lock (_gate)
        {
            if (!TryNormalizeId(id, out string normalized)) return null;
            if (!_entries.TryGetValue(normalized, out Entry? entry)) return null;
            completion = entry.Completion;
        }

        await completion.WaitAsync(token).ConfigureAwait(false);
        return Read(id);
    }

    /// <summary>Requests cancellation of every active job during host shutdown.</summary>
    public void CancelAll()
    {
        List<CancellationTokenSource> active = [];
        lock (_gate)
        {
            foreach (Entry entry in _entries.Values)
            {
                if (JobSnapshot.IsTerminalState(entry.State)) continue;
                entry.CancelRequested = true;
                entry.State = JobStates.Cancelling;
                entry.Code = "CANCELLATION_REQUESTED";
                active.Add(entry.Cancellation);
            }
        }

        foreach (CancellationTokenSource cancellation in active)
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public static bool TryNormalizeId(string? id, out string normalized)
    {
        normalized = string.Empty;
        if (id is not { Length: 32 } || !id.All(Uri.IsHexDigit)) return false;
        normalized = id.ToLowerInvariant();
        return true;
    }

    private async Task RunAsync(Entry entry, Func<CancellationToken, Task<JobResult>> work, TimeSpan? timeout)
    {
        using CancellationTokenSource? timeoutSource = timeout is { } budget ? new CancellationTokenSource(budget) : null;
        using CancellationTokenSource linked = timeoutSource is null
            ? CancellationTokenSource.CreateLinkedTokenSource(entry.Cancellation.Token)
            : CancellationTokenSource.CreateLinkedTokenSource(entry.Cancellation.Token, timeoutSource.Token);

        lock (_gate)
        {
            if (JobSnapshot.IsTerminalState(entry.State)) return;
            if (entry.CancelRequested)
            {
                FinishLocked(entry, JobStates.Cancelled, "CANCELLED", null, null, null);
                return;
            }

            entry.State = JobStates.Running;
            entry.Code = "IN_PROGRESS";
        }

        Task<JobResult>? task = null;
        try
        {
            task = work(linked.Token) ?? Task.FromResult(JobResult.Failure("COMMAND_FAILED"));
            JobResult result = await task.WaitAsync(linked.Token).ConfigureAwait(false);
            Complete(entry, result);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            CompleteCancellation(entry, timeoutSource?.IsCancellationRequested == true);
        }
        catch (Exception)
        {
            CompleteFailure(entry);
        }
        finally
        {
            if (task is { IsCompleted: false })
            {
                _ = task.ContinueWith(
                    static completed => _ = completed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private void Complete(Entry entry, JobResult result)
    {
        JsonElement? data = null;
        try
        {
            if (result.Data is not null)
            {
                data = result.Data is JsonElement element
                    ? element.Clone()
                    : JsonSerializer.SerializeToElement(result.Data, JsonSerializerOptions.Web);
            }
        }
        catch (Exception)
        {
            CompleteFailure(entry);
            return;
        }

        lock (_gate)
        {
            if (JobSnapshot.IsTerminalState(entry.State)) return;
            switch (result.Kind)
            {
                case JobResultKind.Succeeded:
                    FinishLocked(entry, JobStates.Succeeded, "OK", result.Message, data, null);
                    break;
                case JobResultKind.Failed:
                    FinishLocked(entry, JobStates.Failed,
                        string.IsNullOrWhiteSpace(result.Code) ? "COMMAND_FAILED" : result.Code,
                        result.Message, null, null);
                    break;
                case JobResultKind.Cancelled:
                    FinishLocked(entry, JobStates.Cancelled, "CANCELLED", result.Message, null, null);
                    break;
                case JobResultKind.OutcomeUnknown:
                    FinishLocked(entry, JobStates.OutcomeUnknown,
                        string.IsNullOrWhiteSpace(result.Code) ? "RESULT_UNKNOWN" : result.Code,
                        result.Message, null, null);
                    break;
                default:
                    FinishLocked(entry, JobStates.Failed, "COMMAND_FAILED", null, null, null);
                    break;
            }
        }
    }

    private void CompleteCancellation(Entry entry, bool timedOut)
    {
        lock (_gate)
        {
            if (JobSnapshot.IsTerminalState(entry.State)) return;
            if (entry.CancelRequested && !timedOut)
            {
                FinishLocked(entry, JobStates.Cancelled, "CANCELLED", null, null, null);
            }
            else if (entry.Mutating)
            {
                FinishLocked(entry, JobStates.OutcomeUnknown, "RESULT_UNKNOWN", null, null, null);
            }
            else
            {
                FinishLocked(entry, JobStates.TimedOut, "OPERATION_TIMEOUT", null, null, null);
            }
        }
    }

    private void CompleteFailure(Entry entry)
    {
        lock (_gate)
        {
            if (JobSnapshot.IsTerminalState(entry.State)) return;
            if (entry.CancelRequested)
            {
                FinishLocked(entry, JobStates.Cancelled, "CANCELLED", null, null, null);
            }
            else if (entry.Mutating)
            {
                FinishLocked(entry, JobStates.OutcomeUnknown, "RESULT_UNKNOWN", null, null, null);
            }
            else
            {
                FinishLocked(entry, JobStates.Failed, "COMMAND_FAILED", null, null, null);
            }
        }
    }

    private void FinishLocked(
        Entry entry,
        string state,
        string code,
        string? message,
        JsonElement? data,
        int? progress)
    {
        if (JobSnapshot.IsTerminalState(entry.State)) return;
        entry.State = state;
        entry.Code = code;
        entry.Message = message;
        entry.Result = data;
        entry.CompletedAtUtc = _clock.GetUtcNow();
        if (progress is not null) entry.Progress = progress;
        _completed.Enqueue(entry.Id);
    }

    private bool TryEvictLocked()
    {
        while (_completed.Count > 0)
        {
            string id = _completed.Dequeue();
            if (_entries.TryGetValue(id, out Entry? entry) && JobSnapshot.IsTerminalState(entry.State))
            {
                _entries.Remove(id);
                return true;
            }
        }

        // Defensive fallback for entries that became terminal without entering the queue.
        string? oldest = null;
        DateTimeOffset oldestTime = DateTimeOffset.MaxValue;
        foreach (Entry entry in _entries.Values)
        {
            if (!JobSnapshot.IsTerminalState(entry.State) || entry.CompletedAtUtc is not { } completed) continue;
            if (completed < oldestTime || completed == oldestTime && string.CompareOrdinal(entry.Id, oldest) < 0)
            {
                oldest = entry.Id;
                oldestTime = completed;
            }
        }

        return oldest is not null && _entries.Remove(oldest);
    }

    private static JobSnapshot Snapshot(Entry entry) => new(
        entry.Id,
        entry.Kind,
        entry.State,
        entry.Code,
        entry.Progress,
        entry.Message,
        entry.Mutating,
        JobSnapshot.IsTerminalState(entry.State),
        entry.Result,
        entry.CreatedAtUtc,
        entry.CompletedAtUtc);
}

/// <summary>Standard read/list/cancel commands for the host's job manager.</summary>
public static class JobCommands
{
    public static CommandSpec[] Create(JobManager jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return
        [
            new("job.list", "job list", request => request.Arguments is []
                ? Reply.Ok(request, new { jobs = jobs.List() })
                : Reply.Error(request, "INVALID_ARGUMENT"), CommandAccess.ReadOnly),
            new("job.status", "job status <id>", request =>
            {
                if (request.Arguments is not [string id] || !JobManager.TryNormalizeId(id, out _))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                JobSnapshot? snapshot = jobs.Read(id);
                return snapshot is null ? Reply.Error(request, "JOB_NOT_FOUND") : Reply.Ok(request, snapshot);
            }, CommandAccess.ReadOnly),
            new("job.cancel", "job cancel <id>", request =>
            {
                if (request.Arguments is not [string id] || !JobManager.TryNormalizeId(id, out _))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                JobSnapshot? snapshot = jobs.Cancel(id);
                return snapshot is null ? Reply.Error(request, "JOB_NOT_FOUND") : Reply.Ok(request, snapshot);
            }, CommandAccess.Write),
        ];
    }
}
