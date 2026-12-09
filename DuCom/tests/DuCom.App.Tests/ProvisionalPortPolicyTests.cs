using DuCom.Core.Ports;
using DuCom.Services;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class ProvisionalPortPolicyTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    [Fact]
    public void RemembersAPortThatTheLivePassHasNotSeenYet()
    {
        PortDiscoverySnapshot live = Snapshot(("COM9", "live-9"));
        IReadOnlyDictionary<string, DiscoveredPort> remembered = Details(("COM7", "cached-7"));

        var result = ProvisionalPortPolicy.Evaluate(live, ["COM7"], remembered, TimeSpan.FromMilliseconds(300), Window);

        Assert.Equal(ProvisionalPortOutcome.Kept, result.Outcome);
        Assert.Equal(["COM7", "COM9"], result.Snapshot.Names);
        Assert.Equal("cached-7", result.Snapshot.Details["COM7"].Description);
        Assert.Equal("live-9", result.Snapshot.Details["COM9"].Description);
    }

    [Fact]
    public void ConfirmsOnceTheLivePassContainsEveryRememberedPort()
    {
        PortDiscoverySnapshot live = Snapshot(("COM7", "live-7"));

        var result = ProvisionalPortPolicy.Evaluate(live, ["COM7"], Details(("COM7", "cached-7")), TimeSpan.FromMilliseconds(200), Window);

        Assert.Equal(ProvisionalPortOutcome.Confirmed, result.Outcome);
        Assert.Equal("live-7", result.Snapshot.Details["COM7"].Description);
    }

    [Fact]
    public void DropsRememberedPortsOnlyAfterTheWindowClosed()
    {
        PortDiscoverySnapshot live = Snapshot(("COM9", "live-9"));

        var result = ProvisionalPortPolicy.Evaluate(live, ["COM7"], Details(("COM7", "cached-7")), Window, Window);

        Assert.Equal(ProvisionalPortOutcome.Expired, result.Outcome);
        Assert.Equal(["COM9"], result.Snapshot.Names);
        Assert.Equal(["COM7"], result.Missing);
    }

    [Fact]
    public void NoRememberedPortsLeavesTheLiveSnapshotUntouched()
    {
        PortDiscoverySnapshot live = Snapshot(("COM9", "live-9"));

        var result = ProvisionalPortPolicy.Evaluate(live, [], new Dictionary<string, DiscoveredPort>(), TimeSpan.Zero, Window);

        Assert.Equal(ProvisionalPortOutcome.None, result.Outcome);
        Assert.Same(live, result.Snapshot);
    }

    private static PortDiscoverySnapshot Snapshot(params (string Name, string Description)[] ports)
    {
        Dictionary<string, DiscoveredPort> details = Details(ports);
        return new PortDiscoverySnapshot([.. details.Keys], details);
    }

    private static Dictionary<string, DiscoveredPort> Details(params (string Name, string Description)[] ports)
    {
        Dictionary<string, DiscoveredPort> details = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string description) in ports)
        {
            details[name] = new DiscoveredPort(name, DiscoveredPortType.UsbSerial, description, description,
                "vendor", "0000:0000", string.Empty, @"USB\VID_0000&PID_0000\1", string.Empty);
        }

        return details;
    }
}
