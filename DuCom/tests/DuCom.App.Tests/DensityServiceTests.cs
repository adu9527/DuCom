using System.Windows;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class DensityServiceTests
{
    [Theory]
    [InlineData(1366, 768, "Compact")]
    [InlineData(1536, 864, "Compact")]
    [InlineData(1920, 1080, "Standard")]
    [InlineData(1707, 960, "Standard")]
    [InlineData(2560, 1440, "Comfortable")]
    [InlineData(2048, 1152, "Standard")]
    [InlineData(3840, 2160, "Wide")]
    public void SelectTier_UsesLogicalWorkArea(double width, double height, string expected)
    {
        Assert.Equal(expected, DensityService.SelectTier(width, height));
    }

    [Fact]
    public void Apply_Compact_UpdatesTypographyAndControlTokens()
    {
        ResourceDictionary resources = [];
        DensityService.Apply(resources, 1366, 768, 1.0);

        Assert.Equal("Compact", DensityService.Mode);
        Assert.Equal(12d, resources["Fs.Small"]);
        Assert.Equal(13d, resources["Fs.Body"]);
        Assert.Equal(28d, resources["Size.ToolbarControl"]);
        Assert.Equal(new GridLength(200), resources["Size.ConnectionColumn"]);
        Assert.Equal(new CornerRadius(8), resources["Radius.Medium"]);
    }

    [Fact]
    public void Apply_ComfortableAndWide_UseLargerScale()
    {
        ResourceDictionary comfortable = [];
        DensityService.Apply(comfortable, 2560, 1440, 1.0);
        Assert.Equal("Comfortable", DensityService.Mode);
        Assert.Equal(15d, comfortable["Fs.Body"]);
        Assert.Equal(32d, comfortable["Size.ToolbarControl"]);

        ResourceDictionary wide = [];
        DensityService.Apply(wide, 3840, 2160, 1.0);
        Assert.Equal("Wide", DensityService.Mode);
        Assert.Equal(16d, wide["Fs.Body"]);
        Assert.Equal(34d, wide["Size.ToolbarControl"]);
    }

    [Fact]
    public void Apply_4KAt150Percent_SelectsComfortableTierFromLogicalSize()
    {
        ResourceDictionary resources = [];
        DensityService.Apply(resources, 3840 / 1.5, 2160 / 1.5, 1.5);

        Assert.Equal("Comfortable", DensityService.Mode);
        Assert.Equal(1.5, DensityService.DpiScale);
        Assert.Equal(3840, DensityService.PhysicalWidth);
        Assert.Equal(2160, DensityService.PhysicalHeight);
    }
}
