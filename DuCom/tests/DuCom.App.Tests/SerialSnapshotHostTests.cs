using DuCom.Automation;
using DuCom.PluginHost.Core;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class SerialSnapshotHostTests
{
    private static PortItemViewModel Port(string port) => new(port, _ => throw new InvalidOperationException(),
        _ => throw new InvalidOperationException(), deviceInstanceId: "PRIVATE-ID");

    [Fact]
    public void SerialReadRequiresBothExplicitStartupFlags()
    {
        Assert.Equal((false, false), StartupOptions.ResolveControlAccess(StartupOptions.ParseArguments([])));
        Assert.Equal((false, false), StartupOptions.ResolveControlAccess(StartupOptions.ParseArguments(["--allow-serial-read"])));
        Assert.Equal((true, false), StartupOptions.ResolveControlAccess(StartupOptions.ParseArguments(["--enable-control"])));
        Assert.Equal((true, false), StartupOptions.ResolveControlAccess(StartupOptions.ParseArguments(["--enable-control", "--allow-serial-read", "invalid"])));
        Assert.Equal((true, true), StartupOptions.ResolveControlAccess(StartupOptions.ParseArguments(["--enable-control", "--allow-serial-read"])));
    }

    [Fact]
    public async Task DefaultRegistryCannotDiscoverOrReadSerialData()
    {
        var registry = MainViewModel.CreateControlRegistry(new(["Consolas"]));
        foreach (string id in new[] { "serial.list", "serial.status", "session.list", "session.status" })
            Assert.Equal("UNKNOWN_COMMAND", (await registry.DispatchRemoteAsync(Request.Create(id), default)).Code);
        Assert.Equal(13, (await registry.DispatchRemoteAsync(Request.Create("commands.list"), default)).Data!.Value.GetArrayLength());
    }

    [Fact]
    public async Task LeaseMembershipIsIndependentOfOwnerContext()
    {
        var leases = new SerialLeaseCoordinator();
        var lease = leases.Acquire("fake", "activation", "task", "com7", null, false, false);
        var registry = MainViewModel.CreateControlRegistry(new(["Consolas"]), () =>
            MainViewModel.CaptureSerialSnapshot(["COM7"], [Port("com7")], new HashSet<string>(), [], leases));
        await leases.RunAsOwnerAsync(lease.LeaseId, async () =>
        {
            Assert.True(leases.CanUse("COM7"));
            var reply = await registry.DispatchRemoteAsync(Request.Create("serial.status", "COM7"), default);
            Assert.Equal("held", reply.Data!.Value.GetProperty("leaseState").GetString());
        });
        leases.Release(lease.LeaseId);
        var released = await registry.DispatchRemoteAsync(Request.Create("serial.status", "COM7"), default);
        Assert.Equal("free", released.Data!.Value.GetProperty("leaseState").GetString());
    }

    [Fact]
    public void UiCacheExcludesProvisionalHiddenFilteredAndRemovedPorts() => WpfTestDispatcher.Run(() =>
    {
        var workspace = SessionWorkspaceStartupTests.CreateWorkspace(["COM2"], []);
        try
        {
            workspace.HandleDiscoveredPorts(["COM2"]);
            var session = workspace.OpenPortAsync("COM2").GetAwaiter().GetResult();
            Assert.NotNull(session);
            session.IsInRightPane = true;
            var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "com3" };
            var live = new List<string> { "COM2", "COM3", "COM4", "COM5" };
            PortItemViewModel[] rows = [Port("COM2"), Port("COM3"), Port("COM4"), Port("COM6")];
            rows[2].IsHidden = true;
            var leases = new SerialLeaseCoordinator();
            var registry = MainViewModel.CreateControlRegistry(new(["Consolas"]), () =>
                MainViewModel.CaptureSerialSnapshot(live, rows, hidden, workspace.Sessions, leases));
            var list = registry.Dispatch(Request.Create("serial.list")).Data!.Value;
            Assert.Equal("COM2", Assert.Single(list.GetProperty("ports").EnumerateArray()).GetProperty("port").GetString());
            Assert.DoesNotContain("PRIVATE-ID", list.GetRawText(), StringComparison.Ordinal);
            var state = registry.Dispatch(Request.Create("session.status", "COM2", "right"));
            Assert.True(state.Data!.Value.GetProperty("isOpen").GetBoolean());
            live.Remove("COM2");
            Assert.Equal("SESSION_NOT_FOUND", registry.Dispatch(Request.Create("session.status", "COM2")).Code);
            Assert.True(session.IsOpen);
            Assert.Single(workspace.Sessions);
        }
        finally { workspace.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    });

    [Fact]
    public void OversizeIsRejectedBeforeEnumeratingSource()
    {
        var snapshot = MainViewModel.CaptureSerialSnapshot(new string[257], [], new HashSet<string>(), [], new());
        var registry = MainViewModel.CreateControlRegistry(new(["Consolas"]), () => snapshot);
        Assert.Equal("SNAPSHOT_TOO_LARGE", registry.Dispatch(Request.Create("serial.list")).Code);
    }
}
