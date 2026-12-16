using DuCom.Automation;
using Xunit;

namespace DuCom.App.Tests;

public sealed class ControlContractTests
{
    [Fact]
    public void ExplicitStateIsIdempotentAndDiscoverable()
    {
        bool visible = false;
        int writes = 0;
        var registry = new CommandRegistry([ViewCommands.Sidebar(() => visible, value => { visible = value; writes++; })]);
        Assert.True(registry.Dispatch(Request.Create("view.sidebar", "on")).Success);
        Assert.True(registry.Dispatch(Request.Create("view.sidebar", "on")).Success);
        Assert.Equal(1, writes);
        Assert.True(registry.Dispatch(Request.Create("view.sidebar", "get")).Data!.Value.GetProperty("visible").GetBoolean());
        Assert.Contains("view.sidebar", registry.Dispatch(Request.Create("commands.list")).Data!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.True(registry.Dispatch(Request.Create("view.sidebar", "off")).Success);
        Assert.False(visible);
    }

    [Fact]
    public void InvalidRequestsNeverMutate()
    {
        var spec = ViewCommands.Sidebar(() => false, _ => Assert.Fail("Unexpected write"));
        var registry = new CommandRegistry([spec]);
        var request = Request.Create("view.sidebar", "on");
        Assert.Equal("VERSION_MISMATCH", registry.Dispatch(request with { SchemaVersion = 2 }).Code);
        Assert.Equal("INVALID_ARGUMENT", registry.Dispatch(request with { Arguments = ["on", "off"] }).Code);
        Assert.Equal("UNKNOWN_COMMAND", registry.Dispatch(Request.Create("firmware.flash")).Code);
        Assert.Throws<ArgumentException>(() => new CommandRegistry([spec, spec]));
    }

    [Fact]
    public async Task SerialSnapshotUsesHostRegistryOverCurrentUserPipe()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var registry = ViewModels.MainViewModel.CreateControlRegistry(new(["Consolas"]), () =>
            new([new("COM9", true)], [new("COM9", ViewModels.SerialSnapshotPane.Left, true, false)],
                new Dictionary<string, ViewModels.SerialSnapshotLeaseState>()));
        var server = LocalPipe.ServeAsync(registry.DispatchRemoteAsync, stop.Token);
        try
        {
            var list = await LocalPipe.SendAsync(Environment.ProcessId, Request.Create("commands.list", "--details"), stop.Token);
            Assert.Equal(17, list.Data!.Value.GetArrayLength());
            foreach (var request in new[] { Request.Create("serial.list"), Request.Create("serial.status", "COM9"),
                Request.Create("session.list"), Request.Create("session.status", "COM9", "left") })
            {
                var reply = await LocalPipe.SendAsync(Environment.ProcessId, request, stop.Token);
                Assert.True(reply.Success);
                Assert.Contains("COM9", reply.Data!.Value.GetRawText(), StringComparison.Ordinal);
            }
            Assert.Equal("UNKNOWN_COMMAND", (await LocalPipe.SendAsync(Environment.ProcessId, Request.Create("serial.open", "COM9"), stop.Token)).Code);
        }
        finally
        {
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task GrantedRxOverPipeStopsAtRevocation()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = new Core.Storage.BudgetedLineStore(4096, 256);
        store.Append(Core.Storage.LineDirection.Rx, DateTimeOffset.UnixEpoch, "first", true);
        var grant = new ViewModels.SessionLogGrant(() => true, () => store.SnapshotTail(256, 4096));
        var registry = ViewModels.MainViewModel.CreateControlRegistry(new(["Consolas"]), logs: grant);
        var server = LocalPipe.ServeAsync(registry.DispatchRemoteAsync, stop.Token);
        Task<Reply> Send(Request request) => LocalPipe.SendAsync(Environment.ProcessId, request, stop.Token);
        try
        {
            var tail = await Send(Request.Create("log.tail", grant.Handle, "10"));
            Assert.Equal(["first"], LogPageTestSupport.Lines(tail));
            store.Append(Core.Storage.LineDirection.Rx, DateTimeOffset.UnixEpoch, "second", true);
            var next = Request.Create("log.next", grant.Handle, LogPageTestSupport.NextCursor(tail)!, "1");
            Assert.Equal(["second"], LogPageTestSupport.Lines(await Send(next)));
            grant.Revoke();
            Assert.Equal("PERMISSION_DENIED", (await Send(next)).Code);
        }
        finally
        {
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task CurrentUserPipeDispatchesAndStops()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        bool visible = false;
        var registry = new CommandRegistry([ViewCommands.Sidebar(() => visible, value => visible = value)]);
        Task server = LocalPipe.ServeAsync(registry.DispatchRemoteAsync, stop.Token);
        try
        {
            foreach (string state in new[] { "on", "get", "off" })
            {
                var request = Request.Create("view.sidebar", state);
                Reply reply = await LocalPipe.SendAsync(Environment.ProcessId, request, stop.Token);
                Assert.True(reply.Success);
                Assert.Equal(request.RequestId, reply.RequestId);
                Assert.Equal(state != "off", reply.Data!.Value.GetProperty("visible").GetBoolean());
            }
        }
        finally
        {
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
