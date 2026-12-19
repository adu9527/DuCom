using DuCom.Services;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbCompatibilityTests
{
    [Theory]
    [InlineData("riscv32")]
    [InlineData("riscv32-v1")]
    [InlineData("riscv32-v2")]
    [InlineData("RISCV32-V3")]
    public void RecognizesSdkCompilerFamiliesButStillRequiresRv32Output(string compiler)
    {
        var project=XDocument.Parse($"<CodeBlocks_project_file><Project><Option compiler='{compiler}'/><Build><Target title='Debug'><Option output='Output/bin/app.rv32'/></Target></Build></Project></CodeBlocks_project_file>");
        Assert.Equal("Debug",Assert.Single(AbProfile.ParseTargets(project)));
        project.Descendants("Option").Last().SetAttributeValue("output","Output/bin/other.exe");
        Assert.Throws<InvalidDataException>(()=>AbProfile.ParseTargets(project));
    }

    [Fact]
    public void OlderResourcePreprocessingDoesNotAllowCustomCommands()
    {
        var doc=XDocument.Parse("<Project><ExtraCommands><Add before='$compiler $options $includes -E -P -x c -c &quot;$(PROJECT_DIR)output/bin/res.xm&quot; -o &quot;$(PROJECT_DIR)output/bin/res.bat&quot;'/></ExtraCommands></Project>");
        AbStation.ValidateHooks(doc);
        doc.Root!.Add(new XElement("Option",new XAttribute("buildCommand","other.exe")));
        Assert.Throws<InvalidDataException>(()=>AbStation.ValidateHooks(doc));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyConfigDoesNotCarryOverErasePretestOrOtherPorts(bool manual)
    {
        var doc=XDocument.Parse("<configuration><appSettings><add key='DownFile1' value='old'/><add key='StartPreTestMode' value='True'/><add key='StartEraseMode' value='True'/><add key='COM7' value='True'/><add key='SpeedMode' value='MidSpeed'/></appSettings></configuration>");
        var next=AbStation.BackgroundConfig(doc,manual?"":"COM15","new.dcf",manual:manual);
        var keys=next.Descendants("add").ToDictionary(x=>x.Attribute("key")!.Value,x=>x.Attribute("value")!.Value);
        Assert.Equal("new.dcf",keys["DownFile"]); Assert.Equal("new.dcf",keys["DownFile1"]);
        Assert.Equal("MidSpeed",keys["SpeedMode"]);
        Assert.Equal("False",keys["StartPreTestMode"]); Assert.Equal("False",keys["StartEraseMode"]);
        Assert.Equal("False",keys["COM7"]); Assert.Equal("False",keys["AutoStart"]);
        Assert.Equal(!manual,keys.ContainsKey("COM15")); Assert.Equal(manual?"False":"True",keys["COMEnable"]);
        Assert.Throws<InvalidDataException>(()=>AbStation.BackgroundConfig(doc,"","new.dcf",eraseBeforeFlash:true,manual:true));
        doc.Root!.Element("appSettings")!.Add(new XElement("add",new XAttribute("key","com7"),new XAttribute("value","False")));
        Assert.Throws<InvalidDataException>(()=>AbStation.BackgroundConfig(doc,"COM15","new.dcf"));
    }

    [Fact]
    public void CopiesRuntimeResourcesButNotLogsOrSecondDownloader()
    {
        var root=Directory.CreateTempSubdirectory("ducom-ab-layout-");
        try
        {
            string[] required=["Downloader.exe","Downloader.exe.config",@"ScanGun\MAC地址.config",@"ja-JP\Downloader.resources.dll",@"dlls\drivers.dll",@"x86\helper.dll"];
            foreach(var file in required.Concat(["Downloader.config",@"ScanGun\Downloader.exe",@"DebugDatas\Log_01.txt",@"Backup\old.dll"]))
            {
                var path=Path.Combine(root.FullName,file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,"test");
            }
            var actual=AbStation.RuntimeFiles(root.FullName,default).Select(f=>Path.GetRelativePath(root.FullName,f));
            Assert.Equal(required.Order(StringComparer.Ordinal),actual.Order(StringComparer.Ordinal));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("Start download","Download finished","DOWNLOADED")]
    [InlineData("Start download","Failed to download","FAILED")]
    [InlineData("Start erase","Finished","UNKNOWN")]
    [InlineData("Scan...","Finished","UNKNOWN")]
    [InlineData("Scanning...","Scanning...","SCANNING")]
    [InlineData("开始下载","完成","DOWNLOADED")]
    public void Utf8AndEnglishLogsRequireTransferEvidence(string first,string last,string expected)
    {
        var root=Directory.CreateTempSubdirectory("ducom-ab-log-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName,"Log_001.txt"),$"[COM3] 10:00:00: {first}\r\n[COM3] 10:00:01: {last}\r\n",Encoding.UTF8);
            Assert.Equal(expected,AbStation.ReadRunState(root.FullName,"COM3"));
            Assert.Equal("UNKNOWN",AbStation.ReadRunState(root.FullName,"COM30"));
            var packet="DownSta|COM3|0|就绪|";
            Assert.Equal(packet,AbWire.Decode(Encoding.UTF8.GetBytes(packet+"\0")));
            Assert.Equal(packet,AbWire.Decode(AbWire.Encoding936.GetBytes(packet+"\0")));
        }
        finally {root.Delete(true);}
    }
}
