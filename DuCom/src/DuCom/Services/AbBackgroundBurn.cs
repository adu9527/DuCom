using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace DuCom.Services;

internal static class AbBackgroundBurn
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet { public nuint Tag; public int Length; public nint Data; }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint SendMessageTimeoutW(nint window,uint msg,nint sender,ref Packet packet,uint flags,uint ms,out nuint result);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window,uint message,nint w,nint l);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,uint disposition,uint attributes,nint template);
    private static bool Available(string port)
    {
        // Test the same exclusive read/write access as the session, not just metadata access.
        using var file = CreateFileW(@"\\.\"+port,0xC0000000,0,0,3,128,0);
        return !file.IsInvalid;
    }
    internal static string? ReadPacket(nint data)
    {
        if (data==0) return null;
        var packet=Marshal.PtrToStructure<Packet>(data);
        if (packet.Data==0 || packet.Length is <=0 or >65536) return null;
        var bytes=new byte[packet.Length];
        Marshal.Copy(packet.Data,bytes,0,bytes.Length);
        return AbWire.Decode(bytes);
    }
    internal static bool Send(nint window,string command,uint timeout)
    {
        var bytes=AbWire.Encoding936.GetBytes(command);
        // V1.7.5 allocates the converted GBK bytes plus a NUL and passes the full buffer length.
        var packet=new Packet{Length=bytes.Length+1,Data=Marshal.AllocHGlobal(bytes.Length+1)};
        try
        {
            Marshal.Copy(bytes,0,packet.Data,bytes.Length);
            Marshal.WriteByte(packet.Data,bytes.Length,0);
            return SendMessageTimeoutW(window,0x4a,0,ref packet,0x20,timeout,out _)!=0;
        }
        finally { Marshal.FreeHGlobal(packet.Data); }
    }

    // Created and disposed on the WPF dispatcher. No file I/O or nested send in WndProc.
    private const int ExitGraceMs=2500;
    // 2.0.10 diagnostic build: compare the normal flash handoff with 2.0.9.
    // Keep CloseCom, the observation window and the erase path unchanged.
    internal enum ExitPolicy { DelayedClose, ObserveNormalFlash }
    internal const ExitPolicy CurrentExitPolicy=ExitPolicy.ObserveNormalFlash;
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    internal static Task<string> RunAsync(AbStation station,string port,Func<bool> same,Func<bool> canRestore,Action<string> show,Action<decimal> percent,AbTrace trace,AbStartGate gate,Func<Task>? restorePort,CancellationToken token) =>
        RunSessionAsync(new VendorSession(station,port),port,same,canRestore,show,percent,trace,gate,token,station.EraseBeforeFlash,restorePort,CurrentExitPolicy);

    internal interface ISession : IDisposable
    {
        int ProcessId { get; }
        bool Exited { get; }
        int ExitCode { get; }
        void Launch(nint host);
        void VerifyInputs();
        string ReadRunState();
        bool PortAvailable();
        void WaitForExit();
        bool RequestExit();
        bool WaitForNaturalExit();
        void RecordRelease(bool available);
    }
    private sealed class VendorSession(AbStation station,string port) : ISession
    {
        private Process? _child;
        public int ProcessId => _child!.Id;
        public bool Exited => _child!.HasExited;
        public int ExitCode => _child!.ExitCode;
        public void Launch(nint host) => _child=station.LaunchBackground(host);
        public void VerifyInputs() => station.CheckBeforeSend();
        public string ReadRunState() => AbStation.ReadRunState(station.DownloadLogs,port,station.EraseBeforeFlash);
        public bool PortAvailable() => Available(port);
        public void WaitForExit() => _child!.WaitForExit(1600);
        public bool RequestExit()
        {
            _child!.Refresh();
            return !Exited && _child.CloseMainWindow();
        }
        public bool WaitForNaturalExit() => _child!.WaitForExit(1200);
        public void RecordRelease(bool available) => station.RecordRelease(Exited,available);
        public void Dispose() => _child?.Dispose();
    }
    internal static async Task<string> RunSessionAsync(ISession session,string port,Func<bool> same,Func<bool> canRestore,Action<string> show,Action<decimal> percent,AbTrace trace,AbStartGate gate,CancellationToken token,bool eraseBeforeFlash=false,Func<Task>? restorePort=null,ExitPolicy exitPolicy=ExitPolicy.DelayedClose)
    {
        using var child=session;
        var events=Channel.CreateBounded<(nint Sender,string Text)>(128);
        var wire=new AbWire(port,eraseBeforeFlash);
        bool eraseShown=false;
        bool deviceFoundShown=false;
        bool overflow=false;
        int startupFrames=0;
        using var source=new HwndSource(new HwndSourceParameters("DuComBurn_"+trace.Id){WindowStyle=0,Width=0,Height=0});
        nint Hook(nint hwnd,int msg,nint sender,nint data,ref bool handled)
        {
            if (msg!=0x4a || data==0) return 0;
            handled=true;
            if (ReadPacket(data) is not { Length:>0 } text) return 0;
            if (!events.Writer.TryWrite((sender,text))) {overflow=true;return 0;}
            return 1;
        }
        source.AddHook(Hook);
        var host=source.Handle;
        show("Ab.Probing");
        if (!same() || !gate.Pending) return "SESSION_CHANGED";
        await Task.Run(()=> { token.ThrowIfCancellationRequested(); child.Launch(host); },token);
        bool Owns(nint w) => w!=0 && !child.Exited && GetWindowThreadProcessId(w,out uint pid)!=0 && pid==child.ProcessId;
        // Only observe handles belonging to this launch; no titles, contents or focus changes.
        (bool Main,bool Popup)? previousWindow=null;
        void ObserveWindow(string phase,bool changesOnly=false)
        {
            if (!Owns(wire.Window)) return;
            var popup=GetLastActivePopup(wire.Window);
            var current=(Main:IsWindowVisible(wire.Window),Popup:popup!=wire.Window && Owns(popup) && IsWindowVisible(popup));
            if (!changesOnly || previousWindow!=current)
                trace.Mark("ipc.window_sample",$"phase={phase} main={current.Main} ownedPopup={current.Popup}");
            previousWindow=current;
        }
        trace.Mark("ipc.launch",$"pid={child.ProcessId} policy={exitPolicy}");
        bool free=false;
        var clock=Stopwatch.StartNew();
        var last=TimeSpan.Zero;
        string outcome="IPC_TIMEOUT";
        bool terminal=false;
        Task<bool>? readable=null;
        Task? healthCheck=null;
        int batch=0;
        try
        {
            while (clock.Elapsed<TimeSpan.FromMinutes(10))
            {
                // Bound each synchronous drain so a burst cannot starve rendering or input.
                if (batch>=16)
                {
                    batch=0;
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                token.ThrowIfCancellationRequested();
                if (overflow) {outcome="IPC_OVERFLOW";break;}
                if (child.Exited)
                {
                    trace.Mark("ipc.exit",$"code={child.ExitCode} handshake={wire.Window!=0} sent={wire.Sent} phase={wire.Phase}");
                    outcome=wire.Window==0 ? "IPC_STARTUP_EXIT" : "IPC_EXIT";
                    break;
                }
                if (!same()) {outcome="SESSION_CHANGED";break;}
                if (clock.Elapsed-last>TimeSpan.FromSeconds(wire.InFlight?60:20)) {outcome=wire.Window==0?"IPC_HANDSHAKE_TIMEOUT":wire.InFlight?"IPC_PROGRESS_TIMEOUT":"IPC_READY_TIMEOUT";break;}
                if (!events.Reader.TryRead(out var item))
                {
                    // Keep one channel wait and one watchdog. Frames wake the WPF
                    // continuation immediately; only silent peers need the timer.
                    batch=0;
                    readable ??= events.Reader.WaitToReadAsync(token).AsTask();
                    if (healthCheck==null || healthCheck.IsCompleted) healthCheck=Task.Delay(200,token);
                    if (await Task.WhenAny(readable,healthCheck)==readable) readable=null;
                    continue;
                }
                batch++;
                var wasScanning=wire.Scanning;
                var wasWriting=wire.Writing;
                var previous=wire.Percent;
                var window=wire.Window;
                if (item.Sender==0 || Owns(item.Sender))
                {
                    var accepted=wire.Receive(item.Text,Owns);
                    if (accepted && wasScanning && wire.TargetSeen && !deviceFoundShown &&
                        item.Text.StartsWith("DownSta|",StringComparison.Ordinal) && wire.Phase is "init" or "ready")
                    {
                        deviceFoundShown=true;
                        show("Ab.DeviceFound");
                        trace.Mark("ipc.device_found",$"phase={wire.Phase}");
                    }
                    if (++startupFrames<=24 || wire.Result!=null)
                    {
                        var tag=item.Text.Split('|',2)[0];
                        if (tag is not ("StartOK" or "DevChange" or "DownSta" or "Error")) tag="other";
                        trace.Mark("ipc.frame",$"kind={tag} accepted={accepted} target={wire.TargetSeen} ready={wire.Ready} phase={wire.Phase} scan={wire.Scanning} write={wire.Writing}");
                    }
                }
                if (window==0 && wire.Window!=0) {trace.Mark("ipc.handshake");show("Ab.WaitReady");last=clock.Elapsed;}
                if (wire.Result!=null) { outcome=wire.Result;terminal=outcome=="DOWNLOADED" || (outcome=="IPC_VENDOR_ERROR" && wire.TargetFailure);break; }
                if (wire.ScanPending)
                {
                    // BackMode can already be scanning before we submit a command. Only
                    // observe that scan; never turn this path into another StartDownload.
                    await Task.Run(child.VerifyInputs,token);
                    bool logged=false;
                    for (int attempt=0; !wire.TargetSeen && attempt<12;attempt++)
                    {
                        if (!same() || !Owns(wire.Window) || overflow || !gate.Pending) break;
                        if (await Task.Run(child.ReadRunState,token)=="SCANNING") {logged=true;break;}
                        await Task.Delay(75,token);
                    }
                    if (!same() || !Owns(wire.Window) || overflow || !wire.AdoptScan(gate,logged))
                    {
                        outcome="IPC_SCAN_UNVERIFIED"; break;
                    }
                    trace.Mark("ipc.scan_adopted",$"evidence={(logged?"run_log":"target_frame")} startSent=false");
                }
                if (wire.Erasing && !eraseShown)
                {
                    eraseShown=true; show("Ab.Erasing"); last=clock.Elapsed;
                    trace.Mark("ipc.erase_stage");
                }
                if (wire.Scanning && !wasScanning) {show("Ab.Scan"); last=clock.Elapsed;}
                if (wire.InFlight && wire.Writing && wire.Percent is { } value && (value!=previous || !wasWriting))
                {
                    last=clock.Elapsed;
                    percent(value);
                    trace.Mark("ipc.progress",$"percent={value}");
                }
                if (!wire.Ready || wire.Sent || events.Reader.TryPeek(out _)) continue;
                await Task.Run(child.VerifyInputs,token);
                // After an early scan, only an explicit matching ready frame plus a current
                // scan-only log can authorize the first start. Never retry a submitted start.
                var evidence=wire.Adopted ? await Task.Run(child.ReadRunState,token) : "READY";
                if (events.Reader.TryPeek(out _)) continue;
                if (wire.Adopted && evidence!="SCANNING")
                {
                    trace.Mark("ipc.start_suppressed",$"state={evidence}");
                    wire.BlockStart();
                    continue;
                }
                token.ThrowIfCancellationRequested();
                if (!same() || !Owns(wire.Window) || overflow || !wire.Commit(gate)) {outcome="IPC_ABORTED";break;}
                show(wire.Adopted ? "Ab.StartAfterScan" : "Ab.Started");
                trace.Mark("ipc.start_once",$"afterScan={wire.Adopted}");
                last=clock.Elapsed;
                bool delivered=await Task.Run(()=>Owns(wire.Window) && Send(wire.Window,"StartDownload",3000));
                trace.Mark("ipc.send",$"delivered={delivered} retry=false");
                // A Windows delivery receipt is not a device scan. Wait for vendor telemetry.
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome="IPC_CANCELLED";
            throw;
        }
        finally
        {
            try
            {
                // Restoration is optional. Closing our own child is not conditional on the
                // original session still being selected, connected or even present.
                string state=await Task.Run(child.ReadRunState,CancellationToken.None);
                // Some versions finish at a fractional progress value or reset it to zero.
                // A complete, single-target log must corroborate the actual transfer and final frame.
                if (outcome=="IPC_UNCONFIRMED" && wire.HasCompletionEvidence && !overflow)
                {
                    for (int i=0;i<4 && state is ("WRITING" or "UNKNOWN" or "WAITING");i++)
                    {
                        await Task.Delay(60,CancellationToken.None);
                        state=await Task.Run(child.ReadRunState,CancellationToken.None);
                    }
                    if (state=="DOWNLOADED" && !overflow)
                    {
                        outcome="DOWNLOADED"; terminal=true;
                        trace.Mark("ipc.completion_confirmed",$"evidence=target_log_and_frame lastPercent={wire.Percent}");
                    }
                }
                if (outcome is ("DOWNLOADED" or "IPC_UNCONFIRMED" or "IPC_VENDOR_ERROR") && state is ("FAILED" or "IPC_SERIAL_TX_ERROR" or "IPC_SERIAL_RX_ERROR"))
                {
                    outcome=state=="FAILED" ? "IPC_VENDOR_ERROR" : state;
                    terminal=true;
                }
                trace.Mark("ipc.cleanup",$"state={state} terminal={terminal} writing={wire.Writing} result={outcome}");
                bool blocked=overflow;
                bool needsStableEnd=false;
                bool gracefulOnly=false;
                bool closeDelivered=false;
                bool portHandoff=false;
                bool nonstandardReply=false;
                bool closeAllAck=false;
                bool Pending(bool afterClose=false)
                {
                    if (overflow) blocked=true;
                    int idle=0, other=0;
                    while (events.Reader.TryRead(out var next))
                    {
                        if (next.Sender!=0 && !Owns(next.Sender)) {blocked=true;continue;}
                        if (outcome=="DOWNLOADED" && AbWire.ReportsFailure(next.Text,port))
                        {
                            outcome="IPC_VENDOR_ERROR"; terminal=true;
                            trace.Mark("ipc.late_error");
                            continue;
                        }
                        // 3.5.9 clears the target status after CloseCom, including on a
                        // failed transfer. These replies permit cleanup, not a successful
                        // download or a port handoff without an exclusive-open check.
                        if (afterClose && closeDelivered && outcome!="DOWNLOADED")
                        {
                            if (next.Text=="OK|Com_CloseAll") { closeAllAck=true; idle++; continue; }
                            if (closeAllAck && (next.Text=="DownSta|"+port+"|0||" || next.Text=="DevChange|0")) { idle++; continue; }
                        }
                        if (IsIdleNotice(next.Text,port) || ((afterClose || terminal) && IsCloseAck(next.Text,port,terminal)) ||
                            (outcome=="DOWNLOADED" && IsCompletionNotice(next.Text,port))) {idle++;continue;}
                        // Some builds append a summary or a ready frame with timing details.
                        // Only reconcile these after independent proof of this exact transfer.
                        var category=TailCategory(next.Text,port);
                        if (outcome=="DOWNLOADED" && terminal && wire.HasCompletionEvidence && state=="DOWNLOADED" &&
                            category is ("summary" or "ancillary"))
                        {
                            // A nonstandard end-of-cycle notification never permits a forced exit.
                            gracefulOnly |= category=="ancillary";
                            needsStableEnd=true;
                            trace.Mark("ipc.tail_notice",$"category={category} gracefulOnly={gracefulOnly}");
                            idle++;
                            continue;
                        }
                        // A non-status reply to CloseCom is not proof of either a write or a
                        // release. Demand independent port ownership and a stable final record.
                        if (afterClose && closeDelivered && terminal && outcome=="DOWNLOADED" && state=="DOWNLOADED" &&
                            wire.HasCompletionEvidence && IsOpaqueCloseReply(next.Text,port))
                        {
                            nonstandardReply=true;
                            gracefulOnly=true;
                            needsStableEnd=true;
                            trace.Mark("ipc.close_reply","type=other verifyPort=true");
                            continue;
                        }
                        // A transfer hint always vetoes shutdown. Do not log vendor payloads.
                        other++;
                        blocked=true;
                        if (other==1) trace.Mark("ipc.cleanup_frame",$"type={FrameKind(next.Text)} transfer={AbWire.IsTransferText(next.Text)} afterClose={afterClose} category={category}");
                    }
                    if (idle+other>0 || overflow) trace.Mark("ipc.cleanup_queue",$"idle={idle} other={other} overflow={overflow} blocked={blocked}");
                    return blocked;
                }
                async Task<bool> CanReleaseAsync(bool afterClose)
                {
                    if (Pending(afterClose)) return false;
                    for (int pass=0;needsStableEnd && !blocked && pass<3;pass++)
                    {
                        // Require a quiet queue and a stable single-port terminal record.
                        needsStableEnd=false;
                        await Task.Delay(100,CancellationToken.None);
                        state=await Task.Run(child.ReadRunState,CancellationToken.None);
                        Pending(afterClose);
                        if (state!="DOWNLOADED" || outcome!="DOWNLOADED") blocked=true;
                        trace.Mark("ipc.tail_check",$"state={state} blocked={blocked} more={needsStableEnd}");
                    }
                    if (needsStableEnd) blocked=true;
                    return CanClose(wire,terminal,state,blocked);
                }
                bool closingAllowed=await CanReleaseAsync(false);
                bool observeOnly=exitPolicy==ExitPolicy.ObserveNormalFlash && !eraseBeforeFlash && outcome=="DOWNLOADED";
                // An adopted scan can be the only record in a lagging log even after an
                // explicit 100% completion. Never treat a NEW scan as that stale record.
                bool priorScan=state=="SCANNING" && wire.Adopted && wire.Result=="DOWNLOADED" && wire.HasCompletionEvidence;
                if (!child.Exited && !closingAllowed)
                {
                    trace.Mark("ipc.exit_deferred",$"state={state} pending={blocked} writing={wire.Writing}");
                    await Task.Run(child.WaitForExit,CancellationToken.None);
                }
                if (!child.Exited && closingAllowed)
                {
                    if (!token.IsCancellationRequested) show(outcome=="DOWNLOADED" ? "Ab.Finished" : "Ab.Releasing");
                    if (Owns(wire.Window))
                    {
                        ObserveWindow("before_close_com");
                        closeDelivered=await Task.Run(()=>Owns(wire.Window) && Send(wire.Window,"CloseCom",1000),CancellationToken.None);
                        trace.Mark("ipc.close",$"delivered={closeDelivered}");
                        ObserveWindow("after_close_com");
                    }
                    if (!child.Exited)
                    {
                        // Let synchronous and posted CloseCom replies reach the dispatcher.
                        await Task.Delay(120,CancellationToken.None);
                        state=await Task.Run(child.ReadRunState,CancellationToken.None);
                        bool mayExit=await CanReleaseAsync(true);
                        // CloseCom releases the port; WM_CLOSE ends the vendor UI. Keep the
                        // dispatcher and the original process handle alive between those events.
                        if (mayExit && outcome=="DOWNLOADED" && !child.Exited)
                        {
                            bool verifiedLog=state=="DOWNLOADED";
                            if (priorScan) gracefulOnly=true;
                            priorScan &= state=="SCANNING";
                            if ((state=="SCANNING" && !priorScan) || state is "FAILED" or "IPC_SERIAL_TX_ERROR" or "IPC_SERIAL_RX_ERROR") mayExit=false;
                            var grace=Stopwatch.StartNew();
                            trace.Mark("ipc.exit_grace",$"delayMs={ExitGraceMs}");
                            bool probe=closeDelivered && verifiedLog && wire.HasCompletionEvidence && (restorePort!=null || nonstandardReply);
                            while (mayExit && !child.Exited && !token.IsCancellationRequested && grace.ElapsedMilliseconds<ExitGraceMs)
                            {
                                ObserveWindow(free ? "after_reopen_attempt" : "before_reopen",changesOnly:true);
                                if (events.Reader.TryPeek(out _) || overflow)
                                {
                                    mayExit=await CanReleaseAsync(true) && outcome=="DOWNLOADED";
                                    if (!mayExit) break;
                                }
                                if (probe && canRestore())
                                {
                                    ObserveWindow("before_port_probe",changesOnly:true);
                                    portHandoff=await Task.Run(child.PortAvailable,CancellationToken.None);
                                    ObserveWindow("after_port_probe",changesOnly:true);
                                    probe=!portHandoff && restorePort!=null;
                                    state=await Task.Run(child.ReadRunState,CancellationToken.None);
                                    mayExit=state=="DOWNLOADED" && await CanReleaseAsync(true) && outcome=="DOWNLOADED";
                                    if (!probe || !mayExit) trace.Mark("ipc.port_handoff",$"free={portHandoff} stable={mayExit}");
                                    if (!mayExit) break;
                                    if (portHandoff && restorePort!=null && !token.IsCancellationRequested && canRestore())
                                    {
                                        // The open belongs to the existing lease. Never probe or reopen it again.
                                        free=true;
                                        trace.Mark("port.release_verified","phase=before_exit");
                                        try { await restorePort(); }
                                        catch (Exception ex) when (ex is not OutOfMemoryException)
                                        {
                                            trace.Mark("port.restore_error",$"code={AbTrace.Reason(ex)}");
                                        }
                                    }
                                }
                                await Task.Delay((int)Math.Clamp(ExitGraceMs-grace.ElapsedMilliseconds,1L,100L),CancellationToken.None);
                            }
                            if (!child.Exited)
                            {
                                state=await Task.Run(child.ReadRunState,CancellationToken.None);
                                mayExit=mayExit && !token.IsCancellationRequested && (!verifiedLog || state=="DOWNLOADED") &&
                                    (state!="SCANNING" || priorScan) && await CanReleaseAsync(true) && outcome=="DOWNLOADED";
                                if (!mayExit) blocked=true;
                            }
                        }
                        ObserveWindow("before_exit_decision");
                        if (observeOnly)
                        {
                            // Suppress both WM_CLOSE and CloseMainWindow, not the COM release.
                            trace.Mark("ipc.exit_control",$"normal=true windowClose=skipped released={free} state={state}");
                        }
                        else
                        {
                            var posted=false;
                            if (!child.Exited && mayExit)
                            {
                                posted=Owns(wire.Window) && PostMessageW(wire.Window,0x10,0,0);
                                if (!posted) posted=await Task.Run(child.RequestExit,CancellationToken.None);
                            }
                            trace.Mark("ipc.exit_request",$"posted={posted} pending={blocked} state={state}");
                        }
                        // Keep the same observation budget in both arms of the comparison.
                        if (!child.Exited) await Task.Run(child.WaitForExit,CancellationToken.None);
                        ObserveWindow("after_exit_wait");
                    }
                    if (!child.Exited)
                    {
                        state=await Task.Run(child.ReadRunState,CancellationToken.None);
                        if (await CanReleaseAsync(true) && !gracefulOnly && !portHandoff && CanStop(wire,terminal,state,blocked) && !child.Exited)
                        {
                            bool exited=await Task.Run(child.WaitForNaturalExit,CancellationToken.None);
                            trace.Mark("ipc.exit_wait",$"natural={exited} state={state}");
                        }
                        else trace.Mark("ipc.exit_deferred",$"state={state} pending={blocked} writing={wire.Writing}");
                    }
                }
                // Closing the COM handle and closing the window are different events. Only
                // a confirmed download, a delivered close and an exclusive open can hand back
                // a port while the original window is still resident. Never infer it from IPC.
                bool residentHandoff=!child.Exited && nonstandardReply && closeDelivered && !blocked && terminal &&
                    outcome=="DOWNLOADED" && wire.HasCompletionEvidence && state=="DOWNLOADED" && !overflow;
                if (!free && (residentHandoff || (child.Exited && (terminal || CanClose(wire,false,state,blocked)))))
                {
                    for (int attempt=0;attempt<24 && canRestore();attempt++)
                    {
                        if (await Task.Run(child.PortAvailable,CancellationToken.None))
                        {
                            if (!child.Exited)
                            {
                                state=await Task.Run(child.ReadRunState,CancellationToken.None);
                                if (state!="DOWNLOADED" || !await CanReleaseAsync(true) || outcome!="DOWNLOADED") break;
                            }
                            free=canRestore();
                            trace.Mark("port.release_verified",$"attempt={attempt+1} same={free} resident={!child.Exited}");
                            break;
                        }
                        await Task.Delay(100,CancellationToken.None);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                trace.Mark("ipc.cleanup_error",$"code={AbTrace.Reason(ex)}");
            }
            finally
            {
                child.RecordRelease(free);
                trace.Mark("ipc.release",$"available={free} exited={child.Exited} result={outcome}");
                source.RemoveHook(Hook);
                events.Writer.TryComplete();
            }
        }
        return outcome=="DOWNLOADED" && !free ? "IPC_RELEASE_UNCONFIRMED" : outcome;
    }

    private static string FrameKind(string text) => text.Split('|',2)[0] switch
    {
        "DevChange" => "device", "DownSta" => "status", "Error" => "error", "CloseCom" => "close", _ => "other"
    };
    internal static bool IsOpaqueCloseReply(string message,string port)
    {
        if (message.Length is 0 or >256 || FrameKind(message)!="other" || message.Any(char.IsControl)) return false;
        var text=message.ToLowerInvariant();
        if (AbWire.IsTransferText(text) || CloseHazards.Any(text.Contains)) return false;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,@"com[0-9]+",System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            if (!m.Value.Equals(port,StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    private static readonly string[] CloseHazards=["扫描","启动","复位","初始化","开始","失败","错误","超时","忙","重置","写入","编程","scan","start","busy","reset","init","fault","fail","error","timeout","flash","program","write","processing","eras","downsta","devchange"];
    internal static bool IsPostCompletionStatus(string message,string port) => TailCategory(message,port)=="summary";
    private static string TailCategory(string message,string port)
    {
        var p=message.Split('|',5);
        if (p.Length<4 || p[0]!="DownSta") return "other";
        if (p[1].Length!=0 && !p[1].Equals(port,StringComparison.OrdinalIgnoreCase)) return "foreign";
        if (AbWire.ReportsFailure(message,port)) return "error";
        var label=p[3].Trim().TrimEnd('.', '…').ToLowerInvariant();
        var detail=p.Length==5 ? p[4].TrimEnd('|').Trim() : "";
        if (AbWire.IsTransferText(message) || message.Contains("扫描",StringComparison.Ordinal) ||
            message.Contains("scan",StringComparison.OrdinalIgnoreCase) || message.Contains("初始化",StringComparison.Ordinal) ||
            message.Contains("init",StringComparison.OrdinalIgnoreCase) || message.Contains("开始",StringComparison.Ordinal) ||
            message.Contains("start",StringComparison.OrdinalIgnoreCase) || message.Contains("write",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("program",StringComparison.OrdinalIgnoreCase) || message.Contains("processing",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("复位",StringComparison.Ordinal) || message.Contains("重置",StringComparison.Ordinal) || message.Contains("reset",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("flash",StringComparison.OrdinalIgnoreCase) || message.Contains('忙') || message.Contains("busy",StringComparison.OrdinalIgnoreCase)) return "activity";
        if (detail.Contains('|')) return "extra_fields";
        decimal raw=0;
        if (p[2].Length!=0 && (!decimal.TryParse(p[2],System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture,out raw) || raw<0 || raw>10000)) return "invalid_progress";
        return label switch
        {
            "" or "成功" or "完成" or "就绪" or "已就绪" or "设备就绪" or "未就绪" or "空闲" or "等待" or "已断开" or
            "已关闭" or "串口已关闭" or "统计" or "耗时" or "用时" or "结束" or "ready" or "not ready" or "done" or
            "finished" or "success" or "finish" or "idle" or "closed" or "offline" or "summary" => "summary",
            // Nonstandard text at full scale may only request a normal close after revalidation.
            _ when raw==10000 && label.Length>0 => "ancillary",
            _ => "unrecognized"
        };
    }
    internal static bool IsCompletionNotice(string message,string port)
    {
        var p=message.Split('|',5);
        if (p is [_,_,_,_,""]) p=p[..4];
        if (p is not ["DownSta",var target,var raw,var status] || (target.Length!=0 && !target.Equals(port,StringComparison.OrdinalIgnoreCase))) return false;
        if (!decimal.TryParse(raw,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out var value) || value<0 || value>10000) return false;
        var label=status.Trim().ToLowerInvariant();
        return label is "成功" or "完成" or "烧录完成" or "烧录成功" or "下载完成" or "下载成功" or "success" or "finish" or "done" or "finished" ||
            (value is 0 or 10000 && label is "" or "就绪" or "未就绪" or "ready" or "not ready" or "空闲" or "idle");
    }
    internal static bool IsCloseAck(string message,string port,bool terminal)
    {
        if (AbWire.IsTransferText(message)) return false;
        var fields=message.TrimEnd('|').Split('|',5);
        bool Matches(string target) => target.Equals(port,StringComparison.OrdinalIgnoreCase);
        if (fields is ["CloseCom"] || fields is ["CloseCom","OK"]) return true;
        if (fields is ["CloseCom",var closing]) return Matches(closing);
        if (terminal && fields is ["DevChange","0"]) return true;
        if (fields is ["DevChange", "0" or "remove" or "removed" or "offline" or "disconnect" or "拔出" or "移除",var device]) return Matches(device);
        if (fields is not ["DownSta",var target,var raw,var status] || !(Matches(target) || (terminal && target.Length==0))) return false;
        if (raw is not ("0" or "0.0" or "")) return false;
        return status.Trim().TrimEnd('.', '…').ToLowerInvariant() is "串口已关闭" or "串口关闭" or "已关闭" or "closed" or "offline" or "未就绪" or "not ready" or "就绪" or "ready";
    }
    internal static bool IsIdleNotice(string message,string port)
    {
        var fields=message.Split('|',5);
        if (fields is ["DevChange", "removed" or "offline" or "disconnect" or "移除", var device])
            return device.Equals(port,StringComparison.OrdinalIgnoreCase);
        return fields is ["DownSta",var target,"0", "未就绪" or "not ready" or "就绪" or "ready"] &&
            target.Equals(port,StringComparison.OrdinalIgnoreCase);
    }

    private static bool CanClose(AbWire wire,bool terminal,string state,bool pending)
    {
        if (state is "WRITING" or "ERASING" || wire.Result=="IPC_UNEXPECTED_ACTIVITY" || pending) return false;
        if (terminal) return true;
        if (wire.Writing || wire.TransferObserved || (wire.Sent && wire.Adopted)) return false;
        if (state=="SCANNING") return wire.Scanning || wire.ScanPending || !wire.InFlight;
        return !wire.InFlight && !wire.ScanPending;
    }

    internal static bool CanStop(AbWire wire,bool terminal,string state,bool pending)
    {
        if (pending || !CanClose(wire,terminal,state,pending)) return false;
        if (terminal) return state is "FAILED" or "DOWNLOADED" or "IPC_SERIAL_TX_ERROR" or "IPC_SERIAL_RX_ERROR";
        return state=="SCANNING" && !wire.Writing;
    }
}
