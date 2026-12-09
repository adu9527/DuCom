using System.IO;
using System.Xml.Linq;
using Xunit;

namespace DuCom.App.Tests;

/// <summary>
/// Structural guards for the session workspace: the command strip must scroll instead of
/// overflowing, and the bottom send panel must be driven by the per-port switch.
/// </summary>
public sealed class SessionWorkspaceXamlTests
{
    [Fact]
    public void CommandStripScrollsLongGroupsInsteadOfOverflowing()
    {
        XDocument document = XDocument.Load(Path.Combine(SourceRoot(), "SessionWorkspace.xaml"));

        XElement strip = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ScrollViewer" &&
            (string?)element.Attribute("VerticalScrollBarVisibility") == "Auto");
        Assert.Equal("Disabled", (string?)strip.Attribute("HorizontalScrollBarVisibility"));

        XElement commands = Assert.Single(strip.Descendants(), element =>
            (string?)element.Attribute("ItemsSource") == "{Binding SelectedGroupCommands}");
        Assert.Equal("ItemsControl", commands.Name.LocalName);

        // The strip row is content-sized but capped, so the scroll viewport is always bounded.
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "RowDefinition" &&
            element.Descendants().Any(child => (string?)child.Attribute("Property") == "MaxHeight"));
    }

    [Fact]
    public void SendPaneVisibilityFollowsThePerPortSwitch()
    {
        string xaml = File.ReadAllText(Path.Combine(SourceRoot(), "SessionWorkspace.xaml"));

        Assert.DoesNotContain("DataContext.IsBottomSendVisible", xaml);
        Assert.Contains("{Binding IsSendPaneVisible}", xaml);
    }

    [Fact]
    public void SerialParametersPopupExposesThePerPortSendPanelSwitch()
    {
        string xaml = File.ReadAllText(Path.Combine(SourceRoot(), "SettingsWindow.xaml"));

        Assert.Contains("{Binding SerialParameters.SerialParameterBottomSendVisible}", xaml);
        Assert.Contains("{DynamicResource Settings.BottomSendPanel}", xaml);
    }

    [Fact]
    public void RestoredSessionsAndQueuedPortsRenderAsConnecting()
    {
        string mainWindow = File.ReadAllText(Path.Combine(SourceRoot(), "MainWindow.xaml"));
        Assert.Contains("{Binding IsRestoring}", mainWindow);
        Assert.Contains("{Binding IsConnecting}", mainWindow);

        string workspace = File.ReadAllText(Path.Combine(SourceRoot(), "SessionWorkspace.xaml"));
        Assert.Contains("{Binding IsSendPaneVisible}", workspace);
    }

    private static string SourceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DuCom.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException(), "src", "DuCom");
    }
}
