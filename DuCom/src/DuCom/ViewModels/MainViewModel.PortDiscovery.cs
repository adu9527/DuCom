using CommunityToolkit.Mvvm.Input;
using DuCom.Core.Ports;
using DuCom.Services;
using System.Windows.Threading;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    /// <summary>
    /// How long remembered ports survive a live snapshot that does not contain them yet. The
    /// first enumeration after startup (or resume) can beat the device's own enumeration, so a
    /// remembered port that vanishes for one pass is a timing artifact, not a removal.
    /// </summary>
    private static readonly TimeSpan ProvisionalPortWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ProvisionalConfirmDelay = TimeSpan.FromMilliseconds(600);

    private readonly SerialDeviceEpochs _deviceEpochs = new();
    private bool _rebuildingPortItems;
    private string[] _livePortNames = [];
    private string[] _provisionalPortNames = [];
    private IReadOnlyDictionary<string, DiscoveredPort> _provisionalPortDetails =
        new Dictionary<string, DiscoveredPort>(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _provisionalAppliedUtc;
    private DispatcherTimer? _provisionalConfirmTimer;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshPortsAsync() => _portRefreshCoordinator.RequestRefreshAsync();

    private Task<PortDiscoverySnapshot> DiscoverPortsAsync() => Task.Run(() => DiscoverPorts(_portDiscovery));

    internal static PortDiscoverySnapshot DiscoverPorts(IPortDiscovery discovery)
    {
        if (discovery is IPortDetailsProvider provider)
        {
            // An empty details snapshot is a valid 'all devices removed' result, not
            // a reason to enumerate again and combine two different moments in time.
            IReadOnlyDictionary<string, DiscoveredPort> details = provider.GetPortDetails();
            return new PortDiscoverySnapshot([.. details.Keys], details);
        }

        return new PortDiscoverySnapshot([.. discovery.GetPortNames()],
            new Dictionary<string, DiscoveredPort>(StringComparer.OrdinalIgnoreCase));
    }

    private void ApplyDiscoveredPorts(PortDiscoverySnapshot live)
    {
        // The live snapshot stays authoritative for the persisted cache and for session
        // restore; only the visible list may keep remembered ports that the first pass could
        // not confirm yet.
        PortDiscoverySnapshot discovered = MergeProvisionalPorts(live);
        _livePortNames = live.Names;
        _deviceEpochs.Refresh(live.Names.Select(name => (name,
            live.Details.TryGetValue(name, out var detail) ? detail.DeviceInstanceId : string.Empty)));
        // The watchdog usually observes no change. Avoid clearing the bound list
        // (and its selection) every two seconds just because a new snapshot exists.
        bool changed = !SameDiscoveredPorts(
            new PortDiscoverySnapshot(_discoveredPortNames, _discoveredPortDetails), discovered);
        if (!changed && PortSortMode == PortSortMode.ConnectedFirst)
        {
            changed = !AvailablePorts.Select(item => item.PortName).SequenceEqual(
                AvailablePorts.OrderByDescending(item => Workspace.Sessions.Any(session => session.IsOpen
                    && string.Equals(session.PortName, item.PortName, StringComparison.OrdinalIgnoreCase)))
                    .ThenBy(item => item.PortName, StringComparer.OrdinalIgnoreCase).Select(item => item.PortName),
                StringComparer.OrdinalIgnoreCase);
        }
        string? previous = SelectedPort;
        string[] previousNames = _discoveredPortNames;
        _discoveredPortDetails = discovered.Details;
        _discoveredPortNames = discovered.Names;
        if (changed)
        {
            RebuildPortItems(previous);
            _portListCache.Save(live);
            if (!previousNames.SequenceEqual(discovered.Names, StringComparer.OrdinalIgnoreCase))
            {
                Program.DiagnosticLog?.Information($"Serial-port list changed. From=[{string.Join(",", previousNames)}]; To=[{string.Join(",", discovered.Names)}]");
            }
        }
        Workspace.HandleDiscoveredPorts(_discoveredPortNames);
    }

    /// <summary>
    /// Seeds the left pane with the remembered snapshot so ports show up while the first
    /// live enumeration is still running. The snapshot is replaced by the real result as soon
    /// as it arrives, and session restore waits for that live refresh, not for this cache.
    /// </summary>
    private void ApplyCachedPorts()
    {
        if (!_portListCache.TryLoad(out PortDiscoverySnapshot cached)) return;
        _discoveredPortDetails = cached.Details;
        _discoveredPortNames = cached.Names;
        _provisionalPortNames = cached.Names;
        _provisionalPortDetails = cached.Details;
        _provisionalAppliedUtc = DateTimeOffset.UtcNow;
        RebuildPortItems(SelectedPort);
        Workspace.HandleDiscoveredPorts(cached.Names);
        Program.DiagnosticLog?.Information($"Cached serial-port list applied. Ports={cached.Names.Length}; Source={_portListCache.FilePath}");
    }

    /// <summary>
    /// Keeps remembered ports visible across a live snapshot that does not contain them yet.
    /// A second, delayed discovery pass confirms the removal, so a device that is still
    /// enumerating at startup never makes the list blink (or a restore target vanish).
    /// </summary>
    private PortDiscoverySnapshot MergeProvisionalPorts(PortDiscoverySnapshot live)
    {
        if (_provisionalPortNames.Length == 0) return live;
        TimeSpan age = DateTimeOffset.UtcNow - _provisionalAppliedUtc;
        (ProvisionalPortOutcome outcome, PortDiscoverySnapshot snapshot, string[] missing) = ProvisionalPortPolicy.Evaluate(
            live, _provisionalPortNames, _provisionalPortDetails, age, ProvisionalPortWindow);
        switch (outcome)
        {
            case ProvisionalPortOutcome.Confirmed:
                Program.DiagnosticLog?.Information($"Cached serial-port entries confirmed by live discovery. Ports=[{string.Join(",", _provisionalPortNames)}]; ElapsedMs={age.TotalMilliseconds:0.0}");
                ClearProvisionalPorts();
                break;
            case ProvisionalPortOutcome.Expired:
                Program.DiagnosticLog?.Information($"Cached serial-port entries expired without live confirmation; dropping them. Ports=[{string.Join(",", missing)}]; ElapsedMs={age.TotalMilliseconds:0.0}");
                ClearProvisionalPorts();
                break;
            case ProvisionalPortOutcome.Kept:
                ScheduleProvisionalConfirmation();
                Program.DiagnosticLog?.Information($"Cached serial-port entries kept for one confirmation pass. Missing=[{string.Join(",", missing)}]; ElapsedMs={age.TotalMilliseconds:0.0}");
                break;
        }

        return snapshot;
    }

    /// <summary>
    /// True when the most recent live enumeration actually reported this port. Remembered
    /// ports stay visible across one unconfirmed pass, but session restore waits for real
    /// evidence so an unplugged device never produces a startup fault card.
    /// </summary>
    internal bool IsPortConfirmed(string portName) =>
        _livePortNames.Contains(portName, StringComparer.OrdinalIgnoreCase);

    private void ScheduleProvisionalConfirmation()
    {
        if (_provisionalConfirmTimer is not null || _disposed) return;
        DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = ProvisionalConfirmDelay };
        _provisionalConfirmTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_provisionalConfirmTimer, timer)) _provisionalConfirmTimer = null;
            if (_disposed) return;
            _ = RefreshPortsAsync();
        };
        timer.Start();
    }

    private void ClearProvisionalPorts()
    {
        _provisionalPortNames = [];
        _provisionalPortDetails = new Dictionary<string, DiscoveredPort>(StringComparer.OrdinalIgnoreCase);
        if (_provisionalConfirmTimer is { } timer)
        {
            timer.Stop();
            _provisionalConfirmTimer = null;
        }
    }

    internal static bool SameDiscoveredPorts(PortDiscoverySnapshot previous, PortDiscoverySnapshot current) =>
        previous.Names.SequenceEqual(current.Names, StringComparer.OrdinalIgnoreCase)
        && previous.Details.Count == current.Details.Count
        && previous.Details.All(pair => current.Details.TryGetValue(pair.Key, out DiscoveredPort? detail) && pair.Value == detail);

    private void RebuildPortItems(string? selectedPort = null)
    {
        IReadOnlyList<ComposedPort> composed = PortListComposer.Compose(
            _discoveredPortNames,
            _discoveredPortDetails,
            _hiddenPorts,
            PortSortMode,
            ShowSerialPorts,
            ShowVirtualPorts,
            ShowHiddenPorts,
            isPortOpen: name => Workspace.Sessions.Any(session =>
                session.IsOpen && string.Equals(session.PortName, name, StringComparison.OrdinalIgnoreCase)));
        _rebuildingPortItems = true;
        try
        {
            AvailablePorts.Clear();
            foreach (ComposedPort port in composed)
            {
                AvailablePorts.Add(new PortItemViewModel(
                    port.PortName,
                    port => Workspace.TogglePortAsync(port.PortName),
                    TogglePortHidden,
                    port.TypeLabel,
                    port.Detail?.Description ?? string.Empty,
                    port.Detail?.DeviceName ?? port.PortName,
                    port.Detail?.Manufacturer ?? string.Empty,
                    port.Detail?.VidPid ?? string.Empty,
                    port.Detail?.SerialNumber ?? string.Empty,
                    port.Detail?.DeviceInstanceId ?? string.Empty,
                    port.Detail?.LocationInfo ?? string.Empty)
                {
                    IsHidden = port.IsHidden,
                });
            }

            SelectedPortItem = selectedPort is not null
                ? AvailablePorts.FirstOrDefault(item => string.Equals(item.PortName, selectedPort, StringComparison.OrdinalIgnoreCase))
                : null;
        }
        finally { _rebuildingPortItems = false; }
    }

    [RelayCommand]
    private void ShowVisiblePorts()
    {
        ShowHiddenPorts = false;
        RebuildPortItems(SelectedPort);
    }

    [RelayCommand]
    private void ShowAllPorts()
    {
        ShowHiddenPorts = true;
        RebuildPortItems(SelectedPort);
    }

    [RelayCommand]
    private void RestoreAllHiddenPorts()
    {
        _hiddenPorts.Clear();
        ShowHiddenPorts = false;
        MarkSettingsDirty();
        RebuildPortItems(SelectedPort);
    }

    [RelayCommand]
    private void SetPortSort(string mode)
    {
        if (Enum.TryParse(mode, true, out PortSortMode parsed))
        {
            PortSortMode = parsed;
            RebuildPortItems(SelectedPort);
        }
    }

    [RelayCommand]
    private void TogglePortHidden(PortItemViewModel port)
    {
        if (port.IsHidden)
        {
            _hiddenPorts.Remove(port.PortName);
        }
        else
        {
            _hiddenPorts.Add(port.PortName);
        }

        MarkSettingsDirty(); // hidden ports are part of the persisted settings snapshot
        RebuildPortItems(SelectedPort);
    }

}
