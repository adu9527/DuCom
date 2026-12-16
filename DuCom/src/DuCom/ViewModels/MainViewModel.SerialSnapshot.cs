using DuCom.PluginHost.Core;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    // Called synchronously on the owning Dispatcher. Never invoke discovery or transport I/O.
    internal SerialSnapshot CaptureSerialSnapshot(SerialLeaseCoordinator leases) =>
        CaptureSerialSnapshot(_livePortNames, AvailablePorts, _hiddenPorts, Workspace.Sessions, leases);

    internal static SerialSnapshot CaptureSerialSnapshot(IReadOnlyList<string> live,
        IReadOnlyList<PortItemViewModel> displayed, IReadOnlySet<string> hidden,
        IReadOnlyList<SessionViewModel> sessions, SerialLeaseCoordinator leases)
    {
        const int limit = SerialSnapshotCommands.MaximumRecords;
        if (live.Count > limit || displayed.Count > limit || sessions.Count > limit)
            return SerialSnapshot.Overflow;

        var confirmed = new HashSet<string>(live, StringComparer.OrdinalIgnoreCase);
        var ports = new SerialSnapshotPort[displayed.Count];
        var visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < displayed.Count; i++)
        {
            var item = displayed[i];
            string name = item.PortName;
            bool allowed = confirmed.Contains(name) && !item.IsHidden && !hidden.Contains(name)
                && SerialSnapshotCommands.TryParsePort(name, out _, out _);
            ports[i] = new(name, allowed);
            if (allowed) visible.Add(name);
        }
        foreach (var port in ports)
            if (!port.IsVisible) visible.Remove(port.Name);

        // Workspace.Sessions contains serial tabs only. File analysis lives outside this collection.
        var rows = new List<SerialSnapshotSession>(sessions.Count);
        foreach (var session in sessions)
        {
            if (!visible.Contains(session.PortName)) continue;
            rows.Add(new(session.PortName, session.IsInRightPane ? SerialSnapshotPane.Right : SerialSnapshotPane.Left,
                session.IsOpen, session.IsBusy));
        }
        string[] names = [.. visible];
        bool[] held = leases.SnapshotHeldPorts(names);
        var facts = new Dictionary<string, SerialSnapshotLeaseState>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Length; i++)
            facts.Add(names[i], held[i] ? SerialSnapshotLeaseState.Held : SerialSnapshotLeaseState.Free);
        return new(ports, rows, facts);
    }
}
