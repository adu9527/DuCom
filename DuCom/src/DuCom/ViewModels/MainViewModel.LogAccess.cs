using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.Core.Storage;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private bool _logSharingEnabled;
    private SessionLogGrant? _grant;
    internal void EnableLogSharingMenu() => _logSharingEnabled = true;
    private bool CanManageLogAccess() => _logSharingEnabled;

    private void DropGrant()
    {
        _grant?.Revoke();
        _grant = null;
        _controlCommands = CreateControlRegistry(this, _serialCapture);
    }

    [RelayCommand(CanExecute = nameof(CanManageLogAccess))]
    private void ManageLogAccess()
    {
        var owner = Application.Current.MainWindow;
        string title = GetResourceString("Menu.File.LogAccess");
        if (_grant is not null)
        {
            DropGrant();
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("LogAccess.Revoked"), title);
            return;
        }
        var target = Workspace.ActiveSession;
        if (target is null || target.WorkspaceSession.RuntimeGeneration is not Guid generation ||
            !SerialSnapshotCommands.TryParsePort(target.PortName, out string port, out _))
        {
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("LogAccess.Invalid"), title);
            return;
        }
        bool right = target.IsInRightPane;
        long epoch = target.DisplayEpoch;
        bool Current() => target.IsOpen && target.DisplayEpoch == epoch && target.IsInRightPane == right &&
            target.WorkspaceSession.RuntimeGeneration == generation && Workspace.Sessions.Contains(target) &&
            _livePortNames.Contains(port, StringComparer.OrdinalIgnoreCase) && !_hiddenPorts.Contains(port) &&
            AvailablePorts.Any(p => !p.IsHidden && string.Equals(p.PortName, port, StringComparison.OrdinalIgnoreCase));
        if (!Current())
        {
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("LogAccess.Invalid"), title);
            return;
        }
        var grant = new SessionLogGrant(Current, () => target.WorkspaceSession.GetLatestDisplaySnapshot(
            LogPageBudget.MaximumSnapshotSegments, LogPageBudget.MaximumSnapshotCharacters));
        string message = string.Format(CultureInfo.CurrentCulture, GetResourceString("LogAccess.Prompt"), port);
        string? answer = ThemedInputDialog.Prompt(owner, message, title, grant.Handle);
        if (answer != grant.Handle || !grant.IsEnabled) return;
        _grant = grant;
        _controlCommands = CreateControlRegistry(this, _serialCapture, grant);
    }
}

// Dispatcher-confined. Keep only segment coordinates between requests, never the log text.
internal sealed class SessionLogGrant(Func<bool> isCurrent, Func<LineStoreSnapshot> read, TimeProvider? clock = null) : ILogPageSource
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly long _started = (clock ?? TimeProvider.System).GetTimestamp();
    private bool _revoked;
    private LineCursor? _last;
    private long _position;
    private long _generation;
    internal string Handle { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    internal void Revoke() => _revoked = true;
    public bool IsEnabled
    {
        get
        {
            if (!_revoked && (_clock.GetElapsedTime(_started) >= TimeSpan.FromMinutes(10) || !isCurrent())) Revoke();
            return !_revoked;
        }
    }

    public LogPageGrantState CheckGrant(string handle) => IsEnabled && string.Equals(handle, Handle, StringComparison.Ordinal)
        ? LogPageGrantState.Active : LogPageGrantState.Missing;

    public LogPageSnapshot ReadSnapshot(string handle)
    {
        if (CheckGrant(handle) != LogPageGrantState.Active) throw new UnauthorizedAccessException();
        var snapshot = read();
        if (!IsEnabled) throw new UnauthorizedAccessException();
        var lines = snapshot.Lines;
        if (lines.Count > LogPageBudget.MaximumSnapshotSegments) throw new InvalidOperationException();
        var rx = lines.Where(x => x.Direction == LineDirection.Rx).ToArray();
        // Rebase the sliding window on the previous final segment, not on logical line counts.
        // When overlap cannot be proven, invalidate all older cursors rather than guessing.
        int overlap = _last is LineCursor anchor ? Array.FindIndex(rx, x =>
            x.LogicalId == anchor.LogicalId && x.SegmentIndex == anchor.SegmentIndex) : -1;
        if (overlap < 0 && _last.HasValue) { _generation++; _position = 0; }
        long first = overlap < 0 ? 0 : _position - overlap - 1;
        if (first < 0) { _generation++; first = 0; }
        _position = first + rx.Length;
        _last = rx.Length == 0 ? null : new LineCursor(rx[^1].LogicalId, rx[^1].SegmentIndex);
        bool earlier = lines.Count > 0 && (snapshot.FirstLogicalId != lines[0].LogicalId || lines[0].SegmentIndex > 0);
        return new(_generation, first, Array.ConvertAll(rx, x => new LogPageSegment(x.Text, true)), earlier);
    }
}
