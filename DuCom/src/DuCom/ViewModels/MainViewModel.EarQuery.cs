using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.Core.Sending;
using DuCom.Core.Sessions;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private readonly SerialOperationLedger _operationLedger = new();

    [RelayCommand]
    private async Task QueryEarVersionAsync()
    {
        var owner = Application.Current.MainWindow;
        var dispatcher = owner.Dispatcher;
        string title = GetResourceString("EarQuery.Title");
        var target = Workspace.ActiveSession;
        if (target?.WorkspaceSession is not LeaseAwareWorkspaceSession session || session.RuntimeGeneration is not Guid generation ||
            !SerialSnapshotCommands.TryParsePort(target.PortName, out string port, out _))
        {
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("EarQuery.Invalid"), title);
            return;
        }
        var matches = AvailablePorts.Where(p => string.Equals(p.PortName, port, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        var item = matches.Length == 1 ? matches[0] : null;
        string identity = item?.DeviceInstanceId ?? string.Empty;
        int deviceEpoch = _deviceEpochs.Read(port, identity);
        bool right = target.IsInRightPane;
        var pane = right ? SerialSnapshotPane.Right : SerialSnapshotPane.Left;
        var binding = new SerialActionTarget(port, pane);
        bool Current() => deviceEpoch > 0 && _deviceEpochs.Read(port, identity) == deviceEpoch
            && item is not null && AvailablePorts.Contains(item) && !item.IsHidden && !_hiddenPorts.Contains(port)
            && _livePortNames.Contains(port, StringComparer.OrdinalIgnoreCase) && target.IsOpen && !target.IsBusy
            && !target.TimedSendEnabled && !target.IsCommandGroupRunning && Workspace.ActiveSession == target
            && target.IsInRightPane == right && session.RuntimeGeneration == generation
            && session.Settings is { BaudRate: 115200, DataBits: 8, Parity: System.IO.Ports.Parity.None, StopBits: System.IO.Ports.StopBits.One }
            && Workspace.Sessions.Count(s => string.Equals(s.PortName, port, StringComparison.OrdinalIgnoreCase) && s.IsInRightPane == right) == 1;
        if (!Current() || !(identity.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) ||
            identity.StartsWith("BTHMODEM\\", StringComparison.OrdinalIgnoreCase)))
        {
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("EarQuery.Invalid"), title);
            return;
        }
        if (!ThemedMessageDialog.Confirm(owner, string.Format(CultureInfo.CurrentCulture, GetResourceString("EarQuery.Confirm"), port), title)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        // Session slot 1 belongs only to this one-shot grant. The real GUID is checked again inside the transport lock.
        var operationId = Guid.NewGuid();
        var grant = new SerialActionGrant(SerialActionGrantScope.Write, binding, identity, deviceEpoch, 1,
            new HashSet<SerialActionKind> { SerialActionKind.SendHex }, DateTimeOffset.UtcNow.AddSeconds(6));
        var request = new SerialSendPreviewRequest(operationId.ToString("N"), binding, identity, deviceEpoch, 1,
            SendMode.Hex, EarVersionQuery.RequestHex, NewlinePolicy.None);
        bool Approved(bool held) => Current() && SerialActionPreview.SendHex(request, grant, new(
            [new(port, item!.DeviceInstanceId, _deviceEpochs.Read(port, identity), !item.IsHidden)], [new(binding, identity, deviceEpoch, 1, target.IsOpen, target.IsBusy)],
            [new(port, held ? SerialActionLeaseOwnership.HeldByOther : SerialActionLeaseOwnership.Free)], DateTimeOffset.UtcNow)).CanProceed;
        if (_operationLedger.Begin(operationId, port) != SerialActionCodes.Ok)
        {
            ThemedMessageDialog.ShowInfo(owner, GetResourceString("EarQuery.Invalid"), title);
            return;
        }
        EarVersionReply? result = null;
        try
        {
            result = await session.QueryVersionAsync(new(), generation,
                held => dispatcher.InvokeAsync(() => Approved(held), System.Windows.Threading.DispatcherPriority.Normal, timeout.Token).Task, timeout.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Program.DiagnosticLog?.Warning($"SPP version query unconfirmed: {ex.GetType().Name}");
        }
        finally { _operationLedger.Finish(operationId, result is not null && Current()); }
        if (owner.IsLoaded) ThemedMessageDialog.ShowInfo(owner, result is null || !Current() ? GetResourceString("EarQuery.Unknown") :
            string.Format(CultureInfo.CurrentCulture, GetResourceString("EarQuery.Result"), port, result.Major, result.Minor,
                GetResourceString("EarQuery." + result.Side)), title);
    }
}
