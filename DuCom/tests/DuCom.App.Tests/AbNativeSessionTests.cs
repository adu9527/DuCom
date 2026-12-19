using DuCom.Services;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbNativeSessionTests
{
    // Real HWND, WM_COPYDATA, GBK and dispatch path; no process launch or serial API.
    private sealed class Peer : AbBackgroundBurn.ISession
    {
        private readonly HwndSource _window=new(new HwndSourceParameters("DuCom_AB_FakePeer"){WindowStyle=0,Width=0,Height=0});
        private readonly nint _handle;
        private nint _host;
        private volatile bool _closed;
        private volatile bool _released;
        private readonly bool _drift;
        private readonly bool _failure;
        public bool EarlyScan {get;init;}
        public bool AnonymousScan {get;init;}
        public bool ReadyAfterScan {get;init;}
        public bool TransferDuringCheck {get;init;}
        public bool ExitDuringWait {get;init;}
        public string? FinalLog {get;init;}
        public string? TailFrame {get;init;}
        public string? NextLog {get;init;}
        public int LogReads;
        public int BusyChecks {get;init;}
        public bool SimulateErase {get;init;}
        public bool ReplyOnClose {get;init;}
        public bool ClearStatusOnClose {get;init;}
        public bool ReleasedBeforeExit {get;private set;}
        public string? CloseFrame {get;init;}
        public int ExitWaits, WindowCloseCount;
        public long WindowCloseAt;
        public void NotifyHost(string frame) => Emit(frame);
        public bool IgnoreClose {get;init;}
        public bool HoldPort {get;init;}
        public bool ScanOnly {get;init;}
        public bool WriteOnly {get;init;}
        public bool ExitAfterGrace {get;init;}
        public int NaturalExitWaits,ExitRequests,PortChecks;
        public string ReadRunState()
        {
            if (++LogReads>1 && NextLog!=null) return NextLog;
            return FinalLog ?? (WriteOnly ? "WRITING" : ScanOnly ? "SCANNING" : IgnoreClose ? (_failure ? "IPC_SERIAL_TX_ERROR" : "DOWNLOADED") : EarlyScan && AnonymousScan ? "SCANNING" : _failure ? "FAILED" : "UNKNOWN");
        }
        public bool RequestExit() {ExitRequests++;return false;}
        public bool WaitForNaturalExit()
        {
            NaturalExitWaits++;
            if (ExitAfterGrace) _closed=true;
            return Exited;
        }
        public readonly List<string> Commands=[];
        public bool Confirmed {get;private set;}
        public int Checks;
        public Peer(bool drift,bool failure)
        {
            _drift=drift; _failure=failure; _handle=_window.Handle;
            _window.AddHook(Receive);
        }
        public int ProcessId=>Environment.ProcessId;
        public bool Exited=>_closed;
        public int ExitCode=>0;
        public bool ExitAtLaunch {get;init;}
        public void Launch(nint host)
        {
            if (ExitAtLaunch) { _closed=true; return; }
            _host=host;
            Emit("StartOK|"+_handle);
            if (EarlyScan)
            {
                Emit("DownSta||0|初始化");
                Emit(AnonymousScan ? "DownSta||0|扫描中..." : "DownSta|COM88|0|扫描中...");
                if (ReadyAfterScan)
                {
                    Emit("DevChange|1|COM88");
                    Emit("DownSta|COM88|0|就绪");
                    return;
                }
                if (ScanOnly) return;
                Emit("DownSta|COM88|0|扫描中...");
                Emit("DownSta|COM88|4321|下载中");
                if (WriteOnly) return;
                Emit("DownSta|COM88|10000|校验");
                Emit(_failure ? "DownSta|COM88|10000|失败" : "DownSta|COM88|10000|完成");
                return;
            }
            Emit("DownSta||0|就绪");
            Emit("DevChange|1|COM88");
        }
        private void Emit(string message)
        {
            if (!AbBackgroundBurn.Send(_host,message,1500)) throw new InvalidOperationException("MOCK_TRANSPORT");
        }
        public void VerifyInputs()
        {
            Checks++;
            if (TransferDuringCheck && Checks==2)
            {
                Emit("DownSta|COM88|2500|下载中");
                Emit("DownSta|COM88|10000|完成");
            }
            if (_drift) Emit("Error|config changed");
        }
        private nint Receive(nint hwnd,int msg,nint sender,nint data,ref bool handled)
        {
            if (msg==0x10)
            {
                handled=true; WindowCloseCount++; WindowCloseAt=Environment.TickCount64;
                if (!IgnoreClose) _closed=true;
                return 1;
            }
            if (msg!=0x4a) return 0;
            handled=true;
            var command=AbBackgroundBurn.ReadPacket(data) ?? "invalid";
            Commands.Add(command);
            if (command=="StartDownload")
            {
                Emit("DownSta|COM88|0|扫描中");
                if (FinalLog!=null)
                {
                    if (SimulateErase)
                    {
                        Emit("DownSta|COM88|0|擦除中");
                        Emit("DownSta|COM88|10000|完成");
                    }
                    Emit("DownSta|COM88|9917|下载中");
                    Emit("DownSta|COM88|0|完成");
                    if (TailFrame!=null) Emit(TailFrame);
                    return 1;
                }
                Emit("DownSta|COM88|4321|下载中");
                Emit("DownSta|COM88|10000|校验");
                Emit(_failure?"DownSta|COM88|10000|完成|CRC check fail":"DownSta|COM88|10000|下载完成|1s");
            }
            else if (command=="CloseCom")
            {
                _released=true;
                if (IgnoreClose || ReplyOnClose) Emit(CloseFrame ?? "DevChange|removed|COM88");
                if (ClearStatusOnClose) { Emit("DownSta|COM88|0||"); Emit("DevChange|0"); }
            }
            return 1;
        }
        public bool PortAvailable()
        {
            PortChecks++;
            bool available=PortChecks>BusyChecks && _released && (!HoldPort || Exited);
            ReleasedBeforeExit |= available && !Exited;
            return available;
        }
        public void WaitForExit()
        {
            ExitWaits++;
            if (ExitDuringWait) _closed=true;
            if (!IgnoreClose) SpinWait.SpinUntil(()=>_closed,TimeSpan.FromSeconds(1));
        }
        public void RecordRelease(bool available)=>Confirmed=available;
        public void Dispose()=>_window.Dispose();
    }
    [Fact]
    public void ZeroExitBeforeHandshakeIsNotACompletedFlash() => WpfTestDispatcher.Run(()=>
    {
        var peer=new Peer(false,false){ExitAtLaunch=true};
        var logs=new List<string>();
        var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(logs.Add),new(),default);
        Pump(task);
        Assert.Equal("IPC_STARTUP_EXIT",task.GetAwaiter().GetResult());
        Assert.Empty(peer.Commands);
        Assert.Contains(logs,s=>s.Contains("event=ipc.exit code=0 handshake=False sent=False",StringComparison.Ordinal));
    });
    [Theory]
    [InlineData("OK|Com_CloseAll",true)]
    [InlineData("Other|unknown",false)]
    public void VendorClearSequenceAfterTxErrorAllowsOnlyConfirmedCleanup(string reply,bool released) => WpfTestDispatcher.Run(()=>
    {
        var peer=new Peer(false,true){EarlyScan=true,ReplyOnClose=true,CloseFrame=reply,ClearStatusOnClose=true,FinalLog="IPC_SERIAL_TX_ERROR"};
        var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),default);
        Pump(task);
        Assert.Equal("IPC_SERIAL_TX_ERROR",task.GetAwaiter().GetResult());
        Assert.Equal("CloseCom",Assert.Single(peer.Commands));
        Assert.Equal(released,peer.Confirmed);
        Assert.Equal(released,peer.Exited);
    });
    [Theory]
    [InlineData("DOWNLOADED","DownSta||0|就绪|","DOWNLOADED")]
    [InlineData("DOWNLOADED","DownSta|COM88|10000|完成","DOWNLOADED")]
    [InlineData("DOWNLOADED","DownSta|COM88|0|错误|校验失败","IPC_VENDOR_ERROR")]
    [InlineData("DOWNLOADED","DownSta|COM88|0|扫描中","IPC_RELEASE_UNCONFIRMED")]
    [InlineData("UNKNOWN",null,"IPC_UNCONFIRMED")]
    [InlineData("WRITING",null,"IPC_UNCONFIRMED")]
    [InlineData("FAILED",null,"IPC_VENDOR_ERROR")]
    public void FractionalProgressNeedsCompletionFrameAndMatchingRunLog(string log,string? tail,string expected)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog=log,TailFrame=tail};
            var stages=new List<string>();var progress=new List<decimal>();
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,stages.Add,progress.Add,new(),new(),stop.Token);
            Pump(task);
            Assert.Equal(expected,task.GetAwaiter().GetResult());
            Assert.Equal(99.17m,Assert.Single(progress));
            if (expected=="DOWNLOADED")
            {
                Assert.Equal("Ab.Finished",stages[^1]); Assert.True(peer.Confirmed);
                Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            }
            else Assert.DoesNotContain("Ab.Finished",stages);
        });
    }
    [Theory]
    [InlineData("DownSta||9917|完成|1.96s",false)]
    [InlineData("DownSta|COM88|0|就绪|connected",true)]
    [InlineData("DownSta||10000|统计|1.96s",false)]
    public void ConfirmedTailReleasesDownloaderThenReopensOriginalTab(string tail,bool ignoreClose)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var leases=new DuCom.PluginHost.Core.SerialLeaseCoordinator();
            var inner=System.Reflection.DispatchProxy.Create<IWorkspaceSession,SessionWorkspaceStartupTests.FakeSession>();
            ((SessionWorkspaceStartupTests.FakeSession)inner).Settings=DuCom.Core.Ports.SerialPortSettings.Default("COM88") with { BaudRate=1500000 };
            var tab=new DuCom.ViewModels.SessionViewModel(new LeaseAwareWorkspaceSession(inner,leases),DuCom.Core.Parsing.ReceiveDisplayMode.Str,false,false);
            Assert.Equal(DuCom.Core.Ports.PortCommandResult.Succeeded,tab.OpenAsync().GetAwaiter().GetResult());
            var lease=leases.Acquire("ducom.ab","local","test","COM88","test-device",true,true);
            try
            {
                tab.CloseAsync().GetAwaiter().GetResult();
                Assert.False(tab.IsOpen);
                var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame=tail,IgnoreClose=ignoreClose,ExitAfterGrace=ignoreClose,HoldPort=true,BusyChecks=2};
                var log=new List<string>(); var trace=new AbTrace(log.Add);
                var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>!tab.IsOpen,_=>{},_=>{},trace,new(),stop.Token);
                Pump(task);
                Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
                Assert.True(peer.Exited); Assert.True(peer.Confirmed); Assert.Equal(3,peer.PortChecks);
                Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
                Assert.Equal(ignoreClose ? 1 : 0,peer.NaturalExitWaits);
                Assert.Contains(log,x=>x.Contains("ipc.tail_check",StringComparison.Ordinal));
                Assert.False(leases.CanUse(tab.PortName));
                var restore=DuCom.ViewModels.MainViewModel.ReopenAbPortAsync(leases,lease,tab,()=>peer.Confirmed && !tab.IsOpen,trace,stop.Token);
                Pump(restore); restore.GetAwaiter().GetResult();
                Assert.True(tab.IsOpen); Assert.Equal(1500000,tab.BaudRate);
                Assert.Contains(log,x=>x.Contains("port.reopened",StringComparison.Ordinal));
                Assert.DoesNotContain(log,x=>x.Contains(tail,StringComparison.Ordinal));
            }
            finally {leases.Release(lease.LeaseId); tab.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
    }
    [Theory]
    [InlineData(false,false,1)]
    [InlineData(true,false,0)]
    [InlineData(true,true,1)]
    public void CompareWindowCloseWithSameReleaseTrace(bool diagnostic,bool erase,int expectedClose)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame="DownSta||9917|完成|1.96s",
                SimulateErase=erase,ReplyOnClose=true,CloseFrame="Other|custom",IgnoreClose=!erase};
            var logs=new List<string>(); var trace=new AbTrace(logs.Add);
            var leases=new DuCom.PluginHost.Core.SerialLeaseCoordinator();
            var inner=System.Reflection.DispatchProxy.Create<IWorkspaceSession,SessionWorkspaceStartupTests.FakeSession>();
            ((SessionWorkspaceStartupTests.FakeSession)inner).Settings=DuCom.Core.Ports.SerialPortSettings.Default("COM88") with {BaudRate=1500000};
            var tab=new DuCom.ViewModels.SessionViewModel(new LeaseAwareWorkspaceSession(inner,leases),DuCom.Core.Parsing.ReceiveDisplayMode.Str,false,false);
            Assert.Equal(DuCom.Core.Ports.PortCommandResult.Succeeded,tab.OpenAsync().GetAwaiter().GetResult());
            var lease=leases.Acquire("ducom.ab","local","mock","COM88","test-device",true,true);
            try
            {
                tab.CloseAsync().GetAwaiter().GetResult();
                int opens=0;
                async Task Reopen()
                {
                    opens++;
                    await DuCom.ViewModels.MainViewModel.ReopenAbPortAsync(leases,lease,tab,()=>!tab.IsOpen && peer.ReleasedBeforeExit,trace,stop.Token);
                }
                var policy=diagnostic ? AbBackgroundBurn.CurrentExitPolicy : AbBackgroundBurn.ExitPolicy.DelayedClose;
                var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>!tab.IsOpen,_=>{},_=>{},trace,new(),stop.Token,erase,Reopen,policy);
                Pump(task); Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
                Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
                Assert.Equal(1,opens); Assert.Equal(1,peer.PortChecks); Assert.True(peer.Confirmed);
                Assert.True(tab.IsOpen); Assert.Equal(1500000,tab.BaudRate);
                Assert.Equal(expectedClose,peer.WindowCloseCount); Assert.Equal(0,peer.ExitRequests);
                Assert.Equal(erase,peer.Exited);
                Assert.Equal(expectedClose==0,logs.Any(x=>x.Contains("event=ipc.exit_control",StringComparison.Ordinal)));
                Assert.Equal(expectedClose==1,logs.Any(x=>x.Contains("event=ipc.exit_request posted=True",StringComparison.Ordinal)));
                Assert.Equal(1,peer.ExitWaits);
                Assert.Equal(0,peer.NaturalExitWaits);
                Assert.Contains(logs,x=>x.Contains("phase=before_close_com",StringComparison.Ordinal));
                Assert.Contains(logs,x=>x.Contains("phase=after_close_com",StringComparison.Ordinal));
                Assert.Contains(logs,x=>x.Contains("phase=before_exit_decision",StringComparison.Ordinal));
            }
            finally {leases.Release(lease.LeaseId);tab.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
    }
    [Fact]
    public void ObserveNormalFlashDoesNotForceExitOrReopenAHeldPort()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",ReplyOnClose=true,HoldPort=true,CloseFrame="CloseCom|OK"};
            int opens=0;
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token,
                restorePort:()=>{opens++;return Task.CompletedTask;},exitPolicy:AbBackgroundBurn.CurrentExitPolicy);
            Pump(task); Assert.Equal("IPC_RELEASE_UNCONFIRMED",task.GetAwaiter().GetResult());
            Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            Assert.Equal(0,opens); Assert.False(peer.Confirmed); Assert.False(peer.Exited);
            Assert.Equal(0,peer.WindowCloseCount); Assert.Equal(0,peer.ExitRequests);
        });
    }
    [Fact]
    public void NewScanAfterCloseBlocksWindowExitAndPortHandoff()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",NextLog="SCANNING",IgnoreClose=true};
            int opens=0;
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token,
                restorePort:()=>{opens++;return Task.CompletedTask;});
            Pump(task); Assert.Equal("IPC_RELEASE_UNCONFIRMED",task.GetAwaiter().GetResult());
            Assert.Equal(0,opens); Assert.Equal(0,peer.WindowCloseCount); Assert.Equal(0,peer.PortChecks);
            Assert.False(peer.Exited); Assert.False(peer.Confirmed);
        });
    }
    [Theory]
    [InlineData(false,0)]
    [InlineData(true,2)]
    public void ReopensOriginalSessionBeforeDelayedWindowClose(bool erase,int busyChecks)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var leases=new DuCom.PluginHost.Core.SerialLeaseCoordinator();
            var inner=System.Reflection.DispatchProxy.Create<IWorkspaceSession,SessionWorkspaceStartupTests.FakeSession>();
            ((SessionWorkspaceStartupTests.FakeSession)inner).Settings=DuCom.Core.Ports.SerialPortSettings.Default("COM88") with { BaudRate=1500000 };
            var tab=new DuCom.ViewModels.SessionViewModel(new LeaseAwareWorkspaceSession(inner,leases),DuCom.Core.Parsing.ReceiveDisplayMode.Str,false,false);
            Assert.Equal(DuCom.Core.Ports.PortCommandResult.Succeeded,tab.OpenAsync().GetAwaiter().GetResult());
            var lease=leases.Acquire("ducom.ab","local","test","COM88","test-device",true,true);
            try
            {
                tab.CloseAsync().GetAwaiter().GetResult();
                var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame="DownSta||9917|完成|1.96s",ReplyOnClose=true,
                    CloseFrame="Other|custom",BusyChecks=busyChecks,SimulateErase=erase};
                long openedAt=0; int opens=0;
                var log=new List<string>();var trace=new AbTrace(log.Add);
                async Task Reopen()
                {
                    opens++;
                    await DuCom.ViewModels.MainViewModel.ReopenAbPortAsync(leases,lease,tab,()=>!tab.IsOpen && !peer.Exited,trace,stop.Token);
                    openedAt=Environment.TickCount64;
                }
                var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>!tab.IsOpen,_=>{},_=>{},trace,new(),stop.Token,erase,Reopen);
                Pump(task); Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
                Assert.Equal(1,opens); Assert.True(tab.IsOpen); Assert.Equal(1500000,tab.BaudRate);
                Assert.True(peer.ReleasedBeforeExit); Assert.True(peer.Confirmed); Assert.True(peer.Exited);
                Assert.Equal(busyChecks+1,peer.PortChecks); Assert.Equal(1,peer.WindowCloseCount); Assert.Equal(0,peer.ExitRequests);
                Assert.True(openedAt>0 && peer.WindowCloseAt-openedAt>=1900);
                Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
                Assert.DoesNotContain(log,x=>x.Contains("port.restore_error",StringComparison.Ordinal));
            }
            finally {leases.Release(lease.LeaseId);tab.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GracePeriodCancelsWindowCloseOnActivityOrShutdown(bool shutdown)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",IgnoreClose=true,CloseFrame="Other|custom"};
            int opens=0;
            Task Reopen()
            {
                opens++;
                if (shutdown) stop.Cancel(); else peer.NotifyHost("DownSta|COM88|100|下载中");
                return Task.CompletedTask;
            }
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token,restorePort:Reopen);
            Pump(task); Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
            Assert.Equal(1,opens); Assert.False(peer.Exited); Assert.Equal(0,peer.WindowCloseCount);
            Assert.Equal(0,peer.ExitRequests); Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(1,peer.PortChecks);
        });
    }
    [Fact]
    public void CloseReplyCanRequireNormalWindowExitToFreePort()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",ReplyOnClose=true,CloseFrame="Other|custom",HoldPort=true};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task); Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
            Assert.True(peer.Exited); Assert.True(peer.Confirmed); Assert.False(peer.ReleasedBeforeExit);
            Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
        });
    }
    [Fact]
    public void CompletedFlashWithUnclassifiedCloseReplyReopensSameLeasedSessionWhileWindowRemains()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var leases=new DuCom.PluginHost.Core.SerialLeaseCoordinator();
            var inner=System.Reflection.DispatchProxy.Create<IWorkspaceSession,SessionWorkspaceStartupTests.FakeSession>();
            ((SessionWorkspaceStartupTests.FakeSession)inner).Settings=DuCom.Core.Ports.SerialPortSettings.Default("COM88") with { BaudRate=1500000 };
            var tab=new DuCom.ViewModels.SessionViewModel(new LeaseAwareWorkspaceSession(inner,leases),DuCom.Core.Parsing.ReceiveDisplayMode.Str,false,false);
            Assert.Equal(DuCom.Core.Ports.PortCommandResult.Succeeded,tab.OpenAsync().GetAwaiter().GetResult());
            var lease=leases.Acquire("ducom.ab","local","test","COM88","test-device",true,true);
            try
            {
                tab.CloseAsync().GetAwaiter().GetResult();
                var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame="DownSta||9917|完成|1.96s",IgnoreClose=true,CloseFrame="Other|custom",BusyChecks=1};
                var log=new List<string>(); var trace=new AbTrace(log.Add);
                var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>!tab.IsOpen,_=>{},_=>{},trace,new(),stop.Token);
                Pump(task); Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
                Assert.False(peer.Exited); Assert.True(peer.Confirmed); Assert.False(tab.IsOpen);
                Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
                var reopen=DuCom.ViewModels.MainViewModel.ReopenAbPortAsync(leases,lease,tab,()=>peer.Confirmed && !tab.IsOpen,trace,stop.Token);
                Pump(reopen); reopen.GetAwaiter().GetResult();
                Assert.True(tab.IsOpen); Assert.Equal(1500000,tab.BaudRate);
                Assert.True(log.FindIndex(x=>x.Contains("event=port.release_verified",StringComparison.Ordinal))>=0);
                Assert.True(log.FindIndex(x=>x.Contains("event=port.reopened",StringComparison.Ordinal))>log.FindIndex(x=>x.Contains("event=port.release_verified",StringComparison.Ordinal)));
            }
            finally {leases.Release(lease.LeaseId);tab.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
    }
    [Theory]
    [InlineData("Other|下载中")]
    [InlineData("Other|错误")]
    [InlineData("Other|busy")]
    [InlineData("Other|扫描中")]
    [InlineData("Other|COM89")]
    [InlineData("Other|开始擦除")]
    [InlineData("DownSta|COM88|100|下载中")]
    public void CloseReplyWithActivityNeverHandsBackResidentPort(string frame)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",IgnoreClose=true,CloseFrame=frame};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task); Assert.Equal("IPC_RELEASE_UNCONFIRMED",task.GetAwaiter().GetResult());
            Assert.False(peer.Confirmed); Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(0,peer.PortChecks);
        });
    }
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(true,false,true)]
    [InlineData(true,true,false)]
    public void CloseComWithOpaqueReplyRestoresOnlyAfterExclusiveRelease(bool resident,bool held,bool erase)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame="DownSta||9917|完成|1.96s",ReplyOnClose=true,
                CloseFrame="Other|custom",IgnoreClose=resident,HoldPort=held,SimulateErase=erase};
            var log=new List<string>(); var stages=new List<string>();
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,stages.Add,_=>{},new(log.Add),new(),stop.Token,erase);
            Pump(task);
            Assert.Equal(held ? "IPC_RELEASE_UNCONFIRMED" : "DOWNLOADED",task.GetAwaiter().GetResult());
            Assert.Equal(!resident,peer.Exited); Assert.Equal(!held,peer.Confirmed); Assert.Equal(0,peer.NaturalExitWaits);
            Assert.Equal(!held,peer.ReleasedBeforeExit); Assert.True(peer.PortChecks>=2);
            Assert.Equal(erase,stages.Contains("Ab.Erasing"));
            Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            Assert.Contains(log,x=>x.Contains("event=ipc.port_handoff",StringComparison.Ordinal));
            Assert.DoesNotContain(log,x=>x.Contains("custom",StringComparison.Ordinal));
        });
    }
    [Theory]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public void StableCompletedLogWithAncillaryStatusOnlyAllowsGracefulExit(bool hang,bool restored)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",TailFrame="DownSta||10000|耗时：1.6s|",IgnoreClose=hang};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task);
            Assert.Equal(restored ? "DOWNLOADED" : "IPC_RELEASE_UNCONFIRMED",task.GetAwaiter().GetResult());
            Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(restored,peer.Confirmed);
        });
    }
    [Theory]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public void RestoreRequiresOriginalDeviceAndEnabledPreference(bool enabled,bool same)
    {
        WpfTestDispatcher.Run(()=>
        {
            var workspace=SessionWorkspaceStartupTests.CreateWorkspace(["COM88"],[]);
            workspace.SelectPort("COM88");
            var tab=Assert.Single(workspace.Sessions);
            var leases=new DuCom.PluginHost.Core.SerialLeaseCoordinator();
            var lease=leases.Acquire("ducom.ab","local","test","COM88","test-device",enabled,true);
            try
            {
                var task=DuCom.ViewModels.MainViewModel.ReopenAbPortAsync(leases,lease,tab,()=>same,new(),default);
                Assert.True(task.IsFaulted);
                Assert.Equal("RESTORE_CHANGED",task.Exception!.GetBaseException().Message);
                Assert.False(tab.IsOpen);
            }
            finally {leases.Release(lease.LeaseId);workspace.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
    }
    [Theory]
    [InlineData("WRITING")]
    [InlineData("UNKNOWN")]
    [InlineData("SCANNING")]
    public void TailWithChangedLogNeverInterruptsAnotherTransfer(string state)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){FinalLog="DOWNLOADED",NextLog=state,TailFrame="DownSta||9917|完成|1.96s",IgnoreClose=true};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task); Assert.Equal("IPC_RELEASE_UNCONFIRMED",task.GetAwaiter().GetResult());
            Assert.Equal("StartDownload",Assert.Single(peer.Commands)); Assert.False(peer.Confirmed);
            Assert.Equal(0,peer.NaturalExitWaits); Assert.Equal(0,peer.PortChecks);
        });
    }
    [Fact]
    public void TransferArrivingDuringSecondCheckPreventsAnotherStart()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){EarlyScan=true,AnonymousScan=true,ReadyAfterScan=true,TransferDuringCheck=true};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task);
            Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
            Assert.Equal(2,peer.Checks);
            Assert.Equal("CloseCom",Assert.Single(peer.Commands));
            Assert.True(peer.Confirmed);
        });
    }
    [Fact]
    public void ChildExitingAfterUnknownCloseReplyStillReleasesPort()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,true){EarlyScan=true,IgnoreClose=true,HoldPort=true,CloseFrame="Other|custom",ExitDuringWait=true};
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(),new(),stop.Token);
            Pump(task);
            Assert.Equal("IPC_SERIAL_TX_ERROR",task.GetAwaiter().GetResult());
            Assert.Equal(1,peer.ExitWaits); Assert.Equal(0,peer.NaturalExitWaits);
            Assert.Equal(1,peer.PortChecks); Assert.True(peer.Confirmed);
        });
    }
    [Fact]
    public void EarlyScanFollowedByTargetReadyStartsOnlyOnce()
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,false){EarlyScan=true, AnonymousScan=true, ReadyAfterScan=true};
            var stages=new List<string>();
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,stages.Add,_=>{},new(),new(),stop.Token);
            Pump(task);
            Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
            Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            Assert.Equal(2,peer.Checks);
            Assert.Single(stages,s=>s=="Ab.Scan");
            Assert.Single(stages,s=>s=="Ab.DeviceFound");
            Assert.True(stages.IndexOf("Ab.Scan")<stages.IndexOf("Ab.DeviceFound"));
            Assert.True(stages.IndexOf("Ab.DeviceFound")<stages.IndexOf("Ab.StartAfterScan"));
            Assert.Single(stages,s=>s=="Ab.StartAfterScan");
            Assert.True(peer.Confirmed);
        });
    }
    [Fact]
    public void InitWakesScanningDispatcherBeforeReadyWithoutStartingOrInventingProgress() => WpfTestDispatcher.Run(()=>
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var dispatcher=Dispatcher.CurrentDispatcher;
        var peer=new Peer(false,false){EarlyScan=true,ScanOnly=true};
        var stages=new List<string>();
        var progress=new List<decimal>();
        var gate=new AbStartGate();
        void Show(string stage)
        {
            dispatcher.VerifyAccess();
            stages.Add(stage);
            if (stage=="Ab.Scan") dispatcher.InvokeAsync(()=>
            {
                peer.NotifyHost("DownSta|COM8|0|初始化");
                peer.NotifyHost("DownSta|COM88|0|初始化");
            });
            if (stage=="Ab.DeviceFound")
            {
                Assert.True(gate.Pending);
                Assert.Empty(peer.Commands);
                Assert.Empty(progress);
                dispatcher.InvokeAsync(()=>peer.NotifyHost("DownSta|COM88|0|就绪"));
            }
        }
        var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,Show,progress.Add,new(),gate,stop.Token);
        Pump(task);
        Assert.Equal("DOWNLOADED",task.GetAwaiter().GetResult());
        Assert.Single(stages,s=>s=="Ab.DeviceFound");
        Assert.Equal([43.21m,100m],progress.ToArray());
        Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
    });
    [Fact]
    public void SilentScanCanBeCancelledFromDispatcherWhileAwaitingFrames() => WpfTestDispatcher.Run(()=>
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var peer=new Peer(false,false){EarlyScan=true,ScanOnly=true};
        var gate=new AbStartGate();
        var stages=new List<string>();
        void Show(string stage)
        {
            stages.Add(stage);
            if (stage=="Ab.Scan") Dispatcher.CurrentDispatcher.InvokeAsync(()=>stop.Cancel());
        }
        var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,Show,_=>{},new(),gate,stop.Token);
        Pump(task);
        Assert.True(task.IsCanceled);
        Assert.True(gate.Pending);
        Assert.DoesNotContain("Ab.DeviceFound",stages);
        Assert.Equal("CloseCom",Assert.Single(peer.Commands));
    });
    [Theory]
    [InlineData("DownSta||0|未就绪|",true)]
    [InlineData("DevChange|0|COM88",true)]
    [InlineData("CloseCom|OK",true)]
    [InlineData("DownSta|COM88|500|下载中",false)]
    [InlineData("Other|custom",false)]
    public void LateReplyNeverSkipsWaitingForExit(string frame,bool safe)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,true){EarlyScan=true,IgnoreClose=true,ExitAfterGrace=true,HoldPort=true,CloseFrame=frame};
            var log=new List<string>();
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,_=>{},_=>{},new(log.Add),new(),stop.Token);
            Pump(task);
            Assert.Equal("IPC_SERIAL_TX_ERROR",task.GetAwaiter().GetResult());
            Assert.Equal(1,peer.ExitWaits);
            Assert.Equal(safe,peer.Confirmed); Assert.Equal(safe,peer.Exited);
            Assert.Equal(safe ? 1 : 0,peer.NaturalExitWaits);
            Assert.Equal("CloseCom",Assert.Single(peer.Commands));
            Assert.Contains(log,s=>s.Contains("event=ipc.exit_request",StringComparison.Ordinal));
            Assert.DoesNotContain(log,s=>s.Contains(frame,StringComparison.Ordinal));
        });
    }
    [Theory]
    [InlineData("changed", "SESSION_CHANGED", true, false)]
    [InlineData("cancel", "IPC_CANCELLED", true, true)]
    [InlineData("vendor", "IPC_SERIAL_TX_ERROR", true, true)]
    [InlineData("success", "DOWNLOADED", true, true)]
    [InlineData("busy", "SESSION_CHANGED", false, false)]
    [InlineData("denied", "IPC_RELEASE_UNCONFIRMED", false, false)]
    public void ReleaseIsIndependentOfPortRestore(string scenario,string expected,bool exited,bool available)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(false,scenario=="vendor")
            {
                EarlyScan=true, IgnoreClose=true, HoldPort=true, ExitAfterGrace=scenario!="denied",
                ScanOnly=scenario is "changed" or "cancel", WriteOnly=scenario=="busy"
            };
            bool same=true;
            void Show(string key)
            {
                if (key!="Ab.Scan") return;
                if (scenario=="changed") same=false;
                if (scenario=="cancel") stop.Cancel();
            }
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>same,()=>same,Show,_=>
            {
                if (scenario=="busy") same=false;
            },new(),new(),stop.Token);
            Pump(task);
            if (expected=="IPC_CANCELLED") Assert.True(task.IsCanceled);
            else Assert.Equal(expected,task.GetAwaiter().GetResult());
            Assert.Equal(exited,peer.Exited);
            Assert.Equal(available,peer.Confirmed);
            Assert.Equal(available ? 1 : 0,peer.PortChecks);
            Assert.Equal(scenario=="busy" ? 0 : 1,peer.NaturalExitWaits);
            if (scenario=="busy") Assert.Empty(peer.Commands);
            else Assert.Equal("CloseCom",Assert.Single(peer.Commands));
        });
    }
    private static void Pump(Task task)
    {
        var frame=new DispatcherFrame();
        var dispatcher=Dispatcher.CurrentDispatcher;
        _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
        var watchdog=new DispatcherTimer(TimeSpan.FromSeconds(9),DispatcherPriority.Send,(_,_)=>frame.Continue=false,dispatcher);
        try {Dispatcher.PushFrame(frame);} finally {watchdog.Stop();}
        Assert.True(task.IsCompleted,task.Status.ToString());
    }
    [Theory]
    [InlineData(false,false,"DOWNLOADED",false,false)]
    [InlineData(false,true,"IPC_VENDOR_ERROR",false,false)]
    [InlineData(true,false,"IPC_VENDOR_ERROR",false,false)]
    [InlineData(false,false,"DOWNLOADED",true,true)]
    [InlineData(false,false,"DOWNLOADED",true,false)]
    [InlineData(false,true,"IPC_VENDOR_ERROR",true,true)]
    public void NativeSessionRunsWithoutPluginHost(bool drift,bool failure,string expected,bool early,bool anonymous)
    {
        WpfTestDispatcher.Run(()=>
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var peer=new Peer(drift,failure){EarlyScan=early,AnonymousScan=anonymous};
            var stages=new List<string>(); var progress=new List<decimal>();
            var task=AbBackgroundBurn.RunSessionAsync(peer,"COM88",()=>true,()=>true,stages.Add,progress.Add,new(),new(),stop.Token);
            Pump(task);
            Assert.True(task.IsCompletedSuccessfully,task.Exception?.ToString() ?? task.Status.ToString());
            Assert.Equal(expected,task.GetAwaiter().GetResult());
            Assert.True(peer.Confirmed); Assert.True(peer.Exited);
            Assert.Equal(1,peer.Checks);
            if (drift || early) Assert.Equal("CloseCom",Assert.Single(peer.Commands));
            else Assert.Equal(["StartDownload","CloseCom"],peer.Commands.ToArray());
            if (drift) {Assert.Empty(progress);Assert.DoesNotContain("Ab.Started",stages);}
            else
            {
                Assert.Equal([43.21m,100m],progress.ToArray());
                var finalStage=failure ? "Ab.Releasing" : "Ab.Finished";
                if (early) Assert.Equal(["Ab.Probing","Ab.WaitReady","Ab.Scan",finalStage],stages.ToArray());
                else Assert.Equal(["Ab.Probing","Ab.WaitReady","Ab.Started","Ab.Scan",finalStage],stages.ToArray());
            }
        });
    }
}
