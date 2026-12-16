namespace DuCom.ViewModels;

// One ledger per host. Only completed entries can be evicted; unknown outcomes require reconciliation.
internal sealed class SerialOperationLedger
{
    private readonly int _capacity;
    private readonly Guid _instance = Guid.NewGuid();
    private long _approvalEpoch;
    private long _issued;
    private readonly TimeProvider _clock;

    internal SerialOperationLedger(int capacity = 256, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _clock = clock ?? TimeProvider.System;
    }

    // Internal-only approvals: one current ticket per ledger; a newer decision invalidates the old one.
    internal sealed record Approval(Guid Instance, long Epoch, Guid RequestId, string Port,
        int DeviceEpoch, Guid Session, SerialSnapshotPane Pane, SerialActionKind Action);

    internal Approval? Approve(Guid id, string port, int deviceEpoch, Guid session, SerialSnapshotPane pane, SerialActionKind action)
    {
        if (!SerialActionPolicy.TryCanonicalPort(port, out string canonical) || id == Guid.Empty || deviceEpoch <= 0 ||
            !Enum.IsDefined(action) || !Enum.IsDefined(pane) || (action != SerialActionKind.Open && session == Guid.Empty)) return null;
        lock (_gate)
        {
            _issued = _clock.GetTimestamp();
            return _pending = new(_instance, checked(++_approvalEpoch), id, canonical, deviceEpoch, session, pane, action);
        }
    }

    private Approval? _pending;
    internal void Revoke() { lock (_gate) _pending = null; }

    internal string BeginApproved(Approval ticket, string port, int deviceEpoch, Guid session,
        SerialSnapshotPane pane, SerialActionKind action)
    {
        lock (_gate)
        {
            if (ticket is null || !ReferenceEquals(ticket, _pending)) return SerialActionCodes.PermissionDenied;
            _pending = null;
            if (ticket.Instance != _instance || _clock.GetElapsedTime(_issued) >= TimeSpan.FromSeconds(6) ||
                !SerialActionPolicy.TryCanonicalPort(port, out string canonical) || ticket.Port != canonical ||
                deviceEpoch != ticket.DeviceEpoch || session != ticket.Session || pane != ticket.Pane || action != ticket.Action)
                return SerialActionCodes.PermissionDenied;
            return Begin(ticket.RequestId, canonical);
        }
    }

    // Host-only reconciliation after independent verification; never infer success or resend.
    internal bool AcknowledgeUnknown(Guid id, string port, bool manuallyVerified)
    {
        if (!manuallyVerified || !SerialActionPolicy.TryCanonicalPort(port, out string canonical)) return false;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var e) || e.Port != canonical || e.State != SerialActionRequestState.OutcomeUnknown) return false;
            _entries[id] = (e.Port, SerialActionRequestState.Completed);
            _completed.Enqueue(id);
            _pending = null;
            return true;
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, (string Port, SerialActionRequestState State)> _entries = [];
    private readonly Queue<Guid> _completed = [];

    // Reservation only. The existing fixed GUI query performs its own consent and session checks.
    internal string Begin(Guid id, string port)
    {
        if (id == Guid.Empty || !SerialActionPolicy.TryCanonicalPort(port, out string canonical))
            return SerialActionCodes.InvalidArgument;
        lock (_gate)
        {
            if (_entries.TryGetValue(id, out var entry))
                return entry.State switch
                {
                    SerialActionRequestState.InFlight => SerialActionCodes.RequestInFlight,
                    SerialActionRequestState.Completed => SerialActionCodes.DuplicateRequest,
                    _ => SerialActionCodes.ResultUnknown
                };
            if (_entries.Values.Any(x => x.Port == canonical && x.State == SerialActionRequestState.InFlight))
                return SerialActionCodes.SessionBusy;
            // A fresh request ID does not prove the earlier operation failed. Fail closed per port.
            if (_entries.Values.Any(x => x.Port == canonical && x.State == SerialActionRequestState.OutcomeUnknown))
                return SerialActionCodes.ResultUnknown;
            if (_entries.Count >= _capacity)
            {
                if (!_completed.TryDequeue(out var oldest)) return SerialActionCodes.SessionBusy;
                _entries.Remove(oldest);
            }
            _entries.Add(id, (canonical, SerialActionRequestState.InFlight));
            return SerialActionCodes.Ok;
        }
    }

    internal bool Finish(Guid id, bool confirmed)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var e) || e.State != SerialActionRequestState.InFlight) return false;
            _entries[id] = (e.Port, confirmed ? SerialActionRequestState.Completed : SerialActionRequestState.OutcomeUnknown);
            if (confirmed) _completed.Enqueue(id);
            return true;
        }
    }
}

// UI-thread only. Disappearance and reappearance invalidate approval even with the same PnP name.
internal sealed class SerialDeviceEpochs
{
    private Dictionary<string, (string Identity, int Epoch)> _current = new(StringComparer.OrdinalIgnoreCase);
    private int _sequence;
    internal int Read(string name, string identity) => _current.TryGetValue(name, out var e) && e.Identity == identity ? e.Epoch : 0;

    internal void Refresh(IEnumerable<(string Port, string Identity)> live)
    {
        var next = new Dictionary<string, (string Identity, int Epoch)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (port, id) in live)
        {
            if (!SerialActionPolicy.TryCanonicalPort(port, out string name)) continue;
            if (next.ContainsKey(name) || string.IsNullOrWhiteSpace(id)) { next[name] = (string.Empty, 0); continue; }
            int epoch = Read(name, id);
            if (epoch == 0 && _sequence < int.MaxValue) epoch = ++_sequence;
            next[name] = (id, epoch);
        }
        _current = next;
    }
}
