using DuCom.Automation;
using DuCom.Core.Storage;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class LogGrantTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public async Task ExplicitAccessExpiresAndCannotResumeAfterTargetChange()
    {
        int reads = 0;
        bool valid = true;
        Clock clock = new();
        var grant = new SessionLogGrant(() => valid, () => { reads++; return new(null, null, 0, []); }, clock);
        var settings = new ApplicationSettingsViewModel(["Consolas"]);
        Request request = Request.Create("log.tail", grant.Handle, "1");
        var off = MainViewModel.CreateControlRegistry(settings, () => SerialSnapshot.Overflow);
        Assert.Equal("UNKNOWN_COMMAND", (await off.DispatchRemoteAsync(request, default)).Code);
        var registry = MainViewModel.CreateControlRegistry(settings, logs: grant);
        Assert.Equal("PERMISSION_DENIED", (await registry.DispatchRemoteAsync(Request.Create("log.tail", "wrong", "1"), default)).Code);
        Assert.Equal(0, reads);
        Assert.True((await registry.DispatchRemoteAsync(request, default)).Success);
        clock.Seconds = 600;
        Assert.Equal("PERMISSION_DENIED", (await registry.DispatchRemoteAsync(request, default)).Code);
        Assert.Equal(1, reads);
        var second = new SessionLogGrant(() => valid, () => throw new InvalidOperationException());
        valid = false;
        Assert.False(second.IsEnabled);
        valid = true;
        Assert.False(second.IsEnabled);
    }

    [Fact]
    public async Task SlidingWindowOnlyReturnsReceivedSegmentsAndExpiresLostAnchor()
    {
        var store = new BudgetedLineStore(100000, 32);
        void Add(string text, LineDirection direction = LineDirection.Rx) => store.Append(direction, DateTimeOffset.UnixEpoch, text, true);
        var grant = new SessionLogGrant(() => true, () => store.SnapshotTail(3, 1024));
        var registry = MainViewModel.CreateControlRegistry(new(["Consolas"]), logs: grant);
        Task<Reply> Next(string cursor) => registry.DispatchRemoteAsync(Request.Create("log.next", grant.Handle, cursor, "10"), default);
        Add("a"); Add("private", LineDirection.Tx); Add("b");
        var tail = await registry.DispatchRemoteAsync(Request.Create("log.tail", grant.Handle, "10"), default);
        Assert.Equal(["a", "b"], LogPageTestSupport.Lines(tail));
        var cursor = LogPageTestSupport.NextCursor(tail)!;
        Add("private", LineDirection.System); Add("c");
        var next = await Next(cursor);
        Assert.Equal(["c"], LogPageTestSupport.Lines(next));
        cursor = LogPageTestSupport.NextCursor(next)!;
        Assert.Empty(LogPageTestSupport.Lines(await Next(cursor)));
        Add("d"); Add("e"); Add("f");
        Assert.Equal("CURSOR_EXPIRED", (await Next(cursor)).Code);
        grant.Revoke();
        Assert.Equal("PERMISSION_DENIED", (await Next(cursor)).Code);
    }
}
