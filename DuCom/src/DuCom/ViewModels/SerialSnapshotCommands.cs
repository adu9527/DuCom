using System.Globalization;
using DuCom.Automation;

namespace DuCom.ViewModels;

internal enum SerialSnapshotPane
{
    Left,
    Right,
}

internal enum SerialSnapshotLeaseState
{
    Unknown,
    Free,
    Held,
}

internal enum SerialSnapshotSessionKind
{
    Serial,
    File,
}

internal sealed record SerialSnapshotPort(string Name, bool IsVisible);

internal sealed record SerialSnapshotSession(
    string PortName,
    SerialSnapshotPane Pane,
    bool IsOpen,
    bool IsBusy,
    SerialSnapshotSessionKind Kind = SerialSnapshotSessionKind.Serial);

internal sealed record SerialSnapshot(
    IReadOnlyList<SerialSnapshotPort> Ports,
    IReadOnlyList<SerialSnapshotSession> Sessions,
    IReadOnlyDictionary<string, SerialSnapshotLeaseState> LeaseStates)
{
    internal bool ExceededLimit { get; init; }
    internal static SerialSnapshot Overflow { get; } = new([], [], new Dictionary<string, SerialSnapshotLeaseState>()) { ExceededLimit = true };
}

/// <summary>
/// Read-only queries. The host supplies a bounded snapshot only after explicit process opt-in.
/// </summary>
internal static class SerialSnapshotCommands
{
    internal const int MaximumRecords = 256;

    public static CommandSpec[] Create(Func<SerialSnapshot> snapshotProvider)
    {
        ArgumentNullException.ThrowIfNull(snapshotProvider);

        return
        [
            new("serial.list", "serial list", request => ListPorts(request, snapshotProvider), CommandAccess.ReadOnly),
            new("serial.status", "serial status COMn", request => PortStatus(request, snapshotProvider), CommandAccess.ReadOnly),
            new("session.list", "session list", request => ListSessions(request, snapshotProvider), CommandAccess.ReadOnly),
            new("session.status", "session status COMn [left|right]", request => SessionStatus(request, snapshotProvider), CommandAccess.ReadOnly),
        ];
    }

    private static Reply ListPorts(Request request, Func<SerialSnapshot> snapshotProvider)
    {
        if (request.Arguments is not [])
        {
            return Reply.Error(request, "INVALID_ARGUMENT");
        }

        SerialSnapshot? snapshot = TakeSnapshot(snapshotProvider, request, out Reply? failure);
        if (snapshot is null)
        {
            return failure!;
        }

        Dictionary<string, PortEntry> ports = ReadPorts(snapshot);
        PortEntry[] visible = [.. ports.Values.Where(static port => port.IsVisible).OrderBy(static port => port.Number)];
        return Reply.Ok(request, new
        {
            ports = visible.Select(static port => new { port = port.Name }).ToArray(),
        });
    }

    private static Reply PortStatus(Request request, Func<SerialSnapshot> snapshotProvider)
    {
        if (request.Arguments is not [string portText] || !TryParsePort(portText, out string portName, out _))
        {
            return Reply.Error(request, "INVALID_ARGUMENT");
        }

        SerialSnapshot? snapshot = TakeSnapshot(snapshotProvider, request, out Reply? failure);
        if (snapshot is null)
        {
            return failure!;
        }

        Dictionary<string, PortEntry> ports = ReadPorts(snapshot);
        if (!ports.TryGetValue(portName, out PortEntry port) || !port.IsVisible)
        {
            return Reply.Error(request, "PORT_NOT_FOUND");
        }

        int sessionCount = 0;
        bool isOpen = false;
        bool isBusy = false;
        foreach (SerialSnapshotSession session in snapshot.Sessions)
        {
            if (session.Kind != SerialSnapshotSessionKind.Serial ||
                !TryParsePort(session.PortName, out string sessionPort, out _) ||
                !string.Equals(sessionPort, portName, StringComparison.Ordinal))
            {
                continue;
            }

            sessionCount++;
            isOpen |= session.IsOpen;
            isBusy |= session.IsBusy;
        }

        return Reply.Ok(request, new
        {
            port = port.Name,
            sessionCount,
            isOpen,
            isBusy,
            leaseState = LeaseName(ReadLeaseState(snapshot, portName)),
        });
    }

    private static Reply ListSessions(Request request, Func<SerialSnapshot> snapshotProvider)
    {
        if (request.Arguments is not [])
        {
            return Reply.Error(request, "INVALID_ARGUMENT");
        }

        SerialSnapshot? snapshot = TakeSnapshot(snapshotProvider, request, out Reply? failure);
        if (snapshot is null)
        {
            return failure!;
        }

        Dictionary<string, PortEntry> ports = ReadPorts(snapshot);
        List<SessionEntry> sessions = [];
        HashSet<(string Port, SerialSnapshotPane Pane)> seen = [];
        foreach (SerialSnapshotSession session in snapshot.Sessions)
        {
            if (session.Kind != SerialSnapshotSessionKind.Serial ||
                !TryParsePort(session.PortName, out string sessionPort, out _) ||
                !ports.TryGetValue(sessionPort, out PortEntry port) ||
                !port.IsVisible)
            {
                continue;
            }

            if (!seen.Add((sessionPort, session.Pane)))
            {
                return Reply.Error(request, "AMBIGUOUS_SESSION");
            }

            sessions.Add(new SessionEntry(sessionPort, port.Number, session.Pane, session.IsOpen, session.IsBusy));
        }

        sessions.Sort(static (left, right) =>
        {
            int byNumber = left.Number.CompareTo(right.Number);
            return byNumber != 0 ? byNumber : left.Pane.CompareTo(right.Pane);
        });
        return Reply.Ok(request, new
        {
            sessions = sessions.Select(static session => new
            {
                port = session.Port,
                pane = PaneName(session.Pane),
                isOpen = session.IsOpen,
                isBusy = session.IsBusy,
            }).ToArray(),
        });
    }

    private static Reply SessionStatus(Request request, Func<SerialSnapshot> snapshotProvider)
    {
        if (request.Arguments is not [string portText, ..] || request.Arguments.Length > 2 ||
            !TryParsePort(portText, out string portName, out _))
        {
            return Reply.Error(request, "INVALID_ARGUMENT");
        }

        SerialSnapshotPane? requestedPane = null;
        if (request.Arguments.Length == 2)
        {
            requestedPane = request.Arguments[1] switch
            {
                "left" => SerialSnapshotPane.Left,
                "right" => SerialSnapshotPane.Right,
                _ => null,
            };
            if (requestedPane is null)
            {
                return Reply.Error(request, "INVALID_ARGUMENT");
            }
        }

        SerialSnapshot? snapshot = TakeSnapshot(snapshotProvider, request, out Reply? failure);
        if (snapshot is null)
        {
            return failure!;
        }

        Dictionary<string, PortEntry> ports = ReadPorts(snapshot);
        if (!ports.TryGetValue(portName, out PortEntry port) || !port.IsVisible)
        {
            return Reply.Error(request, "SESSION_NOT_FOUND");
        }

        SessionEntry? match = null;
        foreach (SerialSnapshotSession session in snapshot.Sessions)
        {
            if (session.Kind != SerialSnapshotSessionKind.Serial ||
                !TryParsePort(session.PortName, out string sessionPort, out _) ||
                !string.Equals(sessionPort, portName, StringComparison.Ordinal) ||
                (requestedPane is { } pane && session.Pane != pane))
            {
                continue;
            }

            if (match is not null)
            {
                return Reply.Error(request, "AMBIGUOUS_SESSION");
            }

            match = new SessionEntry(sessionPort, port.Number, session.Pane, session.IsOpen, session.IsBusy);
        }

        return match is { } selected
            ? Reply.Ok(request, new
            {
                port = selected.Port,
                pane = PaneName(selected.Pane),
                isOpen = selected.IsOpen,
                isBusy = selected.IsBusy,
            })
            : Reply.Error(request, "SESSION_NOT_FOUND");
    }

    private static SerialSnapshot? TakeSnapshot(
        Func<SerialSnapshot> snapshotProvider,
        Request request,
        out Reply? failure)
    {
        SerialSnapshot snapshot = snapshotProvider() ??
            throw new InvalidOperationException("The serial snapshot provider returned no snapshot.");
        if (snapshot.ExceededLimit || snapshot.Ports.Count > MaximumRecords || snapshot.Sessions.Count > MaximumRecords)
        {
            failure = Reply.Error(request, "SNAPSHOT_TOO_LARGE");
            return null;
        }

        failure = null;
        return snapshot;
    }

    private static Dictionary<string, PortEntry> ReadPorts(SerialSnapshot snapshot)
    {
        Dictionary<string, PortEntry> ports = new(StringComparer.Ordinal);
        foreach (SerialSnapshotPort port in snapshot.Ports)
        {
            if (!TryParsePort(port.Name, out string name, out int number))
            {
                continue;
            }

            if (ports.TryGetValue(name, out PortEntry existing))
            {
                // A conflicting duplicate must stay hidden; never let one record make a hidden
                // port externally visible.
                ports[name] = existing with { IsVisible = existing.IsVisible && port.IsVisible };
            }
            else
            {
                ports[name] = new PortEntry(name, number, port.IsVisible);
            }
        }

        return ports;
    }

    private static SerialSnapshotLeaseState ReadLeaseState(SerialSnapshot snapshot, string portName)
    {
        bool found = false;
        SerialSnapshotLeaseState state = SerialSnapshotLeaseState.Unknown;
        foreach ((string key, SerialSnapshotLeaseState value) in snapshot.LeaseStates)
        {
            if (!TryParsePort(key, out string leasePort, out _) ||
                !string.Equals(leasePort, portName, StringComparison.Ordinal))
            {
                continue;
            }

            SerialSnapshotLeaseState normalized = value switch
            {
                SerialSnapshotLeaseState.Held => SerialSnapshotLeaseState.Held,
                SerialSnapshotLeaseState.Free => SerialSnapshotLeaseState.Free,
                _ => SerialSnapshotLeaseState.Unknown,
            };
            if (!found)
            {
                state = normalized;
                found = true;
            }
            else if (state != normalized)
            {
                // Conflicting facts are not a licence to guess; unknown is the safe answer.
                return SerialSnapshotLeaseState.Unknown;
            }
        }

        return found ? state : SerialSnapshotLeaseState.Unknown;
    }

    internal static bool TryParsePort(string? value, out string canonical, out int number)
    {
        canonical = string.Empty;
        number = 0;
        if (value is not { Length: >= 4 and <= 12 } ||
            !value.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> digits = value.AsSpan(3);
        if (digits[0] == '0')
        {
            return false;
        }

        int parsed = 0;
        foreach (char digit in digits)
        {
            if (!char.IsAsciiDigit(digit))
            {
                return false;
            }

            parsed = (parsed * 10) + (digit - '0');
        }

        canonical = string.Concat("COM", parsed.ToString(CultureInfo.InvariantCulture));
        number = parsed;
        return true;
    }

    private static string PaneName(SerialSnapshotPane pane) =>
        pane == SerialSnapshotPane.Left ? "left" : "right";

    private static string LeaseName(SerialSnapshotLeaseState state) => state switch
    {
        SerialSnapshotLeaseState.Held => "held",
        SerialSnapshotLeaseState.Free => "free",
        _ => "unknown",
    };

    private readonly record struct PortEntry(string Name, int Number, bool IsVisible);

    private readonly record struct SessionEntry(
        string Port,
        int Number,
        SerialSnapshotPane Pane,
        bool IsOpen,
        bool IsBusy);
}
