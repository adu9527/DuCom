using DuCom.Services;
using System.IO;
using System.Xml.Linq;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbStationTests
{
    private const string Begin = "[COM3] 2026/01/01 12:00:00: 开始下载\r\n";
    private const string End = "[COM3] 2026/01/01 12:00:10: 完成\r\n";
    [Theory]
    [InlineData("[COM3] 01: 扫描中...\r\r\n", "SCANNING")]
    [InlineData("[COM3] 01: 扫描中...\n" + Begin, "WRITING")]
    [InlineData("[COM3] 01: 扫描中...\n[COM3] 02: 开始: 高速模式\n", "WAITING")]
    [InlineData("[COM32] 01: 扫描中...\n", "UNKNOWN")]
    [InlineData(Begin + End, "DOWNLOADED")]
    [InlineData(End, "UNKNOWN")]
    [InlineData(Begin + Begin + End, "UNKNOWN")]
    [InlineData(Begin + "[COM32] 01: 完成\n", "UNKNOWN")]
    [InlineData(Begin + "[COM3] 01: 完成", "WRITING")]
    [InlineData("[COM3] 01: 开始擦除\n" + End, "UNKNOWN")]
    [InlineData(Begin + "[COM3] 01: 下载失败\n" + End, "FAILED")]
    public void MatchesOnlyOneCompleteDownload(string log, string expected) => Assert.Equal(expected, AbStation.Outcome(log));

    [Theory]
    [InlineData("开始", true)]
    [InlineData("Start", true)]
    [InlineData("开始擦除", false)]
    [InlineData("停止", false)]
    [InlineData("Restart", false)]
    public void OnlyExactStartCaption(string caption, bool allowed) => Assert.Equal(allowed, AbStartButton.IsStart(caption));

    [Fact]
    public void RequiresSingleTargetAndCorrectDcf()
    {
        var doc = XDocument.Parse("<configuration><appSettings><add key='COM3' value='True'/><add key='COMEnable' value='True'/><add key='AutoStart' value='True'/><add key='StartDownMode' value='True'/><add key='DebugMode' value='True'/><add key='DownFile' value='app.dcf'/><add key='DownFile1' value='app.dcf'/></appSettings></configuration>");
        AbStation.ValidateConfig(doc, "app.dcf");
        Assert.Throws<InvalidDataException>(() => AbStation.ValidateConfig(doc, "old.dcf"));
        doc.Root!.Element("appSettings")!.Add(XElement.Parse("<add key='COM32' value='True'/>"));
        Assert.Throws<InvalidDataException>(() => AbStation.ValidateConfig(doc, "app.dcf"));
    }

    [Fact]
    public void CopyRemovesSideEffects()
    {
        const string line = "riscv32-elf-xmaker -b download.xm || goto err";
        Assert.Equal("build", AbStation.BuildOnly("build\nif exist C:\\upload\\upload.bat (call upload)\n" + line));
        Assert.Throws<InvalidDataException>(() => AbStation.BuildOnly(line + "\n" + line));
    }
}
