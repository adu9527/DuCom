using System.IO;
using System.Text;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbSettingDocumentTests : IDisposable
{
    private readonly DirectoryInfo _root=Directory.CreateTempSubdirectory("ducom-settings-");
    private string FileName=>Path.Combine(_root.FullName,"earphone.setting");
    private string BackupRoot=>Path.Combine(_root.FullName,"backups");
    private const string Sample="<configuration>\r\n <appSettings>\r\n<!-- <add key='name' value='a'/> -->\n"+
        "  <add value = 'abc' key='Name'/>\r\n <add key=\"xyz\" value=\"&#x41;\" />\n"+
        " <add key='Title'\r\n   value = \"测试\"/>\r\n </appSettings>\r\n</configuration>";

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void PreservesEncodingAndOnlyEditsAttributeValues(bool bom,bool unicode)
    {
        Encoding enc=unicode ? new UnicodeEncoding(false,true) : new UTF8Encoding(bom);
        string xml=$"<?xml version='1.0' encoding='{enc.WebName}'?>\r\n"+Sample;
        File.WriteAllText(FileName,xml,enc);
        var before=File.ReadAllBytes(FileName);
        var doc=AbSettingDocument.Load(FileName);
        Assert.Equal("abc",doc.Values["NAME"]);
        Assert.Equal("A",doc.Values["xyz"]);
        var backup=doc.Save(new Dictionary<string,string>{{"name","a&'b"},{"TITLE","\"<\r\n>"},{"xyz","A"}},BackupRoot);
        Assert.Equal(before,File.ReadAllBytes(backup));
        Assert.StartsWith(BackupRoot,backup,StringComparison.Ordinal);
        var expected=xml.Replace("abc","a&amp;&apos;b",StringComparison.Ordinal).Replace("测试","&quot;&lt;&#xD;&#xA;&gt;",StringComparison.Ordinal);
        Assert.Equal(enc.GetPreamble().Concat(enc.GetBytes(expected)),File.ReadAllBytes(FileName));
        Assert.Equal("\"<\r\n>",doc.Values["Title"]);
        var second=doc.Save(new Dictionary<string,string>{{"name","next"}},BackupRoot);
        Assert.NotEqual(backup,second);
        Assert.Equal(expected,File.ReadAllText(second));
        Assert.Equal("next",AbSettingDocument.Load(FileName).Values["Name"]);
    }

    [Theory]
    [InlineData("<configuration/>","SETTING_INVALID")]
    [InlineData("<configuration><appSettings><add key='x' value='1'/><add key='X' value='2'/></appSettings></configuration>","SETTING_DUPLICATE")]
    [InlineData("<!DOCTYPE root SYSTEM 'file:///missing'>"+Sample,"SETTING_INVALID")]
    [InlineData(Sample+"<broken","SETTING_INVALID")]
    public void RefusesMalformedDocuments(string xml,string error)
    {
        File.WriteAllText(FileName,xml);
        Assert.Equal(error,Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load(FileName)).Message);
    }

    [Fact]
    public void OtherEditorsCannotOverwriteTheFirstSave()
    {
        File.WriteAllText(FileName,Sample);
        var original=AbSettingDocument.Load(FileName);
        var stale=AbSettingDocument.Load(FileName);
        original.Save(new Dictionary<string,string>{{"name","new"}},BackupRoot);
        var expected=File.ReadAllBytes(FileName);
        var ex=Assert.Throws<InvalidDataException>(()=>stale.Save(new Dictionary<string,string>{{"name","bad"}},BackupRoot));
        Assert.Equal("SETTING_CHANGED",ex.Message);
        Assert.Equal(expected,File.ReadAllBytes(FileName));
    }

    [Fact]
    public void InvalidKeyOrBackupFailureLeavesTheSourceUntouched()
    {
        File.WriteAllText(FileName,Sample);
        var doc=AbSettingDocument.Load(FileName);
        Assert.Throws<InvalidDataException>(()=>doc.Save(new Dictionary<string,string>{{"x","bad"}},BackupRoot));
        File.WriteAllText(BackupRoot,"no directory");
        Assert.Equal("SETTING_BACKUP",Assert.Throws<InvalidDataException>(()=>doc.Save(new Dictionary<string,string>{{"name","new"}},BackupRoot)).Message);
        Assert.Equal(Sample,File.ReadAllText(FileName));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void BusyOrCorruptInputCannotReplaceSource()
    {
        File.WriteAllText(FileName,Sample);
        var doc=AbSettingDocument.Load(FileName);
        var patch=new Dictionary<string,string>{{"name","new"}};
        using (File.Open(FileName,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            Assert.Equal("SETTING_CHANGED",Assert.Throws<InvalidDataException>(()=>doc.Save(patch,BackupRoot)).Message);
        }
        patch["name"]="not\0xml";
        Assert.Equal("SETTING_VALUE",Assert.Throws<InvalidDataException>(()=>doc.Save(patch,BackupRoot)).Message);
        Assert.Equal(Sample,File.ReadAllText(FileName));
        File.WriteAllBytes(FileName,[0xef,0xbb,0xbf,0x80]);
        Assert.Equal("SETTING_INVALID",Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load(FileName)).Message);
    }

    [Fact]
    public void RejectsUnsupportedPathsAndOversizeBeforeParsing()
    {
        Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load("earphone.setting"));
        Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load(FileName+".xml"));
        Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load(FileName+":stream.setting"));
        File.WriteAllBytes(FileName,new byte[1024*1024+1]);
        Assert.Equal("SETTING_TOO_LARGE",Assert.Throws<InvalidDataException>(()=>AbSettingDocument.Load(FileName)).Message);
    }

    public void Dispose()=>_root.Delete(true);
}
