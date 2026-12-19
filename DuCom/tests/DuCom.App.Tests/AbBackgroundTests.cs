using DuCom.Services;
using System.IO;
using System.Xml.Linq;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbBackgroundTests
{
    [Fact]
    public void FlashSwitchPersistsAndDoesNotDisableBuilds()
    {
        var old=System.Text.Json.JsonSerializer.Deserialize<AbProfile>("""{"Ide":"ide","Downloader":"tool","AutoStart":true,"Restore":true,"Remember":true,"Recent":[]}""")!;
        Assert.True(old.FlashEnabled);
        Assert.True(old.AllowsMode("flash")); Assert.True(old.AllowsMode("only"));
        var disabled=(old with { FlashEnabled=false }).WithProject(new("example","Debug"));
        var restored=System.Text.Json.JsonSerializer.Deserialize<AbProfile>(System.Text.Json.JsonSerializer.Serialize(disabled))!;
        Assert.False(restored.FlashEnabled);
        Assert.False(restored.AllowsMode("only")); Assert.False(restored.AllowsMode("flash"));
        Assert.True(restored.AllowsMode("build")); Assert.True(restored.AllowsMode("rebuild"));
        Assert.False(restored.AllowsMode(null)); Assert.False(restored.AllowsMode("unknown"));
        Assert.True(restored.Restore); Assert.Single(restored.Recent);
    }
    [Fact]
    public void ClosedPortAndLegacyConfigAreIsolated()
    {
        var original=XDocument.Parse("<configuration><appSettings><add key='DownFile' value='old'/><add key='COMEnable' value='False'/><add key='COM99' value='True'/><add key='ConfigEnable' value='True'/><add key='AutoStart' value='True'/><add key='StartEraseMode' value='True'/></appSettings></configuration>");
        string before=original.ToString();
        var next=AbStation.BackgroundConfig(original,"COM3","测试 & app.dcf");
        var keys=next.Descendants("add").ToDictionary(e=>(string)e.Attribute("key")!,e=>(string)e.Attribute("value")!);
        Assert.Equal(before,original.ToString());
        Assert.Equal("True",keys["COM3"]); Assert.Equal("True",keys["COMEnable"]);
        Assert.Equal("False",keys["COM99"]); Assert.Equal("False",keys["StartEraseMode"]);
        Assert.Equal("False",keys["AutoStart"]); Assert.Equal("False",keys["usbEnable"]);
        Assert.Equal("False",keys["ConfigEnable"]); Assert.Equal("True",keys["StartDownMode"]);
        Assert.Equal("测试 & app.dcf",keys["DownFile"]);
        Assert.Throws<InvalidDataException>(()=>AbStation.BackgroundConfig(original,"COM03","a"));
    }
    [Theory]
    [InlineData("Vendor","CustomSpeed")]
    [InlineData("Low","LowSpeed")]
    [InlineData("Standard","MidSpeed")]
    [InlineData("High","HighSpeed")]
    public void SpeedChangesOnlyTheIsolatedDownloaderSettings(string option,string expected)
    {
        var original=XDocument.Parse("<configuration><appSettings><add key='DownFile' value='old'/><add key='SpeedMode' value='CustomSpeed'/></appSettings></configuration>");
        var before=original.ToString();
        var config=AbStation.BackgroundConfig(original,"COM7","app.dcf",speed:Enum.Parse<AbDownloadSpeed>(option));
        var speed=config.Descendants("add").Single(e=>(string?)e.Attribute("key")=="SpeedMode");
        Assert.Equal(expected,(string?)speed.Attribute("value"));
        Assert.Equal(before,original.ToString());
        var baseline=AbStation.BackgroundConfig(original,"COM7","app.dcf");
        Assert.Equal(option=="Vendor",AbStation.EquivalentSettings(baseline,config));
        speed.SetAttributeValue("value","CustomSpeed");
        Assert.True(AbStation.EquivalentSettings(baseline,config));
    }
    [Fact]
    public void LegacySpeedKeyIsOnlyCreatedByExplicitSelection()
    {
        var original=XDocument.Parse("<configuration><appSettings><add key='DownFile' value='old'/></appSettings></configuration>");
        var defaults=AbStation.BackgroundConfig(original,"COM7","app.dcf");
        Assert.DoesNotContain(defaults.Descendants("add"),e=>(string?)e.Attribute("key")=="SpeedMode");
        var standard=AbStation.BackgroundConfig(original,"COM7","app.dcf",speed:AbDownloadSpeed.Standard);
        Assert.Contains(standard.Descendants("add"),e=>(string?)e.Attribute("key")=="SpeedMode" && (string?)e.Attribute("value")=="MidSpeed");
        Assert.Throws<InvalidDataException>(()=>AbStation.BackgroundConfig(original,"COM7","app.dcf",speed:(AbDownloadSpeed)999));
    }
    [Fact]
    public void PostStartReadyIsDisplayOnly()
    {
        var wire=Ready();
        Assert.True(wire.Commit(new()));
        Assert.True(wire.Receive("DownSta|COM3|0|扫描中",_=>true));
        Assert.False(wire.Receive("DownSta|COM30|0|就绪",_=>true));
        Assert.True(wire.Receive("DownSta|COM3|0|就绪",_=>true));
        Assert.Equal("ready",wire.Phase);
        Assert.False(wire.Ready);
        Assert.False(wire.Commit(new()));
        Assert.False(wire.Writing);
    }
    [Theory]
    [InlineData("Other|custom",true)]
    [InlineData("CloseOK|COM3",true)]
    [InlineData("Other|COM30",false)]
    [InlineData("DownSta|COM3|0|扫描中",false)]
    [InlineData("Other|写入中",false)]
    [InlineData("Other|StartDownload",false)]
    [InlineData("Other|erase",false)]
    [InlineData("Other|错误",false)]
    [InlineData("Error|COM3",false)]
    public void OpaqueReplyMustExcludeActivityAndOtherPorts(string frame,bool expected) =>
        Assert.Equal(expected,AbBackgroundBurn.IsOpaqueCloseReply(frame,"COM3"));
    [Fact]
    public void EraseIsOptInAndOnlyChangesThisRun()
    {
        var source=XDocument.Parse("<configuration><appSettings><add key='DownFile' value='old'/><add key='StartEraseMode' value='False'/></appSettings></configuration>");
        var initial=source.ToString();
        var enabled=AbStation.BackgroundConfig(source,"COM3","app.dcf",eraseBeforeFlash:true);
        var next=AbStation.BackgroundConfig(source,"COM3","app.dcf");
        static string? Value(XDocument doc,string key) => (string?)doc.Descendants("add").Single(x=>(string?)x.Attribute("key")==key).Attribute("value");
        Assert.Equal("True",Value(enabled,"StartEraseMode")); Assert.Equal("True",Value(enabled,"StartDownMode"));
        Assert.Equal("False",Value(enabled,"AutoStart")); Assert.Equal("False",Value(next,"StartEraseMode"));
        Assert.False(AbStation.EquivalentSettings(next,enabled)); Assert.Equal(initial,source.ToString());
    }
    [Fact]
    public void VendorFormattingAllowedButChangingTheTargetOrModeIsNot()
    {
        var expected=XDocument.Parse("<configuration><appSettings><add key='COM3' value='True'/><add key='AutoStart' value='False'/></appSettings></configuration>");
        var current=XDocument.Parse("<configuration><appSettings><add value='False' key='AutoStart'/><add key='COM3' value='True'/></appSettings></configuration>");
        Assert.True(AbStation.EquivalentSettings(expected,current));
        current.Descendants("add").First().SetAttributeValue("value","True");
        Assert.False(AbStation.EquivalentSettings(expected,current));
        current.Descendants("add").First().SetAttributeValue("value","False");
        current.Descendants("add").Last().SetAttributeValue("key","COM30");
        Assert.False(AbStation.EquivalentSettings(expected,current));
    }
    [Fact]
    public void CachedFirmwareRetainsProjectSettingsAndDetectsDrift()
    {
        var root=Directory.CreateTempSubdirectory("ducom-native-ab-");
        try
        {
            var folder=Directory.CreateDirectory(Path.Combine(root.FullName,"first","Settings")).FullName;
            var previous=Path.Combine(root.FullName,"first","app.dcf");
            var next=Path.Combine(root.FullName,"second","app.dcf");
            File.WriteAllText(Path.Combine(folder,"b.setting"),"B");
            File.WriteAllText(Path.Combine(folder,"a.setting"),"A");
            var digest=AbStation.SettingsDigest(previous,default);
            Assert.NotNull(digest);
            AbStation.CopySettings(previous,next,digest,new(),default);
            Assert.Equal("a",AbStation.FirstSetting(next));
            Assert.Equal(digest,AbStation.SettingsDigest(next,default));
            var doc=AbStation.BackgroundConfig(XDocument.Parse("<configuration><appSettings><add key='DownFile' value='old'/></appSettings></configuration>"),"COM3",next,AbStation.FirstSetting(next));
            var keys=doc.Descendants("add").ToDictionary(e=>(string)e.Attribute("key")!,e=>(string)e.Attribute("value")!);
            Assert.Equal("True",keys["ConfigEnable"]); Assert.Equal("a",keys["ConfigFile"]);
            File.AppendAllText(Path.Combine(folder,"a.setting"),"X");
            Assert.NotEqual(digest,AbStation.SettingsDigest(previous,default));
            Assert.Equal(digest,AbStation.SettingsDigest(next,default));
        }
        finally { root.Delete(true); }
    }
    [Fact]
    public void HiddenCommandHasNoShellOrUserCommand()
    {
        var info=AbStation.BackMode(@"C:\test space\Downloader.exe",123);
        Assert.False(info.UseShellExecute);Assert.True(info.CreateNoWindow);
        Assert.Equal(["BackMode","123","-b"],info.ArgumentList.ToArray());
        Assert.Throws<InvalidOperationException>(()=>AbStation.BackMode("not-run",0));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReferenceSeparatesDevicePresenceAndUnscopedReady(bool readyFirst)
    {
        var wire=new AbWire("COM3");
        Assert.True(wire.Receive("StartOK|947",w=>w==947));
        const string ready="DownSta||0|Ready|connected";
        const string device="DevChange|1|COM3";
        Assert.True(wire.Receive(readyFirst ? ready : device,_=>true));
        Assert.False(wire.Commit(new()));
        Assert.False(wire.Receive("DevChange|1|COM30",_=>true));
        Assert.False(wire.Commit(new()));
        Assert.True(wire.Receive(readyFirst ? device : ready,_=>true));
        Assert.True(wire.Commit(new()));
        Assert.True(wire.Receive("DownSta||4500|download|block 12",_=>true));
        Assert.Equal(45m,wire.Percent);
        Assert.True(wire.Receive("DownSta|COM3|10000|成功|1.5s",_=>true));
        Assert.Equal("DOWNLOADED",wire.Result);
        Assert.False(wire.Commit(new()));
    }
    [Fact]
    public void DetailFailureWinsOverSuccess()
    {
        var wire=Ready(); Assert.True(wire.Commit(new()));
        wire.Receive("DownSta|COM3|2100|下载中",_=>true);
        wire.Receive("DownSta|COM3|10000|完成|CRC check fail",_=>true);
        Assert.Equal("IPC_VENDOR_ERROR",wire.Result);
    }
    private static AbWire Ready()
    {
        var wire=new AbWire("COM3");
        Assert.False(wire.Receive("StartOK|123",_=>false));
        Assert.False(wire.Receive("DevChange|1|COM3",_=>true));
        Assert.True(wire.Receive("StartOK|123",w=>w==123));
        Assert.False(wire.Receive("DevChange|1|COM33",_=>true));
        Assert.False(wire.Ready);
        Assert.True(wire.Receive("DevChange|1|COM3",_=>true));
        Assert.False(wire.Commit(new()));
        Assert.True(wire.Receive("DownSta|COM3|0|就绪",_=>true));
        Assert.True(wire.Ready);
        return wire;
    }
    [Theory]
    [InlineData("扫描中...")]
    [InlineData("扫描中")]
    [InlineData("Scanning...")]
    [InlineData("Scan...")]
    public void EarlyScanIsObservedWithoutSendingASecondRequest(string label)
    {
        var wire=new AbWire("COM3");
        Assert.True(wire.Receive("StartOK|123",w=>w==123));
        Assert.False(wire.Receive("DownSta|COM30|0|扫描中...",_=>true));
        Assert.False(wire.ScanPending);
        Assert.True(wire.Receive("DownSta|COM3|0|"+label,_=>true));
        Assert.True(wire.ScanPending);
        Assert.False(wire.Commit(new()));
        Assert.True(wire.AdoptScan(new(),false));
        Assert.True(wire.Scanning); Assert.False(wire.Sent);
        Assert.False(wire.AdoptScan(new(),false)); Assert.False(wire.Commit(new()));
        Assert.True(wire.Receive("DownSta|COM3|10000|完成",_=>true));
        Assert.Equal("IPC_UNCONFIRMED",wire.Result);
    }
    [Fact]
    public void ObservingScanDoesNotConsumeStartButOnlyFreshReadyCanAuthorizeIt()
    {
        var gate=new AbStartGate(); var wire=new AbWire("COM3");
        wire.Receive("StartOK|123",_=>true);
        wire.Receive("DownSta||0|扫描中...",_=>true);
        Assert.True(wire.AdoptScan(gate,true)); Assert.True(gate.Pending);
        wire.Receive("DevChange|1|COM3",_=>true);
        Assert.False(wire.Commit(gate));
        wire.Receive("DownSta|COM30|0|就绪",_=>true); Assert.False(wire.Commit(gate));
        wire.Receive("DownSta|COM3|0|未就绪",_=>true); Assert.False(wire.Commit(gate));
        wire.Receive("DownSta|COM3|0|就绪",_=>true); Assert.True(wire.Commit(gate));
        Assert.True(gate.Committed);
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"SCANNING",false));
        wire.Receive("DownSta|COM3|0|就绪",_=>true); Assert.False(wire.Commit(new()));
    }
    [Theory]
    [InlineData("DownSta|COM3|1200|下载中")]
    [InlineData("DownSta|COM3|0|擦除中")]
    [InlineData("DownSta|COM3|0|校验")]
    [InlineData("DownSta|COM3|0|开始下载")]
    [InlineData("DownSta|COM3|bad|下载中")]
    [InlineData("DownSta|COM3|0|就绪|下载中")]
    [InlineData("DevChange|removed|COM3")]
    [InlineData("DevChange|0|COM3")]
    public void NeverStartAfterTransferOrTargetLoss(string frame)
    {
        var gate=new AbStartGate(); var wire=new AbWire("COM3");
        wire.Receive("StartOK|123",_=>true);
        wire.Receive("DownSta|COM3|0|扫描中",_=>true);
        Assert.True(wire.AdoptScan(gate,false));
        wire.Receive(frame,_=>true);
        wire.Receive("DownSta|COM3|0|就绪",_=>true);
        Assert.False(wire.Commit(gate));
    }
    [Theory]
    [InlineData("DownSta|COM3|0|完成",true)]
    [InlineData("DownSta||10000|就绪",true)]
    [InlineData("DownSta|COM30|0|完成",false)]
    [InlineData("DownSta|COM3|0|扫描中",false)]
    [InlineData("DownSta|COM3|0|完成|校验错误",false)]
    [InlineData("DownSta|COM3|123|下载中",false)]
    public void OnlyRecognizedCompletionNotificationsAreDiscarded(string message,bool idle) =>
        Assert.Equal(idle,AbBackgroundBurn.IsCompletionNotice(message,"COM3"));
    [Theory]
    [InlineData("DownSta||9917|完成|1.96s",true)]
    [InlineData("DownSta|COM3|0|就绪|connected",true)]
    [InlineData("DownSta|COM3|10000|统计|1.96s",true)]
    [InlineData("DownSta|COM3|0|扫描中...",false)]
    [InlineData("DownSta|COM3|0|初始化",false)]
    [InlineData("DownSta|COM3|0|正在写入",false)]
    [InlineData("DownSta|COM3|0|完成|下载中",false)]
    [InlineData("DownSta|COM3|0|就绪|擦除",false)]
    [InlineData("DownSta|COM3|0|完成|CRC fail",false)]
    [InlineData("DownSta|COM30|0|就绪",false)]
    [InlineData("DownSta|COM3|2400|unknown",false)]
    [InlineData("DownSta|COM3|0|开始",false)]
    [InlineData("DownSta|COM3|10000|process|Programming",false)]
    [InlineData("DownSta|COM3|10000|processing",false)]
    [InlineData("DownSta|COM3|0|复位",false)]
    [InlineData("DownSta|COM3|NaN|完成",false)]
    [InlineData("Other|COM3|0|完成",false)]
    public void PostCompletionStatusCannotMaskNewActivity(string frame,bool expected) =>
        Assert.Equal(expected,AbBackgroundBurn.IsPostCompletionStatus(frame,"COM3"));
    [Theory]
    [InlineData("开始擦除,完成","ERASING")]
    [InlineData("开始擦除,擦除完成,开始下载,完成","DOWNLOADED")]
    [InlineData("开始擦除,完成,开始下载,完成","DOWNLOADED")]
    [InlineData("开始擦除,开始下载,完成","DOWNLOADED")]
    [InlineData("开始擦除,完成,开始下载","WRITING")]
    [InlineData("开始擦除,错误,开始下载,完成","FAILED")]
    [InlineData("开始擦除,完成,开始擦除,开始下载,完成","UNKNOWN")]
    [InlineData("开始下载,开始擦除,完成","UNKNOWN")]
    public void OnlyDownloadAfterEraseCanConfirmFlash(string sequence,string expected)
    {
        var log=string.Concat(sequence.Split(',').Select(x=>"[COM3] 12:00:00: "+x+"\r\n"));
        Assert.Equal(expected,AbStation.EraseRunOutcome(log,"COM3"));
        Assert.Equal("UNKNOWN",AbStation.EraseRunOutcome(log,"COM30"));
        Assert.NotEqual("DOWNLOADED",AbStation.Outcome(log,"COM3"));
    }
    [Fact]
    public void EraseCompletionIsNeverDownloadCompletion()
    {
        var wire=new AbWire("COM3",true);
        wire.Receive("StartOK|123",_=>true);
        wire.Receive("DownSta|COM3|0|就绪",_=>true);
        Assert.True(wire.Commit(new()));
        wire.Receive("DownSta|COM3|200|擦除中",_=>true);
        Assert.True(wire.Erasing); Assert.True(wire.TransferObserved);
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"SCANNING",false));
        wire.Receive("DownSta|COM3|10000|完成",_=>true);
        Assert.Null(wire.Result); Assert.False(wire.HasCompletionEvidence);
        wire.Receive("DownSta|COM3|9000|下载中",_=>true);
        Assert.False(wire.Erasing);
        wire.Receive("DownSta|COM3|10000|完成",_=>true);
        Assert.True(wire.HasCompletionEvidence);
        Assert.Equal("IPC_UNCONFIRMED",wire.Result); // Still needs the target download log.
    }
    [Fact]
    public void NoLogUpgradeForScanOnlyCompletionOrVerificationOnly()
    {
        foreach(var stage in new[]{"扫描中","校验"})
        {
            var wire=Ready(); Assert.True(wire.Commit(new()));
            wire.Receive("DownSta|COM3|9917|"+stage,_=>true);
            wire.Receive("DownSta|COM3|0|完成",_=>true);
            Assert.Equal("IPC_UNCONFIRMED",wire.Result); Assert.False(wire.HasCompletionEvidence);
        }
    }
    [Fact]
    public void OnlyOneFreshCompleteTargetScanLogQualifies()
    {
        var root=Directory.CreateTempSubdirectory("ducom-scan-");
        try
        {
            string path=Path.Combine(root.FullName,"Log_0001.txt");
            const string scan="[COM3] 10:00:00: 扫描中...";
            File.WriteAllText(path,scan,AbWire.Encoding936);
            Assert.False(AbStation.TargetScanLogged(root.FullName,"COM3"));
            File.AppendAllText(path,"\r\r\n",AbWire.Encoding936);
            Assert.True(AbStation.TargetScanLogged(root.FullName,"COM3"));
            Assert.False(AbStation.TargetScanLogged(root.FullName,"COM30"));
            File.AppendAllText(path,"[COM3] 10:00:01: 错误: 串口发送错误\r\r\n",AbWire.Encoding936);
            Assert.Equal("IPC_SERIAL_TX_ERROR",AbStation.ReadRunState(root.FullName,"COM3"));
            Assert.Equal("UNKNOWN",AbStation.ReadRunState(root.FullName,"COM30"));
            File.AppendAllText(path,"[COM3] 10:00:02: 开始下载\n",AbWire.Encoding936);
            Assert.Equal("UNKNOWN",AbStation.ReadRunState(root.FullName,"COM3"));
            File.WriteAllText(path,scan+"\n",AbWire.Encoding936);
            File.WriteAllText(Path.Combine(root.FullName,"Log_0002.txt"),scan+"\n",AbWire.Encoding936);
            Assert.False(AbStation.TargetScanLogged(root.FullName,"COM3"));
        }
        finally {root.Delete(true);}
    }
    [Fact]
    public void AnonymousScanNeedsEvidenceAndCanNeverTriggerStart()
    {
        var wire=new AbWire("COM3");
        wire.Receive("StartOK|123",_=>true);
        Assert.True(wire.Receive("DownSta||0|扫描中...",_=>true));
        Assert.False(wire.AdoptScan(new(),false)); Assert.False(wire.Commit(new()));
        Assert.True(wire.AdoptScan(new(),true)); Assert.False(wire.Sent);
    }
    [Theory]
    [InlineData("下载中")]
    [InlineData("烧录中")]
    [InlineData("扫描停止")]
    [InlineData("擦除中")]
    public void EarlyWritesAndNonScanStatesAreNotAdopted(string label)
    {
        var wire=Ready(); wire.Receive("DownSta|COM3|0|"+label,_=>true);
        Assert.False(wire.AdoptScan(new(),true)); Assert.False(wire.Commit(new()));
        Assert.Equal("IPC_UNEXPECTED_ACTIVITY",wire.Result);
    }
    [Theory]
    [InlineData("DevChange|removed|COM3",true)]
    [InlineData("DevChange|removed|COM30",false)]
    [InlineData("DownSta|COM3|0|未就绪",true)]
    [InlineData("DownSta|COM3|0|就绪|下载中",false)]
    [InlineData("DownSta|COM3|100|下载中",false)]
    [InlineData("DownSta|COM3|0|扫描中...",false)]
    public void ExitNotificationsNeverHideTransferFrames(string frame,bool idle) =>
        Assert.Equal(idle,AbBackgroundBurn.IsIdleNotice(frame,"COM3"));
    [Theory]
    [InlineData("DevChange|0|COM88",true)]
    [InlineData("DevChange|0|",true)]
    [InlineData("DevChange|0|COM8",false)]
    [InlineData("DownSta||0|未就绪|",true)]
    [InlineData("DownSta|COM88|0|串口已关闭",true)]
    [InlineData("DownSta|COM88|0|就绪|下载中",false)]
    [InlineData("DownSta|COM88|0|扫描中...",false)]
    [InlineData("DownSta|COM88|1|就绪",false)]
    [InlineData("DownSta|COM88|10000|校验",false)]
    [InlineData("CloseCom",true)]
    [InlineData("CloseCom|COM89",false)]
    [InlineData("Unknown|COM88",false)]
    public void CleanupAllowsOnlyRecognizedCloseReplies(string frame,bool safe) =>
        Assert.Equal(safe,AbBackgroundBurn.IsCloseAck(frame,"COM88",true));
    [Fact]
    public void NeverForceAnUnconfirmedTransferOrPendingFrames()
    {
        var wire=Ready(); Assert.True(wire.Commit(new()));
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"UNKNOWN",false));
        wire.Receive("DownSta|COM3|0|扫描中",_=>true);
        Assert.True(AbBackgroundBurn.CanStop(wire,false,"SCANNING",false));
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"SCANNING",true));
        wire.Receive("DownSta|COM3|1400|下载中",_=>true);
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"SCANNING",false));
        Assert.False(AbBackgroundBurn.CanStop(wire,true,"WRITING",false));
        Assert.False(AbBackgroundBurn.CanStop(wire,false,"UNKNOWN",false));
    }
    [Fact]
    public void ScanIsNotWriteAndCannotReappearAfterWrite()
    {
        var wire=Ready(); Assert.True(wire.Commit(new()));
        Assert.False(wire.Scanning);
        Assert.True(wire.Receive("DownSta|COM3|0|扫描中",_=>true));
        Assert.True(wire.Scanning); Assert.False(wire.Writing);
        Assert.True(wire.Receive("DownSta|COM3|10000|完成",_=>true));
        Assert.Equal("IPC_UNCONFIRMED",wire.Result);
        var next=Ready();Assert.True(next.Commit(new()));
        Assert.True(next.Receive("DownSta|COM3|1200|下载中",_=>true));
        Assert.False(next.Receive("DownSta|COM3|0|扫描中",_=>true));
        Assert.False(next.Scanning); Assert.Equal(12m,next.Percent);
    }
    [Fact]
    public void StartOnceAndRequireSeparateTerminal()
    {
        var wire=Ready();
        Assert.True(wire.Commit(new())); Assert.False(wire.Commit(new()));
        Assert.False(wire.Receive("DownSta|COM33|10000|成功",_=>true));
        Assert.True(wire.Receive("DownSta|COM3|1234|下载中",_=>true));
        Assert.Equal(12.34m,wire.Percent);
        Assert.True(wire.Receive("DownSta|COM3|10000|校验",_=>true));
        Assert.Null(wire.Result);
        Assert.True(wire.Receive("DownSta|COM3|10000|烧录完成",_=>true));
        Assert.Equal("DOWNLOADED",wire.Result);
        Assert.False(wire.Receive("Error|COM3|fail",_=>true));
    }
    [Theory]
    [InlineData("DownSta|COM3|10000|失败")]
    [InlineData("DownSta|COM3|10000|未完成")]
    [InlineData("DownSta|COM3|10000|成功")]
    [InlineData("DownSta|COM3|NaN|完成")]
    [InlineData("DownSta|COM3|10001|完成")]
    [InlineData("DownSta|COM3|0|not ready")]
    [InlineData("Error|COM3|lost")]
    public void NoFalseSuccess(string input)
    {
        var wire=Ready(); Assert.True(wire.Commit(new()));
        wire.Receive(input,_=>true);
        Assert.NotEqual("DOWNLOADED",wire.Result); Assert.False(wire.Commit(new()));
    }
    [Theory]
    [InlineData("DevChange|removed|COM3")]
    [InlineData("DownSta|COM3|0|未就绪")]
    [InlineData("DownSta|COM3|0|not ready")]
    [InlineData("Error|blocked")]
    [InlineData("DownSta|COM3|0|Unknown")]
    [InlineData("DownSta|COM3|0|unready")]
    public void LateUnreadyRevokesPendingStart(string notice)
    {
        var wire=Ready();
        wire.Receive(notice,_=>true);
        Assert.False(wire.Commit(new()));
    }
    [Fact]
    public void CancellationAndWrongPidBlockStart()
    {
        var gate=new AbStartGate();Assert.True(gate.Withdraw());
        var wire=Ready(); Assert.False(wire.Commit(gate));
        Assert.False(wire.Receive("DownSta|COM3|0|ready",_=>false));
        Assert.False(wire.Commit(new()));
    }
    [Fact]
    public void RealWindowTransportUsesOnlyTwoSyntheticEndpoints()
    {
        WpfTestDispatcher.Run(() =>
        {
            using var host=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("DuCom_test_host"){WindowStyle=0,Width=0,Height=0});
            using var peer=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("DuCom_test_peer"){WindowStyle=0,Width=0,Height=0});
            var received=new List<string>();
            var commands=new List<string>();
            nint Capture(int msg,nint data,ref bool handled,List<string> list)
            {
                if (msg!=0x4a) return 0;
                handled=true;
                list.Add(AbBackgroundBurn.ReadPacket(data) ?? "invalid");
                return 1;
            }
            host.AddHook((nint h,int m,nint s,nint d,ref bool ok)=>Capture(m,d,ref ok,received));
            peer.AddHook((nint h,int m,nint s,nint d,ref bool ok)=>Capture(m,d,ref ok,commands));
            var wire=new AbWire("COM88");
            foreach (var text in new[]{"StartOK|"+peer.Handle,"DevChange|1|COM88","DownSta|COM88|0|ready","DownSta|COM88|3200|下载中","DownSta|COM88|10000|完成"})
            {
                Assert.True(AbBackgroundBurn.Send(host.Handle,text,500));
                Assert.Equal(text,received[^1]);
                Assert.True(wire.Receive(received[^1],w=>w==peer.Handle));
                if (wire.Commit(new())) Assert.True(AbBackgroundBurn.Send(peer.Handle,"StartDownload",500));
            }
            Assert.Equal("DOWNLOADED",wire.Result);
            Assert.Equal(32m,wire.Percent);
            Assert.True(AbBackgroundBurn.Send(peer.Handle,"CloseCom",500));
            Assert.Equal(["StartDownload","CloseCom"],commands.ToArray());
        });
    }
    [Fact]
    public void EncodingAndBounds()
    {
        const string text="DownSta|COM3|4500|下载中";
        Assert.Equal(text,AbWire.Decode(AbWire.Encoding936.GetBytes(text+"\0")));
        Assert.Null(AbWire.Decode([0x81])); Assert.Null(AbWire.Decode([1,0,2])); Assert.Null(AbWire.Decode(new byte[65537]));
    }
    [Fact]
    public void DiskSeedCopiesOnlyVerifiedObjectsAndPreservesTimestamp()
    {
        var root=Directory.CreateTempSubdirectory("ducom-ab-objects-");
        try
        {
            string src=Directory.CreateDirectory(Path.Combine(root.FullName,"old","nested")).FullName;
            string dst=Path.Combine(root.FullName,"new");
            var old=new AbStation.ObjectIndex("headers",new(),new());
            foreach (var file in new[]{"same.o","changed.o","bad.o","same.dcf","same.exe"})
            {
                var path=Path.Combine(src,file);
                File.WriteAllText(path,file);
                old.Objects.Add(Path.Combine("nested",file),AbStation.Hash(path));
            }
            File.AppendAllText(Path.Combine(src,"bad.o"),"corrupt");
            int n=AbStation.CopyVerifiedObjects(Path.GetDirectoryName(src)!,dst,old,["same","bad"],new(),CancellationToken.None);
            Assert.Equal(1,n);
            var output=Assert.Single(Directory.EnumerateFiles(dst,"*",SearchOption.AllDirectories));
            Assert.Equal("same.o",File.ReadAllText(output));
            Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(src,"same.o")),File.GetLastWriteTimeUtc(output));
        }
        finally {root.Delete(true);}
    }
    [Fact]
    public void ObjectReuseExcludesChangedUnitsAndAmbiguousNames()
    {
        var old=new AbStation.ObjectIndex("headers",new(){["a.c"]="1",["b.c"]="2",["x/c.c"]="3",["y/c.c"]="4"},new());
        var next=old with {Units=new(old.Units){["a.c"]="5"}};
        Assert.Equal("b",Assert.Single(AbStation.Reusable(old,next)));
        Assert.Empty(AbStation.Reusable(old,next with { Context="other" }));
        Assert.Empty(AbStation.Reusable(old,old));
        next.Units.Remove("a.c"); Assert.Empty(AbStation.Reusable(old,next));
    }
}
