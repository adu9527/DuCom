using DuCom.Services;
using DuCom.ViewModels;
using System.IO;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbStepsTests
{
    [Theory]
    [InlineData(false,false,null)]
    [InlineData(false,true,"only")]
    [InlineData(true,false,"build")]
    [InlineData(true,true,"flash")]
    public void StartResolvesOnlyTheCheckedSteps(bool compile,bool flash,string? expected)
    {
        var steps=new AbSteps(compile,flash);
        var profile=new AbProfile("","",true,true,true,[]);
        Assert.Equal(expected,steps.Mode);
        Assert.Equal(expected!=null,profile.AllowsMode(steps.Mode));
        var disabled=profile with {FlashEnabled=false};
        Assert.Equal(!flash && expected!=null,disabled.AllowsMode(steps.Mode));
        Assert.True(disabled.AllowsMode(steps.WithFlash(false).Mode));
        Assert.False(disabled.AllowsMode("rebuild-flash"));
    }

    [Theory]
    [InlineData("LowSpeed","Low")]
    [InlineData("MidSpeed","Standard")]
    [InlineData("HighSpeed","High")]
    [InlineData("FutureSpeed","Vendor")]
    public void InitialSelectionUsesKnownSpeedWithoutEditingConfig(string value,string expected)
    {
        var dir=Directory.CreateTempSubdirectory("ab-speed-");
        try
        {
            var exe=Path.Combine(dir.FullName,"Downloader.exe");
            var config=Path.Combine(dir.FullName,"Downloader.config");
            Assert.Equal(AbDownloadSpeed.Vendor,AbStation.InitialSpeed(exe));
            var xml=$"<configuration><appSettings><add key='SpeedMode' value='{value}'/></appSettings></configuration>";
            File.WriteAllText(config,xml);
            Assert.Equal(expected,AbStation.InitialSpeed(exe).ToString());
            Assert.Equal(xml,File.ReadAllText(config));
        }
        finally { dir.Delete(true); }
    }
}
