using DuCom.Core.Logging;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Core.Sessions;
using DuCom.Core.Storage;
using DuCom.PluginHost.Core;

namespace DuCom.Services;

internal sealed class LeaseAwareWorkspaceSession(IWorkspaceSession inner, SerialLeaseCoordinator leases) : IWorkspaceSession
{
    private SessionFaultSnapshot? _openFault;

    internal Task<EarVersionReply?> QueryVersionAsync(EarVersionQuery query, Guid generation,
        Func<bool, Task<bool>> stillApproved, CancellationToken token) => leases.RunPortOperationAsync(Settings.PortName, async () =>
        {
            token.ThrowIfCancellationRequested();
            bool held = leases.SnapshotHeldPorts([Settings.PortName])[0];
            if (inner is not SerialWorkspaceSession serial || RuntimeGeneration != generation ||
                !await stillApproved(held).ConfigureAwait(false) || held || token.IsCancellationRequested)
                throw new InvalidOperationException("Approval no longer valid.");
            return await serial.QueryVersionAsync(query, generation, token).ConfigureAwait(false);
        });
    public string RuntimeId => inner.RuntimeId;
    public Guid? RuntimeGeneration => inner.RuntimeGeneration;
    public SerialPortSettings Settings => inner.Settings;
    public SerialSessionStatusSnapshot Status => _openFault is { } fault ? inner.Status with { Fault = fault } : inner.Status;
    public string LogDirectory => inner.LogDirectory;
    public string? CurrentLogFilePath => inner.CurrentLogFilePath;
    public event EventHandler<SessionWarningEventArgs>? Warning { add => inner.Warning += value; remove => inner.Warning -= value; }
    public SessionTapHub DisplayTaps => inner.DisplayTaps;
    public SessionRawTapHub RawTaps => inner.RawTaps;
    public Task<PortCommandResult> OpenAsync(CancellationToken cancellationToken = default) => leases.RunPortOperationAsync(Settings.PortName, async () =>
    {
        _openFault = null;
        if (!leases.CanUse(Settings.PortName))
        {
            _openFault = new SessionFaultSnapshot("SerialLease", $"串口 {Settings.PortName} 正被插件任务占用，请等待任务结束后重试。 / Serial port is leased by a plugin task.");
            return PortCommandResult.Faulted;
        }

        return await inner.OpenAsync(cancellationToken);
    });
    public Task<PortCommandResult> CloseAsync(CancellationToken cancellationToken = default) => inner.CloseAsync(cancellationToken);
    public Task ApplySettingsAsync(SerialPortSettings settings, CancellationToken cancellationToken = default) => leases.RunPortOperationAsync(Settings.PortName, async () => { Demand(); await inner.ApplySettingsAsync(settings, cancellationToken); return true; });
    public ValueTask SendAsync(SendMode mode, string text, NewlinePolicy newline, CancellationToken cancellationToken = default) => new(leases.RunPortOperationAsync(Settings.PortName, async () => { Demand(); await inner.SendAsync(mode, text, newline, cancellationToken); return true; }));
    public LineStoreSnapshot GetDisplaySnapshot(LineCursor? after, int maxCount) => inner.GetDisplaySnapshot(after, maxCount);
    public bool HasPendingDisplayDataOverLimit(LineCursor? after, int maxCount, int maxCharacters) => inner.HasPendingDisplayDataOverLimit(after, maxCount, maxCharacters);
    public LineStoreSnapshot GetLatestDisplaySnapshot(int maxCount, int maxCharacters) => inner.GetLatestDisplaySnapshot(maxCount, maxCharacters);
    public void ClearDisplay() => inner.ClearDisplay();
    public void SetMemoryPressure(bool active) => inner.SetMemoryPressure(active);
    public Task<IReadOnlyList<SessionLogFileSnapshot>> CreateLogSnapshotAsync(CancellationToken cancellationToken = default) => inner.CreateLogSnapshotAsync(cancellationToken);
    public ValueTask DisposeAsync() => inner.DisposeAsync();
    private void Demand() { if (!leases.CanUse(Settings.PortName)) throw new InvalidOperationException($"Serial port '{Settings.PortName}' is leased by a plugin task."); }
}
