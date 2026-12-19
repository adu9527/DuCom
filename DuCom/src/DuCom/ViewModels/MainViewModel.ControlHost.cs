using System.IO;
using System.Windows.Threading;
using DuCom.Automation;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private readonly JobManager _controlJobs = new();
    private readonly AbSimulationCoordinator _abSimulation = new(TimeProvider.System);
    private readonly LogPageCursorTable _fullLogCursors = new();
    private CommandRegistry? _fullControlRegistry;
    private bool _controlFullEnabled;
    private bool _controlWritesEnabled;
    private bool _controlSerialReadEnabled;
    private string? _abLastRunResult;
    private bool _abLastRunSucceeded;
    private bool _abLastRunFlashed;
    private string? _abCliFirmwarePath;

    internal bool FullControlEnabled => _controlFullEnabled;
    internal bool ControlWritesEnabled => _controlWritesEnabled;
    internal bool ControlSerialReadEnabled => _controlSerialReadEnabled;
    internal bool ControlHasPendingLogGrant => _grant is { IsEnabled: true };
    internal JobManager ControlJobs => _controlJobs;

    internal void ConfigureFullControl(bool writesEnabled, bool serialReadEnabled)
    {
        _controlFullEnabled = true;
        _controlWritesEnabled = writesEnabled;
        _controlSerialReadEnabled = serialReadEnabled || writesEnabled;
        _fullControlRegistry = null;
    }

    private void RebuildControlRegistry()
    {
        _fullLogCursors.Reset();
        if (_controlFullEnabled)
        {
            _fullControlRegistry = null;
        }
        else
        {
            _controlCommands = CreateControlRegistry(this, _serialCapture, _grant);
        }
    }

    private CommandRegistry CreateFullControlRegistry()
    {
        List<CommandSpec> specs =
        [
            ViewCommands.Sidebar(() => IsSidebarVisible, value => IsSidebarVisible = value),
            BottomSendViewCommand.Create(() => IsBottomSendVisible, value => IsBottomSendVisible = value),
            .. DisplaySettingCommands.Create(this),
            .. CreateFullSettingsSpecs(),
            .. JobCommands.Create(_controlJobs),
        ];
        List<AsyncCommand> asyncCommands = [];
        if (_serialCapture is not null)
        {
            specs.AddRange(SerialSnapshotCommands.Create(_serialCapture));
            AddPortCommandSpecs(specs, asyncCommands);
            AddSerialSessionCommandSpecs(specs, asyncCommands);
            AddLogFileCommandSpecs(specs, asyncCommands);
        }
        AddGroupCommandSpecs(specs, asyncCommands);
        AddPluginCommandSpecs(specs, asyncCommands);
        AddFirmwareAbCommandSpecs(specs, asyncCommands);
        AddToolCommandSpecs(specs, asyncCommands);
        if (_grant is not null)
        {
            specs.AddRange(LogPageCommands.Create(_grant, _fullLogCursors));
        }

        return new CommandRegistry(specs, asyncCommands: asyncCommands, allowWrites: _controlWritesEnabled);
    }

    private Reply StartControlJob(
        Request request,
        string kind,
        Func<CancellationToken, Task<JobResult>> work,
        bool mutating = true,
        TimeSpan? timeout = null)
    {
        JobSnapshot? snapshot = _controlJobs.Start(kind, work, mutating, timeout);
        if (snapshot is null) return Reply.Error(request, "JOB_QUEUE_FULL");
        return Reply.Ok(request, new { jobId = snapshot.Id, kind = snapshot.Kind, state = snapshot.State });
    }

    private static Dispatcher ControlDispatcher =>
        System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

    private static Task<T> DispatchControlAsync<T>(Func<Task<T>> action)
    {
        Dispatcher dispatcher = ControlDispatcher;
        return dispatcher.CheckAccess()
            ? action()
            : dispatcher.InvokeAsync(action, DispatcherPriority.Normal).Task.Unwrap();
    }

    private static Task DispatchControlAsync(Func<Task> action)
    {
        Dispatcher dispatcher = ControlDispatcher;
        return dispatcher.CheckAccess()
            ? action()
            : dispatcher.InvokeAsync(action, DispatcherPriority.Normal).Task.Unwrap();
    }

    private static T DispatchControl<T>(Func<T> action)
    {
        Dispatcher dispatcher = ControlDispatcher;
        return dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action, DispatcherPriority.Normal);
    }

    private static bool TryNormalizeExistingFile(string? text, out string path)
    {
        path = string.Empty;
        if (!TryNormalizeLocalFilePath(text, out string full) || !File.Exists(full)) return false;
        path = full;
        return true;
    }
}
