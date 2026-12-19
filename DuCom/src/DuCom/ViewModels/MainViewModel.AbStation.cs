using CommunityToolkit.Mvvm.Input;
using DuCom.Services;
using DuCom.PluginHost.Core;
using DuCom.Core.Ports;
using DuCom.Core.Sessions;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace DuCom.ViewModels;

// Use monotonic elapsed time; dispatcher ticks only refresh the display.
internal sealed class AbBuildTimer(Action<TimeSpan> update, TimeProvider clock) : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private long? _start;
    private TimeSpan _elapsed;
    internal TimeSpan Elapsed => _start is long start ? _elapsed + clock.GetElapsedTime(start) : _elapsed;
    internal static string Format(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(long)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}")
        : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    internal void SetPaused(bool paused)
    {
        if (paused) Stop();
        else if (_start == null)
        {
            _start = clock.GetTimestamp();
            _timer.Tick += Refresh;
            _timer.Start();
        }
        update(Elapsed);
    }

    private void Refresh(object? sender, EventArgs args) => update(Elapsed);
    private void Stop()
    {
        _timer.Stop();
        _timer.Tick -= Refresh;
        _elapsed = Elapsed;
        _start = null;
    }
    public void Dispose() => Stop();
}

public partial class MainViewModel
{
    internal SerialLeaseCoordinator? AbLeases { get; set; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial string AbProgress { get; set; } = string.Empty;
    private int _abBusy;
    private AbBuildGate? _abGate;
    private Action? _pauseChanged;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool AbCanPause { get; set; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(AbIconSpinning))]
    public partial string AbStateIcon { get; set; } = "Idle";
    public bool AbIconSpinning => AbStateIcon=="Busy";
    internal static string AbPortPrompt(bool open,bool timed,bool commands,bool busy,bool usb) =>
        !open ? "Ab.Check" : timed ? "Ab.StopTimed" : commands ? "Ab.StopGroup" :
        busy ? "Ab.PortBusy" : !usb ? "Ab.UsbPort" : "Ab.Changed";
    private AbStartGate? _abProbe;
    public string AbPauseHint => !AbCanPause ? AbProgress : GetResourceString(_abProbe != null ? "Ab.StopWait" : _abGate?.Paused == true ? "Ab.Resume" : "Ab.Pause");
    [RelayCommand]
    private void AbPause()
    {
        if (!AbCanPause || _abExiting) return;
        if (_abProbe is { } probe)
        {
            probe.Withdraw();
            AbCanPause = false;
            _abStop?.Cancel();
            return;
        }
        if (_abGate is not { } gate) return;
        if (gate.Paused) gate.Resume(); else gate.Pause();
        _pauseChanged?.Invoke();
        OnPropertyChanged(nameof(AbPauseHint));
    }
    private bool _abExiting;
    private CancellationTokenSource? _abStop;
    internal async Task StopAbForExitAsync()
    {
        _abExiting = true;
        _abProbe?.Withdraw();
        if (_abStop == null) return;
        var running=RunAbCommand.ExecutionTask;
        Program.DiagnosticLog?.Information("[AB] shutdown.wait_cleanup");
        _abStop.Cancel();
        if (running==null) return;
        try { await running.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Program.DiagnosticLog?.Warning("[AB] shutdown.cleanup_unconfirmed " + ex.GetType().Name);
        }
    }

    // Keep the original lease until the original tab has actually reopened. Never start
    // a new session by port name: the same COM number may now belong to another device.
    internal static async Task ReopenAbPortAsync(SerialLeaseCoordinator leases, SerialLeaseSnapshot lease,
        SessionViewModel target, Func<bool> sameClosedSession, AbTrace trace, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!lease.RestoreSession || !lease.SessionWasOpen || !sameClosedSession() || target.IsOpen || target.IsBusy ||
            !lease.Port.Equals(target.PortName,StringComparison.OrdinalIgnoreCase) ||
            leases.GetOwned("ducom.ab","local",lease.LeaseId)!=lease) throw new InvalidOperationException("RESTORE_CHANGED");
        trace.Mark("port.restore_start",$"port={target.PortName} baud={target.BaudRate}");
        await leases.RunAsOwnerAsync(lease.LeaseId, async () =>
        {
            var opened = await target.OpenAsync(token);
            trace.Mark("port.restore_result",$"result={opened} open={target.IsOpen}");
            if (opened!=PortCommandResult.Succeeded || !target.IsOpen) throw new InvalidOperationException("REOPEN_FAILED");
        });
        trace.Mark("port.reopened",$"open={target.IsOpen} baud={target.BaudRate}");
    }

    internal static string? PickAbFirmware(Func<Microsoft.Win32.OpenFileDialog,bool?> show, string title, string filter)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = title, Filter = filter, CheckFileExists = true, AddExtension = false, Multiselect = false
        };
        return show(picker) == true ? picker.FileName : null;
    }
    private bool CanRunAb(string? mode) => CanToggleAbFlash && (mode!="start" || HasAbProject) &&
        _ab.AllowsMode(mode=="start" ? _abSteps.Mode : mode);
    [RelayCommand(CanExecute = nameof(CanRunAb))]
    private async Task RunAbAsync(string? mode)
    {
        // Also guard direct command invocations and already-open menus.
        if (!CanRunAb(mode) || Interlocked.Exchange(ref _abBusy, 1) != 0) return;
        if (mode=="start") mode=_abSteps.Mode;
        var speed=_abSpeed;
        bool rebuild=mode is "rebuild" or "rebuild-flash";
        OnPropertyChanged(nameof(CanToggleAbFlash));
        OnPropertyChanged(nameof(CanArmAbErase));
        using var stop = _abStop = new CancellationTokenSource();
        var token = stop.Token;
        bool Enabled() => !token.IsCancellationRequested && !_abExiting;
        var trace = NewAbTrace();
        var owner = Application.Current.MainWindow;
        AbStateIcon = "Busy";
        string caption = "", result = "CANCELLED";
        AbStation? launchedStation=null;
        bool flashed=false;
        var selectFirmware = mode == "firmware";
        var flash = selectFirmware || mode is "flash" or "only" or "rebuild-flash";
        var target = Workspace.ActiveSession;
        var generation = target?.WorkspaceSession.RuntimeGeneration;
        var eraseGeneration = flash ? _eraseGeneration : null;
        ClearAbErase();
        var settings = target?.WorkspaceSession.Settings;
        SerialActionPolicy.TryCanonicalPort(target?.PortName, out var port);
        port ??= "";
        string identity = AvailablePorts.FirstOrDefault(x => x.PortName == port)?.DeviceInstanceId ?? "";
        int epoch = _deviceEpochs.Read(port, identity);
        var leases = AbLeases;
        var tools = _ab;
        bool Same() => !_abExiting && epoch > 0 && _deviceEpochs.Read(port, identity) == epoch && owner.IsLoaded &&
            identity.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && _livePortNames.Contains(port, StringComparer.OrdinalIgnoreCase) &&
            AvailablePorts.Count(x => x.PortName == port && x.DeviceInstanceId == identity && !x.IsHidden) == 1 && !_hiddenPorts.Contains(port) &&
            target is { IsBusy:false, IsCommandGroupRunning:false, TimedSendEnabled:false } && target.PortName == port &&
            target.WorkspaceSession.Settings == settings && Workspace.Sessions.Contains(target) && Workspace.Sessions.Count(s => s.PortName == port) == 1;
        bool Ready() => Enabled() && Same() && target!.IsOpen && target == Workspace.ActiveSession && generation.HasValue &&
            target.WorkspaceSession.RuntimeGeneration == generation && leases is not null && !leases.SnapshotHeldPorts([port])[0];
        string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture,GetResourceString(key),args);
        void Show(string key)
        {
            caption = GetResourceString(key);
            if (key=="Ab.Finished") AbStateIcon="Success";
            AbProgress = StatusMessage = caption;
            AbDetail = "";
            OnPropertyChanged(nameof(AbPauseHint));
        }
        try
        {
            trace.Mark("request", $"mode={mode} port={port} baud={settings?.BaudRate} epoch={epoch} open={target?.IsOpen} auto={tools.AutoStart} restore={tools.Restore}");
            var choice = AbCurrent;
            if (!selectFirmware && choice == null) { result = "NO_PROJECT"; Show("Ab.Open"); return; }
            string? settingName=null;
            if (!Enabled()) throw new InvalidOperationException("TASK_CANCELLED");
            string? selectedFile = null;
            if (selectFirmware)
            {
                if (_abCliFirmwarePath is { Length: > 0 } cliFirmware)
                {
                    selectedFile = cliFirmware;
                    _abCliFirmwarePath = null;
                }
                else
                {
                    selectedFile = PickAbFirmware(picker => picker.ShowDialog(owner),
                        GetResourceString(eraseGeneration.HasValue ? "Ab.SelectEraseFirmware" : "Ab.SelectFirmware"),
                        GetResourceString("Ab.FirmwareFilter"));
                }
                if (string.IsNullOrEmpty(selectedFile))
                {
                    result = "PICK_CANCELLED"; Show("Ab.CancelledSelection"); return;
                }
                if (!Ready()) { result = "PORT_NOT_READY"; Show(target?.IsOpen == true ? "Ab.Changed" : "Ab.Check"); return; }
            }
            if (flash && !File.Exists(tools.Downloader)) { result="CHECK_Downloader.exe"; Show("Ab.NeedDownloader"); return; }
            if (flash && choice!=null)
            {
                var selection=new AbSettingSelection(choice.Path);
                if (!selectFirmware || string.Equals(Path.GetDirectoryName(selectedFile),selection.Bin,StringComparison.OrdinalIgnoreCase))
                    settingName=await Task.Run(selection.RequireName,token);
            }
            trace.Mark("user.click", $"singleTarget={port} quietLaunch={tools.Quiet} targetIndex={(selectFirmware ? -1 : Array.IndexOf(AbTargets,choice!.Target))} erase={eraseGeneration.HasValue}");
            OnPropertyChanged(nameof(ShowAbStrip));
            Directory.CreateDirectory(AbProfile.Home);
            using var exclusive = new FileStream(Path.Combine(AbProfile.Home,"station.lock"), FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            // Only a user-requested flash can start the native background protocol.
            // Never fall back to an existing window, UI automation or an XMaker command.
            if (flash)
            {
                Show("Ab.RecoveryCheck");
                try { await Task.Run(() => AbStation.CheckInterrupted(tools,trace),token); }
                catch (InvalidOperationException ex) when (ex.Message == "RECOVERY_CHANGED")
                {
                    result = "RECOVERY_CHANGED"; trace.Mark("recovery.manual_required"); Show("Ab.Pending");
                    return;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!Enabled()) throw new InvalidOperationException("TASK_CANCELLED");
            if (eraseGeneration.HasValue && eraseGeneration!=generation)
            {
                result="SESSION_CHANGED"; Show("Ab.Changed"); return;
            }
            if (flash && !Ready())
            {
                result = "PORT_NOT_READY";
                var prompt=AbPortPrompt(target?.IsOpen==true, target?.TimedSendEnabled==true,
                    target?.IsCommandGroupRunning==true, target?.IsBusy==true || (port.Length>0 && leases?.SnapshotHeldPorts([port])[0]==true),
                    identity.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase));
                Show(prompt);
                trace.Mark("port.prompt",$"key={prompt}");
                return;
            }
            AbStation run;
            if (selectedFile != null)
            {
                Show("Ab.PrepareFirmware");
                run = await Task.Run(() => AbStation.FromFirmware(tools,selectedFile,trace,token),token);
                _abOutput=Path.GetDirectoryName(selectedFile);
                trace.Mark("firmware.selected",$"bytes={new FileInfo(run.Firmware).Length} source=picker");
            }
            else
            {
                run = await Task.Run(() => new AbStation(tools,choice!,trace.Id),token);
                var cached = rebuild ? null : _lastBuild ?? await Task.Run(() => run.PreviousBuild(trace),token);
                if (rebuild) { _lastBuild = null; run.StoreBuild(trace,invalidate:true); }
                bool reused = false;
                Show("Ab.CheckInputs");
                _abOutput = run.Run;
                var gate = _abGate = new AbBuildGate();
                AbBuildTimer? buildTimer = null;
                void DisplayBuildTime(TimeSpan elapsed)
                {
                    var label = gate.Paused ? GetResourceString("Ab.Paused") : caption;
                    AbProgress = StatusMessage = $"{label} · {AbBuildTimer.Format(elapsed)}";
                }
                AbStateIcon = "Build"; AbCanPause = true;
                OnPropertyChanged(nameof(AbPauseHint));
                _pauseChanged = () =>
                {
                    trace.Mark(gate.Paused ? "build.pause" : "build.resume");
                    AbStateIcon = gate.Paused ? "Paused" : "Build";
                    if (buildTimer != null) buildTimer.SetPaused(gate.Paused);
                    else AbProgress = StatusMessage = gate.Paused ? GetResourceString("Ab.Paused") : caption;
                };
                try
                {
                    if (cached != null) reused = await Task.Run(() => run.Reuse(cached,gate,token),token);
                    trace.Mark("build.cache",$"hit={reused} forced={rebuild}");
                    if (!reused)
                    {
                        _lastBuild = null;
                        if (mode == "only") { result = "NO_BUILD"; Show("Ab.NoBuild"); return; }
                        if (!Enabled()) throw new InvalidOperationException("TASK_CANCELLED");
                        caption = GetResourceString("Ab.Compiling");
                        buildTimer = new AbBuildTimer(DisplayBuildTime, TimeProvider.System);
                        buildTimer.SetPaused(gate.Paused);
                        await Task.Run(() => run.BuildAsync(rebuild,trace,gate,token,cached),token);
                    }
                    while (gate.Paused) await gate.WaitAsync(token);
                }
                finally
                {
                    buildTimer?.Dispose();
                    AbCanPause = false; _abGate = null; _pauseChanged = null; AbStateIcon = "Busy";
                }
                if (!Enabled()) throw new InvalidOperationException("TASK_CANCELLED");
                _abOutput = Path.GetDirectoryName(run.Firmware);
                if (!reused) run.StoreBuild(trace);
                _lastBuild = reused ? cached : run;
                Show(reused ? "Ab.Cached" : "Ab.Success");
                if (buildTimer != null)
                {
                    DisplayBuildTime(buildTimer.Elapsed);
                    OnPropertyChanged(nameof(AbPauseHint));
                }
                if (!flash) { result = "BUILT"; AbDetail = run.Firmware; return; }
            }
            trace.Mark("handoff.check");
            trace.Mark("ipc.stage",$"erase={eraseGeneration.HasValue} speed={speed} downloaderVersion={AbProfile.ToolVersion(tools.Downloader)} source={(selectFirmware ? "picker" : "project")}");
            await Task.Run(() => run.StageBackground(port,token,eraseGeneration.HasValue,speed,settingName),token);
            if (!Ready())
            {
                trace.Mark("handoff.blocked", $"active={target == Workspace.ActiveSession} same={Same()} epoch={_deviceEpochs.Read(port,identity) == epoch} generation={target?.WorkspaceSession.RuntimeGeneration == generation} settings={target?.WorkspaceSession.Settings == settings} open={target?.IsOpen} busy={target?.IsBusy} held={leases?.SnapshotHeldPorts([port])[0]} enabled={Enabled()}");
                throw new InvalidOperationException("SESSION_CHANGED");
            }
            Show("Ab.Transfer");
            var lease = await leases!.RunPortOperationAsync(port, () => leases.Acquire("ducom.ab","local",trace.Id,port,identity,tools.Restore,true));
            bool closed = false, restoreAttempted = false;
            RawTrafficSubscription? tap = null;
            var receiveWindow = new System.Diagnostics.Stopwatch();
            try
            {
                trace.Mark("lease.acquired");
                if (!Enabled() || !Same() || target != Workspace.ActiveSession || target!.WorkspaceSession.RuntimeGeneration != generation) throw new InvalidOperationException("SESSION_CHANGED");
                await target.CloseAsync();
                closed = !target.IsOpen;
                trace.Mark("port.closed", $"closed={closed} generationCleared={!target.WorkspaceSession.RuntimeGeneration.HasValue}");
                if (!closed || target.WorkspaceSession.RuntimeGeneration.HasValue || !Same()) throw new InvalidOperationException("CLOSE_FAILED");
                await Task.Delay(450,token);
                if (!Same() || !Enabled() || target.IsOpen || target != Workspace.ActiveSession) throw new InvalidOperationException("SESSION_CHANGED");
                trace.Mark("port.handoff_ready", "settleMs=450");
                var probe = _abProbe = new AbStartGate();
                Show("Ab.Waiting");
                void Progress(string key)
                {
                    if (!Enabled()) return;
                    AbCanPause = probe.Pending && key is ("Ab.Probing" or "Ab.WaitReady" or "Ab.Scan");
                    AbStateIcon = AbCanPause ? "Wait" : "Busy";
                    Show(key);
                }
                bool Connected() => Same() && Enabled() && target == Workspace.ActiveSession && !target.IsOpen && !target.IsBusy;
                async Task RestorePortAsync()
                {
                    if (restoreAttempted || !tools.Restore || !Connected()) return;
                    restoreAttempted=true;
                    closed=false;
                    AbDetail=GetResourceString("Ab.Reopen");
                    // Subscribe before opening: the device may print its boot log during the exit grace period.
                    try { tap=target.WorkspaceSession.RawTaps.Subscribe(new RawTrafficSubscriptionOptions { Id = "ab-" + trace.Id, MaximumBytes = 262144 }); }
                    catch (InvalidOperationException ex) { trace.Mark("rx.unavailable",$"code={AbTrace.Reason(ex)}"); }
                    await ReopenAbPortAsync(leases,lease,target,Connected,trace,token);
                    receiveWindow.Start();
                    if (!Same() || !target.IsOpen) throw new InvalidOperationException("RESTORE_CHANGED");
                    Show("Ab.Finished");
                    AbDetail=GetResourceString("Ab.Listen");
                }
                launchedStation=run;
                result = await AbBackgroundBurn.RunAsync(run,port,Connected,() => Same() && target == Workspace.ActiveSession && !target.IsOpen,Progress,value =>
                {
                    if (!Enabled()) return;
                    AbCanPause=false;
                    AbStateIcon="Busy";
                    AbProgress = StatusMessage = $"{GetResourceString("Ab.Writing")} {value:0.##}%";
                    AbDetail = GetResourceString("Ab.WriteHint");
                    OnPropertyChanged(nameof(AbPauseHint));
                },trace,probe,tools.Restore ? RestorePortAsync : null,token);
                AbCanPause = false;
                trace.Mark("download.return", "state=" + result);
                // The transfer and the subsequent port restoration are separate outcomes.
                flashed = result is "DOWNLOADED" or "IPC_RELEASE_UNCONFIRMED";
                if (!flashed) throw new InvalidOperationException(result);
                trace.Mark("flash.success",$"exited={run.Exited} released={run.Released}");
                Show("Ab.Finished");
                // A resident Downloader may release COM before its process exits.
                if (!run.Released || !tools.Restore)
                {
                    trace.Mark("port.restore_skipped",$"enabled={tools.Restore} exited={run.Exited} free={run.Released} same={Connected()}");
                    AbDetail = !run.Released && tools.Restore ? GetResourceString("Ab.SuccessPort") : !run.Exited ? GetResourceString("Ab.SuccessRelease") : "";
                    return;
                }
                // The port may be held until normal exit. Never reopen twice or steal focus.
                if (!restoreAttempted) await RestorePortAsync();
                if (!restoreAttempted || !Same() || !target.IsOpen) throw new InvalidOperationException("RESTORE_CHANGED");
                if (tap==null) { AbDetail=GetResourceString("Ab.SuccessLog"); return; }
                AbDetail = GetResourceString("Ab.Listen");
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                // Count the downloader grace period inside the existing eight-second RX budget.
                wait.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1L,8000L-receiveWindow.ElapsedMilliseconds)));
                long bytes = 0;
                try
                {
                    while (!wait.IsCancellationRequested && target.IsOpen && bytes == 0)
                    {
                        var batch = await tap.ReadAsync(wait.Token);
                        if (batch.IsDisposed || batch.Fault is not null) throw new InvalidOperationException("TAP_FAILED");
                        bytes = batch.Records.Where(r => r.Direction == RawTrafficDirection.Rx && r.Cursor.Generation == target.WorkspaceSession.RuntimeGeneration).Sum(r => (long)r.Bytes.Length);
                    }
                }
                catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
                if (!Same() || !target.IsOpen) throw new InvalidOperationException("SESSION_LOST");
                result = bytes > 0 ? "RX_OK" : "NO_RX";
                trace.Mark("rx.check", $"receivedBytes={bytes} budgetMs=8000");
                Show("Ab.Finished");
                AbDetail = GetResourceString(bytes > 0 ? "Ab.Received" : "Ab.Silent") + " · " + trace.Id;
            }
            finally
            {
                try
                {
                    tap?.Dispose();
                    if (closed && (!run.Launched || (tools.Restore && run.Released && result != "DOWNLOADED")) && Same() && target==Workspace.ActiveSession && !target!.IsOpen)
                    {
                        trace.Mark("rollback.reopen");
                        await leases.RunAsOwnerAsync(lease.LeaseId, async () => { var restored = await target.OpenAsync(); trace.Mark("rollback.result",restored.ToString()); });
                    }
                }
                finally { leases.Release(lease.LeaseId); trace.Mark("lease.released", $"vendorStarted={run.Launched} vendorExited={run.Exited}"); }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (flashed)
            {
                result=AbTrace.Reason(ex);
                trace.Mark("flash.postcheck_warning",$"code={result}");
                Show("Ab.Finished");
                AbDetail=GetResourceString(target?.IsOpen==true ? "Ab.SuccessLog" : "Ab.SuccessPort");
                return;
            }
            if (token.IsCancellationRequested)
            {
                result = _abExiting ? "EXIT_DETACHED" : "WAIT_DETACHED";
                if (!_abExiting) Show(launchedStation is { Launched:true, Exited:false } ? "Ab.VendorOpen" : "Ab.Detached");
                return;
            }
            trace.Fault(ex); result = AbTrace.Reason(ex);
            Show(result switch
            {
                _ when launchedStation is { Launched:true, Exited:false } => "Ab.VendorOpen",
                "IPC_SERIAL_TX_ERROR" => "Ab.VendorTxError", "IPC_SERIAL_RX_ERROR" => "Ab.VendorRxError",
                "IPC_STARTUP_EXIT" => "Ab.StartupExit",
                "BUILD_TEMP_UNAVAILABLE" => "Ab.BuildTemp",
                "PREBUILD_INCOMPLETE" => "Ab.PrebuildFailed",
                "UNSUPPORTED_LAYOUT" or "HOOK_CHANGED" or "UNVERIFIED_HOOK" or "CUSTOM_BUILD" => "Ab.UnsupportedBuild",
                "CONFIG_MISSING" or "CHECK_Downloader.config" => "Ab.ConfigMissing",
                "CONFIG_FORMAT" or "CONFIG_DRIFT" => "Ab.ConfigMismatch",
                "IPC_PROGRESS_TIMEOUT" when _abProbe?.Committed!=true => "Ab.ScanTimeout",
                "IPC_HANDSHAKE_TIMEOUT" => "Ab.NoHandshake", "IPC_READY_TIMEOUT" => "Ab.NotReady",
                "IPC_SCAN_UNVERIFIED" or "IPC_UNEXPECTED_ACTIVITY" => "Ab.IpcUnknown",
                "IPC_RELEASE_UNCONFIRMED" => "Ab.ReleaseUnknown", "SETTING_MISSING" => "Ab.NoSetting",
                _ when result.StartsWith("SETTING_",StringComparison.Ordinal) => "Ab.ConfigReadError",
                "INVALID_FIRMWARE" => "Ab.InvalidFirmware", "CHECK_Downloader.exe" => "Ab.NeedDownloader",
                "REOPEN_FAILED" => "Ab.ReopenFailed", "INPUTS_CHANGED" => selectFirmware ? "Ab.InvalidFirmware" : "Ab.NoBuild",
                "SESSION_CHANGED" => "Ab.Changed", "CLOSE_IDE" => "Ab.CloseIde", "CLOSE_DOWNLOADER" => "Ab.ToolRunning",
                "RECOVERY_CHANGED" or "RECOVERY_REQUIRED" => "Ab.Pending", "MULTIPLE_PORTS" => "Ab.SingleOnly",
                "IPC_VENDOR_ERROR" => "Ab.FlashFailed",
                _ when result.StartsWith("BUILD_EXIT_",StringComparison.Ordinal) || result.StartsWith("NO_FRESH_",StringComparison.Ordinal) => "Ab.BuildFailed",
                _ when _abProbe?.Committed == true => "Ab.IpcUnknown",
                _ => "Ab.Error"
            });
            AbDetail = Format("Ab.Uncertain",$"{result} · {trace.Id}",(selectFirmware ? launchedStation?.Run : _abOutput) ?? "—");
            if (launchedStation is {Launched:true, Exited:false}) AbDetail=GetResourceString("Ab.VendorOpen")+"\n"+AbDetail;
        }
        finally
        {
            _abLastRunResult = result;
            _abLastRunSucceeded = flashed || result == "BUILT";
            _abLastRunFlashed = flashed;
            _abCliFirmwarePath = null;
            OnPropertyChanged(nameof(AbRecoveryNeeded));
            AbCanPause = false;
            _abProbe?.Withdraw(); _abProbe = null;
            AbStateIcon = flashed || result=="BUILT" ? "Success" : result is "WAIT_DETACHED" or "EXIT_DETACHED" or "PICK_CANCELLED" ? "Idle" : "Error";
            OnPropertyChanged(nameof(AbPauseHint));
            _abStop = null;
            Interlocked.Exchange(ref _abBusy,0);
            OnPropertyChanged(nameof(ShowAbStrip));
            OnPropertyChanged(nameof(CanToggleAbFlash));
            OnPropertyChanged(nameof(CanArmAbErase));
            trace.Mark("end", $"result={result} open={target?.IsOpen}");
        }
    }
}
