using System.IO;
using System.Xml.Linq;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbSettingSelectionTests : IDisposable
{
    private readonly DirectoryInfo _root=Directory.CreateTempSubdirectory("ducom-ab-selection-");
    private string Preferences=>Path.Combine(_root.FullName,"prefs");
    private AbSettingSelection Project(string name)=>new(Path.Combine(_root.FullName,name,"projects","bt8970","app.cbp"),Preferences);
    private static string Add(AbSettingSelection project,string file)
    {
        var folder=Directory.CreateDirectory(Path.Combine(project.Bin,"Settings"));
        var path=Path.Combine(folder.FullName,file);
        File.WriteAllText(path,"<configuration><appSettings><add key='sys_sleep_time' value='45'/></appSettings></configuration>");
        return path;
    }
    [Fact]
    public void RemembersByProjectNotChipOrEditFileAndNeverPicksDeletedReplacement()
    {
        var a=Project("a");var b=Project("b");
        var second=Add(a,"earphone-2.setting");var first=Add(a,"earphone.setting");
        Add(b,"earphone.setting");Add(b,"earphone-2.setting");
        Assert.Equal("earphone.setting",a.RequireName());
        a.Select(second);
        AbSettingDocument.Load(first).Save(new Dictionary<string,string>{{"sys_sleep_time","60"}},Path.Combine(_root.FullName,"backup"));
        Assert.Equal("earphone-2.setting",Project("a").RequireName());
        Assert.Equal("45",AbSettingDocument.Load(second).Values["sys_sleep_time"]);
        Assert.Equal("earphone.setting",Project("b").RequireName());
        Assert.Throws<InvalidDataException>(()=>b.Select(first));
        File.Delete(second);
        Assert.Throws<InvalidDataException>(()=>Project("a").RequireName());
        a.Select(first);
        Assert.Equal("earphone.setting",Project("a").RequireName());
    }
    [Fact]
    public void MissingOrAmbiguousSettingCannotSilentlyChooseWrongProfile()
    {
        var a=Project("a");
        Assert.Throws<InvalidDataException>(()=>a.RequireName());
        var file=Add(a,"first.setting");
        Assert.Equal("first.setting",a.RequireName());
        Add(a,"second.setting");
        Assert.Throws<InvalidDataException>(()=>a.RequireName());
        a.Select(file);
        Assert.Equal("first.setting",a.RequireName());
        Assert.Throws<InvalidDataException>(()=>AbSettingSelection.RequireStaged(Path.Combine(a.Bin,"app.dcf"),@"..\first.setting"));
    }
    [Fact]
    public void DownloadOnlyRefreshesSettingsWithoutIgnoringSourceOrResourceChanges()
    {
        var a=Project("a");
        Add(a,"earphone.setting");var file=Add(a,"earphone-2.setting");a.Select(file);
        var source=Path.Combine(_root.FullName,"a");
        var live=Path.Combine(a.Bin,"app.dcf");var staged=Path.Combine(_root.FullName,"staged","app.dcf");
        string BuildHash()=>AbStation.Fingerprint(source,new(),default,settings:Path.GetDirectoryName(file));
        var before=BuildHash();var original=AbStation.SettingsDigest(live,default);
        AbSettingDocument.Load(file).Save(new Dictionary<string,string>{{"sys_sleep_time","60"}},Path.Combine(_root.FullName,"backup"));
        Assert.Equal(before,BuildHash());
        var updated=AbStation.SettingsDigest(live,default);
        Assert.NotEqual(original,updated);
        AbStation.CopySettings(live,staged,updated,new(),default);
        var stem=AbSettingSelection.RequireStaged(staged,a.RequireName());
        var cfg=AbStation.BackgroundConfig(XDocument.Parse("<configuration><appSettings><add key='DownFile' value=''/></appSettings></configuration>"),"COM15",staged,stem);
        Assert.Equal("earphone-2",cfg.Descendants("add").Single(e=>(string?)e.Attribute("key")=="ConfigFile").Attribute("value")!.Value);
        var copy=Path.Combine(Path.GetDirectoryName(staged)!,"Settings",stem+".setting");
        Assert.Equal("60",AbSettingDocument.Load(copy).Values["sys_sleep_time"]);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!,"resource.bin"),"resource");
        Assert.NotEqual(before,BuildHash());
        var changed=BuildHash();File.WriteAllText(Path.Combine(source,"main.c"),"source");
        Assert.NotEqual(changed,BuildHash());
    }
    public void Dispose()=>_root.Delete(true);
}
