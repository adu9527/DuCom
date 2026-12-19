using System.IO;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbHistoryTests : IDisposable
{
    private readonly DirectoryInfo _root=Directory.CreateTempSubdirectory("ducom-recent-");

    [Fact]
    public void RemovingCurrentRecordNeverRestoresAnotherProjectOrDeletesSources()
    {
        var first=new AbChoice(Path.Combine(_root.FullName,"app.cbp"),"Debug");
        File.WriteAllText(first.Path,"project");
        var other=new AbChoice(Path.Combine(_root.FullName,"other","app.cbp"),"Debug");
        var profile=new AbProfile("ide","downloader",true,true,true,[first,other]);
        var removed=profile.WithoutProjects([first with {Path=first.Path.ToUpperInvariant()}]);
        Assert.Equal(other,Assert.Single(removed.Recent));
        Assert.False(removed.Reopen);
        Assert.True(profile.WithoutProjects([other]).Reopen);
        Assert.Empty(profile.WithoutProjects(profile.Recent).Recent);
        Assert.False((profile with {Reopen=false}).WithoutProjects([other]).Reopen);
        Assert.False(AbProfile.IsMissingProject(first.Path));
        Assert.True(AbProfile.IsMissingProject(other.Path));
        Assert.Equal("project",File.ReadAllText(first.Path));
        File.Move(first.Path,first.Path+".renamed");
        Assert.True(AbProfile.IsMissingProject(first.Path));
    }

    [Fact]
    public void RenamedBindingIsDistinguishedFromAnUnselectedProfileAndOnlyItsPreferenceIsForgotten()
    {
        var prefs=Path.Combine(_root.FullName,"preferences");
        var a=new AbSettingSelection(Path.Combine(_root.FullName,"a","app.cbp"),prefs);
        var b=new AbSettingSelection(Path.Combine(_root.FullName,"b","app.cbp"),prefs);
        Assert.False(a.MissingConfiguration(rememberedOnly:true));
        Assert.True(a.MissingConfiguration());
        foreach (var project in new[]{a,b})
        {
            var folder=Directory.CreateDirectory(Path.Combine(project.Bin,"Settings"));
            var file=Path.Combine(folder.FullName,"chosen.setting");
            File.WriteAllText(file,"test");
            File.WriteAllText(Path.Combine(folder.FullName,"other.setting"),"other");
            Assert.False(project.MissingConfiguration());
            project.Select(file);
            Assert.False(project.MissingConfiguration(rememberedOnly:true));
        }
        var renamed=Path.Combine(a.Bin,"Settings","renamed.setting");
        File.Move(Path.Combine(a.Bin,"Settings","chosen.setting"),renamed);
        Assert.True(a.MissingConfiguration(rememberedOnly:true));
        a.Forget();
        Assert.False(a.MissingConfiguration());
        Assert.Equal("test",File.ReadAllText(renamed));
        Assert.Equal("chosen.setting",b.RequireName());
    }
    public void Dispose()=>_root.Delete(true);
}
