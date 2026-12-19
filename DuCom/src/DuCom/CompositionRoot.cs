using DuCom.Core.Diagnostics;
using DuCom.Core.Ports;
using DuCom.Services;
using DuCom.ViewModels;
using DuCom.PluginHost.Core;

namespace DuCom;

internal sealed class CompositionRoot : IAsyncDisposable
{
    private readonly MainViewModel _mainViewModel;
    private readonly UiResponsivenessMonitor _uiResponsivenessMonitor;
    private readonly SerialLeaseCoordinator _serialLeases = new();

    public CompositionRoot()
    {
        MainViewModel? mainViewModel = null;
        mainViewModel = new MainViewModel(
            new WindowsPortDiscovery(),
            options => new LeaseAwareWorkspaceSession(new SerialWorkspaceSession(
                options.PortSettings,
                options.ReceiveDisplayMode,
                options.TimestampEnabled,
                options.LoggingEnabled,
                options.LogDirectory,
                options.LogRotationBytes,
                options.LogRotationEnabled,
                options.DisplayBudgetBytes,
                options.LogFileNameFormat,
                options.SendPrefixEnabled,
                options.SendPrefix,
                options.TimestampFormat,
                () => Math.Max(1, mainViewModel!.PrivateMemoryThresholdMiB) * 1024L * 1024L,
                SerialTraffic), _serialLeases));
        _mainViewModel = mainViewModel;
        _mainViewModel.AbLeases = _serialLeases;
        PrivateMemoryMonitorService memoryMonitor = new(
            () => _mainViewModel.PrivateMemoryMonitorEnabled,
            () => Math.Max(1, _mainViewModel.PrivateMemoryThresholdMiB),
            (name, exception) => Program.DiagnosticLog?.Error($"Background service '{name}' failed.", exception));
        _mainViewModel.AttachPrivateMemoryMonitor(memoryMonitor);
        memoryMonitor.Start();
        _uiResponsivenessMonitor = new UiResponsivenessMonitor(System.Windows.Application.Current.Dispatcher);
        _uiResponsivenessMonitor.Start();
    }

    public MainWindow CreateMainWindow() => new(_mainViewModel);

    public ViewModels.MainViewModel MainViewModel => _mainViewModel;
    public SerialLeaseCoordinator SerialLeases => _serialLeases;
    public SerialTrafficCounters SerialTraffic { get; } = new();

    private readonly CancellationTokenSource _controlStop = new();
    private Task? _controlLoop;

    internal void StartLocalControl(bool allowSerialRead, bool enableWrite = false)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        _mainViewModel.ConfigureFullControl(enableWrite, allowSerialRead);
        _mainViewModel.EnableLogSharingMenu();
        if (allowSerialRead || enableWrite)
        {
            _mainViewModel.EnableSerialSnapshotQueries(() =>
            {
                dispatcher.VerifyAccess();
                return _mainViewModel.CaptureSerialSnapshot(_serialLeases);
            });
        }
        _controlLoop = Automation.LocalPipe.ServeAsync((request, token) =>
            dispatcher.InvokeAsync(() => _mainViewModel.ControlCommands.DispatchRemoteAsync(request, token),
                System.Windows.Threading.DispatcherPriority.Normal, token).Task.Unwrap(), _controlStop.Token);
        _ = _controlLoop.ContinueWith(task => Program.DiagnosticLog?.Error("Local control stopped.", task.Exception!),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public async ValueTask DisposeAsync()
    {
        await _controlStop.CancelAsync().ConfigureAwait(false);
        if (_controlLoop is not null) await _controlLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _controlStop.Dispose();
        await _uiResponsivenessMonitor.DisposeAsync().ConfigureAwait(false);
        await _mainViewModel.DisposeAsync().ConfigureAwait(false);
    }
}
