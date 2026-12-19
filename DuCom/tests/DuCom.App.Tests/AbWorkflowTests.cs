using DuCom.Services;
using System.IO;
using System.Xml.Linq;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbWorkflowTests
{
    private const string Config = "<configuration><appSettings><add key='COM32' value='True'/><add key='COM3' value='True'/><add key='COMEnable' value='True'/><add key='AutoStart' value='True'/><add key='StartDownMode' value='True'/><add key='DebugMode' value='True'/><add key='DownFile' value='old.dcf'/><add key='DownFile1' value='old.dcf'/><add key='DownFile2' value='old.dcf'/></appSettings></configuration>";
    [Fact]
    public void ToolPathsAcceptDifferentBuildsAndDownloaderOnly()
    {
        var root = Directory.CreateTempSubdirectory("ducom-ab-tools-");
        try
        {
            string ide=Path.Combine(root.FullName,"codeblocks.exe"), downloader=Path.Combine(root.FullName,"Downloader.exe");
            var tools=new AbProfile(ide,downloader,true,true,true,[]);
            File.WriteAllText(ide,"synthetic IDE A"); File.WriteAllText(downloader,"synthetic downloader A");
            File.WriteAllText(Path.Combine(root.FullName,"Downloader.config"),Config);
            tools.CheckTools(); tools.CheckDownloader();
            string oldDigest=AbStation.Hash(downloader);
            File.WriteAllText(ide,"synthetic IDE B"); File.WriteAllText(downloader,"synthetic downloader B");
            tools.CheckTools(); tools.CheckDownloader();
            (tools with {Ide=""}).CheckTools(); (tools with {Downloader=""}).CheckTools();
            AbStation.VerifyDownloaderCopy(downloader,AbStation.Hash(downloader));
            Assert.Throws<InvalidDataException>(()=>AbStation.VerifyDownloaderCopy(downloader,oldDigest));
            Assert.Throws<InvalidDataException>(()=>(tools with {Downloader=ide}).CheckDownloader());
        }
        finally {root.Delete(true);}
    }
    [Fact]
    public void BuildAndDownloaderUseLocalPerTaskPathsAndStandaloneKeepsItsFirmware()
    {
        var root=Directory.CreateTempSubdirectory("ducom-ab-sdk-");
        try
        {
            var chip=root.CreateSubdirectory(@"app_product\projects\bt8970").FullName;
            string ide=Path.Combine(root.FullName,"codeblocks.exe"), cbp=Path.Combine(chip,"app.cbp");
            File.WriteAllText(ide,"synthetic");
            File.WriteAllText(cbp,"<CodeBlocks_project_file><Project><Option compiler='riscv32-v3'/><Build><Target title='Debug'><Option output='Output/bin/app.rv32'/></Target></Build></Project></CodeBlocks_project_file>");
            var profile=new AbProfile(ide,"",true,true,true,[]);
            var trace=new AbTrace();
            var project=new AbStation(profile,new(cbp,"Debug"),trace.Id);
            Assert.Equal(Path.Combine(AbProfile.Home,"DuComRuns",trace.Id,@"app\projects\bt8970\Output\bin\app.dcf"),project.Firmware);
            Assert.Equal(Path.Combine(AbProfile.Home,"DuComRuns",trace.Id,@"downloader\DebugDatas"),project.DownloadLogs);
            var file=Path.Combine(chip,"selected.dcf");
            File.WriteAllText(file,"firmware");
            var standalone=AbStation.FromFirmware(profile,file,new(),default);
            Assert.Equal(Path.Combine(standalone.Run,@"downloader\DebugDatas"),standalone.DownloadLogs);
            Assert.NotEqual(project.DownloadLogs,standalone.DownloadLogs);
            Assert.Equal(file,standalone.Firmware);
        }
        finally {root.Delete(true);}
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirmwarePickerDoesNotAppendAnExtensionOrReturnCancelledInput(bool accept) => WpfTestDispatcher.Run(() =>
    {
        const string file = @"C:\sample\firmware.final";
        var selected=DuCom.ViewModels.MainViewModel.PickAbFirmware(dialog=>
        {
            Assert.False(dialog.AddExtension); Assert.False(dialog.Multiselect);
            dialog.FileName=file;
            return accept;
        },"Select","All files|*.*");
        Assert.Equal(accept ? file : null,selected);
    });
    [Theory]
    [InlineData("自选固件 2026.dcf")]
    [InlineData("日本語 Δ 한글.dcf")]
    [InlineData("release.BIN")]
    [InlineData("image.custom")]
    [InlineData("image")]
    public void StandaloneFirmwareUsesExactSelectionWithoutProjectOrBuild(string name)
    {
        var root=Directory.CreateTempSubdirectory("ducom-firmware-");
        try
        {
            var file=Path.Combine(root.FullName,name);
            File.WriteAllText(file,"test firmware");
            var profile=new AbProfile("","",true,true,true,[]);
            Assert.True(profile.AllowsMode("firmware")); Assert.False((profile with {FlashEnabled=false}).AllowsMode("firmware"));
            var run=AbStation.FromFirmware(profile,file,new(),default);
            Assert.Equal(file,run.Firmware); run.VerifyFirmware(); Assert.False(run.Launched);
            var cfg=AbStation.BackgroundConfig(XDocument.Parse(Config),"COM3",run.Firmware);
            Assert.True(AbStation.ResidentFirmwareMatches(cfg,file));
            File.WriteAllText(file,"other firmware");
            Assert.Throws<InvalidDataException>(run.VerifyFirmware);
            File.WriteAllBytes(file,[]);
            Assert.Throws<InvalidDataException>(()=>AbStation.FromFirmware(profile,file,new(),default));
        }
        finally {root.Delete(true);}
    }
    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(59, "00:59")]
    [InlineData(60, "01:00")]
    [InlineData(83, "01:23")]
    [InlineData(3601, "1:00:01")]
    [InlineData(90001, "25:00:01")]
    public void BuildTimeUsesElapsedMinutesAndSeconds(int seconds, string expected) =>
        Assert.Equal(expected, DuCom.ViewModels.AbBuildTimer.Format(TimeSpan.FromSeconds(seconds)));

    private sealed class BuildClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public void BuildTimerSkipsPauseAndStopsAtEnd() => WpfTestDispatcher.Run(() =>
    {
        var clock = new BuildClock();
        var frames = new List<TimeSpan>();
        var timer = new DuCom.ViewModels.AbBuildTimer(frames.Add, clock);
        using (timer)
        {
            timer.SetPaused(false);
            clock.Seconds = 12;
            timer.SetPaused(true);
            clock.Seconds = 40;
            Assert.Equal(TimeSpan.FromSeconds(12), timer.Elapsed);
            timer.SetPaused(false);
            clock.Seconds = 45;
        }
        clock.Seconds = 90;
        Assert.Equal(TimeSpan.FromSeconds(17), timer.Elapsed);
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(12)], frames.ToArray());
    });

    [Theory]
    [InlineData(false,false,false,false,false,"Ab.Check")]
    [InlineData(false,true,true,true,true,"Ab.Check")]
    [InlineData(true,true,false,false,true,"Ab.StopTimed")]
    [InlineData(true,false,true,false,true,"Ab.StopGroup")]
    [InlineData(true,false,false,true,true,"Ab.PortBusy")]
    [InlineData(true,false,false,false,false,"Ab.UsbPort")]
    [InlineData(true,false,false,false,true,"Ab.Changed")]
    public void PortPromptShowsOneAction(bool open,bool timed,bool commands,bool busy,bool usb,string expected) =>
        Assert.Equal(expected,DuCom.ViewModels.MainViewModel.AbPortPrompt(open,timed,commands,busy,usb));
    [Theory]
    [InlineData("COM3")]
    [InlineData("COM32")]
    [InlineData("COM11")]
    public void TemporaryConfigSelectsOnlyChosenPortAndLeavesOriginalIntact(string port)
    {
        var source = XDocument.Parse(Config);
        var copy = AbStation.PrepareConfig(source,port,"my & new.dcf");
        AbStation.ValidateConfig(XDocument.Parse(copy.ToString()),"my & new.dcf",port);
        Assert.True(XNode.DeepEquals(source,XDocument.Parse(Config)));
        Assert.DoesNotContain("old.dcf",copy.ToString(),StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(()=>AbStation.ValidateConfig(copy,"my & new.dcf","COM4"));
    }
    [Theory]
    [InlineData("COM03")]
    [InlineData("COM0")]
    [InlineData("USB")]
    public void BadPortsNeverChangeConfig(string port) => Assert.Throws<InvalidDataException>(()=>AbStation.PrepareConfig(XDocument.Parse(Config),port,"app.dcf"));
    [Fact]
    public void OtherPortCannotSupplySuccess()
    {
        const string lines = "[COM12] 10: 开始下载\n[COM12] 11: 完成\n";
        Assert.Equal("DOWNLOADED",AbStation.Outcome(lines,"COM12"));
        Assert.Equal("UNKNOWN",AbStation.Outcome(lines,"COM1"));
    }
    [Fact]
    public void ExtractCompatibleTargetsOnly()
    {
        const string xml = "<CodeBlocks_project_file><Project><Option compiler='riscv32-v3'/><Build><Target title='Debug'><Option output='Output/bin/app.rv32'/></Target><Target title='Release'><Option output='Output/bin/app.rv32'/></Target><Target title='Bad'><Option output='../other'/></Target></Build></Project></CodeBlocks_project_file>";
        Assert.Collection(AbProfile.ParseTargets(XDocument.Parse(xml)), name => Assert.Equal("Debug",name), name => Assert.Equal("Release",name));
        Assert.Throws<InvalidDataException>(()=>AbProfile.ParseTargets(XDocument.Parse(xml.Replace("Release","debug",StringComparison.Ordinal))));
    }
    [Fact]
    public void AcceptsResourceGenerationButNotUnknownPostCommands()
    {
        var doc = XDocument.Parse("<ExtraCommands><Add before='$compiler $options $includes -E -P -x c -c &quot;$(PROJECT_DIR)output\\bin\\anc.xm&quot; -o &quot;$(PROJECT_DIR)output\\bin\\anc.bat&quot;'/><Add after='Output\\bin\\postbuild.bat $(PROJECT_NAME)'/></ExtraCommands>");
        AbStation.ValidateHooks(doc);
        doc.Root!.Add(new XElement("Add",new XAttribute("after","other.bat")));
        Assert.Throws<InvalidDataException>(()=>AbStation.ValidateHooks(doc));
    }
    [Fact]
    public void RecentProjectsStayBoundedAndKeepSelectedTarget()
    {
        var p = new AbProfile("ide","tool",true,true,true,[]);
        for(int i=0;i<12;i++) p=p.WithProject(new($"{i}/app.cbp","Debug"));
        p=p.WithProject(new("9/app.cbp","Release"));
        Assert.Equal(8,p.Recent.Length);
        Assert.Equal("Release",p.Recent[0].Target);
        Assert.Single(p.Recent,r=>r.Path=="9/app.cbp");
        var restored=System.Text.Json.JsonSerializer.Deserialize<AbProfile>(System.Text.Json.JsonSerializer.Serialize(p));
        Assert.Equal(p.Recent,restored!.Recent);
    }
    [Fact]
    public void DiagnosticCodesDoNotCopySourcePaths()
    {
        Assert.Equal("MISSING_FILE",AbStation.BuildIssue("private.c: fatal error: No such file"));
        Assert.Equal("IOException",AbTrace.Reason(new IOException(@"D:\private\source.c")));
        Assert.Equal("CONFIG_MODE",AbTrace.Reason(new InvalidDataException("CONFIG_MODE")));
    }
    [Fact]
    public void NativeToolchainDoesNotMaterializeAWorkerOrDuplicateMenu()
    {
        const string id="com.ducom.ab-toolchain";
        var host=typeof(ViewModels.MainViewModel).Assembly;
        Assert.Equal(host,typeof(AbStation).Assembly);
        Assert.Equal(host,typeof(AbBackgroundBurn).Assembly);
        Assert.Equal(host,typeof(AbWire).Assembly);
        Assert.DoesNotContain(host.GetReferencedAssemblies(),a=>a.Name=="DuCom.Plugins.Ab");
        Assert.DoesNotContain(host.GetManifestResourceNames(),name=>name.Contains(id,StringComparison.Ordinal));
        Assert.DoesNotContain(DuCom.Services.Plugins.PluginSystemHost.BuildFactoryPacks(),p=>p.PluginId==id);
        Assert.DoesNotContain(id,DuCom.PluginHost.PluginSystemService.FactoryIds);
        Assert.Equal("--build",AbStation.BuildFlag(false));
        Assert.Equal("--rebuild",AbStation.BuildFlag(true));
        Assert.False(new AbProfile("","",true,true,true,[]).Quiet);
    }
    [Fact]
    public void RemarkAndTargetSurviveReloadWithoutLegacyMinimize()
    {
        var item = new AbChoice(@"D:\demo\bt8970\app.cbp","Debug") { Remark="项目 A" };
        var profile = new AbProfile("","",true,true,true,[item]);
        var json = System.Text.Json.JsonSerializer.Serialize(profile).Replace("\"MinimizeAfterScan\":false","\"Quiet\":true",StringComparison.Ordinal);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AbProfile>(json)!;
        Assert.False(loaded.Quiet);
        Assert.Equal("项目 A / Debug",loaded.Recent[0].Label);
        Assert.Equal("项目 A / Release",(loaded.Recent[0] with {Target="Release"}).Label);
    }
    [Fact]
    public async Task PauseBlocksHandoffAndExitCancelsWait()
    {
        var gate = new AbBuildGate();
        gate.Pause();
        var waiting = gate.WaitAsync(CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        gate.Resume();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        gate.Pause();
        using var stop = new CancellationTokenSource();
        var exit = gate.WaitAsync(stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>exit);
    }
    [Fact]
    public void StartRequiresUnambiguousVendorSelection()
    {
        Assert.True(AbStartButton.SingleTarget([("COM3",true),("COM7",false)],"COM3"));
        Assert.False(AbStartButton.SingleTarget([("COM3",true),("COM7",true)],"COM3"));
        Assert.False(AbStartButton.SingleTarget([("COM30",true)],"COM3"));
        Assert.False(AbStartButton.SingleTarget([("COM3",true),("COM7",null)],"COM3"));
        Assert.False(AbStartButton.SingleTarget([],"COM3"));
    }
    [Fact]
    public void FingerprintTracksCopiedContentEvenWhenTimestampsAreUnchanged()
    {
        var root = Directory.CreateTempSubdirectory("ducom-ab-inputs-");
        try
        {
            var source = root.CreateSubdirectory("app").FullName;
            var file = Path.Combine(source,"main.c");
            File.WriteAllText(file,"A");
            var stamp = File.GetLastWriteTimeUtc(file);
            var gate = new AbBuildGate();
            string Current() => AbStation.Fingerprint(source,gate,CancellationToken.None);
            var initial = AbStation.Fingerprint(source,gate,CancellationToken.None,Path.Combine(root.FullName,"copy"));
            Assert.Equal(initial,Current());
            File.WriteAllText(Path.Combine(source,"app.dcf"),"ignored");
            Assert.Equal(initial,Current());
            File.WriteAllText(file,"B"); File.SetLastWriteTimeUtc(file,stamp);
            Assert.NotEqual(initial,Current());
            File.WriteAllText(file,"A"); Assert.Equal(initial,Current());
            File.WriteAllText(Path.Combine(source,"new.h"),"A"); Assert.NotEqual(initial,Current());
        }
        finally { root.Delete(true); }
    }
    [Fact]
    public void TimeoutOrStopPreventsALateStartAndNeverRetries()
    {
        var gate = new AbStartGate();
        Assert.Null(AbStartGate.Timeout(true,false,TimeSpan.FromSeconds(7)));
        Assert.Equal("PROBE_TIMEOUT",AbStartGate.Timeout(true,false,TimeSpan.FromSeconds(8)));
        Assert.True(gate.Withdraw());
        Assert.False(gate.TryCommit());
        var sent = new AbStartGate();
        Assert.True(sent.TryCommit());
        Assert.False(sent.Withdraw());
        Assert.False(sent.TryCommit());
        Assert.Null(AbStartGate.Timeout(true,true,TimeSpan.FromSeconds(8)));
        Assert.Equal("NO_DOWNLOAD_LOG",AbStartGate.Timeout(true,true,TimeSpan.FromSeconds(25)));
    }
    [Fact]
    public void RecoveryAcceptsOnlyTheKnownPairAndKeepsOriginalXml()
    {
        var expected = AbStation.PrepareConfig(XDocument.Parse(Config),"COM3","demo.dcf");
        expected.Root!.Element("appSettings")!.Add(new XElement("add",new XAttribute("key","ConfigEnable"),new XAttribute("value","True")));
        var current = new XDocument(expected);
        Assert.True(AbStation.MatchesInterrupted(expected,current));
        var settings = current.Root!.Element("appSettings")!;
        settings.Elements().Last().SetAttributeValue("value","False");
        Assert.False(AbStation.MatchesInterrupted(expected,current));
        settings.Add(new XElement("add",new XAttribute("key","usbEnable"),new XAttribute("value","True")));
        var snapshot = current.ToString();
        Assert.True(AbStation.MatchesInterrupted(expected,current));
        Assert.Equal(snapshot,current.ToString());
        settings.Elements().First().SetAttributeValue("value","True");
        Assert.False(AbStation.MatchesInterrupted(expected,current));
        settings.Elements().First().SetAttributeValue("value","False");
        settings.Add(new XElement(settings.Elements().Last()));
        Assert.False(AbStation.MatchesInterrupted(expected,current));
    }
    [Fact]
    public void MissingBothFlagsAllowsOnlyManualHandoff()
    {
        var xml = XDocument.Parse(Config);
        Assert.False(AbStation.ManualMode(xml));
        xml.Descendants("add").Single(x=>(string?)x.Attribute("key")=="AutoStart").Remove();
        Assert.Throws<InvalidDataException>(()=>AbStation.PrepareConfig(xml,"COM3","demo.dcf"));
        xml.Descendants("add").Single(x=>(string?)x.Attribute("key")=="StartDownMode").Remove();
        Assert.True(AbStation.ManualMode(xml));
        Assert.Throws<InvalidDataException>(()=>AbStation.ValidateResident(xml,"COM3"));
        var prepared = AbStation.PrepareConfig(xml,"COM3","demo.dcf");
        AbStation.ValidateResident(prepared,"COM3");
        Assert.True(AbStation.ManualMode(prepared));
        Assert.Throws<InvalidDataException>(()=>AbStation.ValidateResident(prepared,"COM7"));
    }
    [Fact]
    public void ResidentLogIgnoresOldCompletionAndRejectsWrongPort()
    {
        const string old = "[COM3] 1: 开始下载\n[COM3] 2: 完成\n";
        Assert.Equal("WAITING",AbStation.FreshOutcome(old,old,"COM3"));
        Assert.Equal("DOWNLOADED",AbStation.FreshOutcome(old+old,old,"COM3"));
        Assert.Equal("UNKNOWN",AbStation.FreshOutcome(old+old,old,"COM7"));
        Assert.Equal("UNKNOWN",AbStation.FreshOutcome(old+"[COM3] 3: 完成\n",old,"COM3"));
    }
    [Fact]
    public void AutoStartRequiresLiveFirmwareAndNoConflictingFiles()
    {
        const string file = @"D:\runs\current\app.dcf";
        Assert.True(AbStartButton.FirmwareField("DownFile",""));
        Assert.False(AbStartButton.FirmwareField("","日志文件"));
        Assert.True(AbStartButton.SameFirmware(file,file));
        Assert.False(AbStartButton.SameFirmware("app.dcf",file));
        Assert.False(AbStartButton.SameFirmware(@"D:\runs\old\app.dcf",file));
        var doc = AbStation.PrepareConfig(XDocument.Parse(Config),"COM3",file);
        Assert.True(AbStation.ResidentFirmwareMatches(doc,file));
        doc.Descendants("add").Single(e=>(string?)e.Attribute("key")=="DownFile1").SetAttributeValue("value","other.dcf");
        Assert.False(AbStation.ResidentFirmwareMatches(doc,file));
        Assert.False(AbStartButton.SingleTarget([("COM3",true),("USB (COM7)",true)],"COM3"));
    }
    [Fact]
    public void NativeTriggerIsFixedAndRequiresExplicitAutoMode()
    {
        var info = AbStation.DownloadCommand(@"D:\test run\bin");
        Assert.False(info.UseShellExecute);
        Assert.Equal(@"D:\test run\bin",info.WorkingDirectory);
        Assert.Collection(info.ArgumentList, arg=>Assert.Equal("-b",arg),arg=>Assert.Equal("download.xm",arg));
        Assert.Equal("riscv32-elf-xmaker.exe",Path.GetFileName(info.FileName));
        var doc = XDocument.Parse(Config);
        Assert.True(AbStation.NativeMode(doc));
        var flag = doc.Descendants("add").Single(e=>(string?)e.Attribute("key")=="AutoStart");
        flag.SetAttributeValue("value","False"); Assert.False(AbStation.NativeMode(doc));
        flag.Remove(); Assert.False(AbStation.NativeMode(doc));
    }
    [Fact]
    public void ResidentAcceptsIdenticalCopiesButNotStaleImages()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ducom-ab-test-");
        var file = System.IO.Path.Combine(dir.FullName,"current.dcf");
        var other = System.IO.Path.Combine(dir.FullName,"selected.dcf");
        try
        {
            System.IO.File.WriteAllText(file,"same");
            System.IO.File.Copy(file,other);
            var config = AbStation.PrepareConfig(XDocument.Parse(Config),"COM3",other);
            Assert.True(AbStation.VerifiedSelection(config,file));
            System.IO.File.WriteAllText(other,"diff");
            Assert.False(AbStation.VerifiedSelection(config,file));
            Assert.False(AbStation.EquivalentDcf("selected.dcf",file));
        }
        finally { System.IO.File.Delete(file); System.IO.File.Delete(other); dir.Delete(); }
    }
    [Fact]
    public void SplitStartNamesAreNotConfusedWithStopOrErase()
    {
        Assert.True(AbStartButton.IsStart("开始(&S)"));
        Assert.True(AbStartButton.IsStart("开始 ▼"));
        Assert.True(AbStartButton.IsStop("停止下载"));
        Assert.False(AbStartButton.IsStart("开始擦除"));
        Assert.False(AbStartButton.IsStart("停止"));
    }
    [Fact]
    public void ProgressUsesRealBounds()
    {
        Assert.Equal(50,AbStartButton.Normalize(60,10,110));
        Assert.Null(AbStartButton.Normalize(1,0,0));
        Assert.Null(AbStartButton.Normalize(double.NaN,0,100));
    }
    [Fact]
    public void StripReservesWindowControlsAndShrinks()
    {
        var c = new AbWidthConverter();
        double Width(double w) => (double)c.Convert([w,320d,90d,260d],typeof(double),null!,System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Width(960)<Width(1280));
        Assert.True(Width(960)+320+90+260 < 960);
    }
}
