using DuCom.Automation;
using Xunit;

namespace DuCom.App.Tests;

public sealed class CommandPolicyTests
{
    [Fact]
    public async Task LocalActionsAreHiddenAndCannotRunOverIpc()
    {
        int calls = 0;
        var registry = new CommandRegistry([new("local.test", "local test", r => Reply.Ok(r, ++calls))]);
        var request = Request.Create("local.test");
        Assert.Equal("PERMISSION_DENIED", (await registry.DispatchRemoteAsync(request, default)).Code);
        Assert.Equal(0, calls);
        foreach (var list in new[] { Request.Create("commands.list"), Request.Create("commands.list", "--details") })
            Assert.DoesNotContain("local.test", (await registry.DispatchRemoteAsync(list, default)).Data!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.True(registry.Dispatch(request).Success);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("x.y.z")]
    [InlineData("view.Bad")]
    [InlineData("view.-bad")]
    [InlineData("view.")]
    [InlineData(".get")]
    [InlineData("view.a--b")]
    public void InvalidIdentifiersAreRejected(string id) =>
        Assert.Throws<ArgumentException>(() => new CommandRegistry([ViewCommands.ReadSetting(id, () => true)]));

    [Fact]
    public async Task QueriesDoNotWriteOrExposeExceptionDetails()
    {
        var registry = new CommandRegistry([ViewCommands.ReadSetting("settings.wrap", () => true),
            ViewCommands.ReadSetting<int>("settings.fail", () => throw new InvalidOperationException("private"))]);
        Assert.Equal("INVALID_ARGUMENT", (await registry.DispatchRemoteAsync(Request.Create("settings.wrap", "on"), default)).Code);
        Assert.True((await registry.DispatchRemoteAsync(Request.Create("settings.wrap", "get"), default)).Data!.Value.GetProperty("value").GetBoolean());
        var failed = await registry.DispatchRemoteAsync(Request.Create("settings.fail", "get"), default);
        Assert.Equal("COMMAND_FAILED", failed.Code);
        Assert.Null(failed.Data);
    }

    [Fact]
    public async Task CancelledCallsDoNotWriteAndAsyncReadCanBeInterrupted()
    {
        int writes = 0;
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new CommandRegistry([ViewCommands.Sidebar(() => false, _ => writes++)],
            [new("info.wait", "info wait", (_, _) => pending.Task),
             new("info.ready", "info ready", (r, _) => Task.FromResult(Reply.Ok(r, 1)))]);
        var ready = Request.Create("info.ready");
        Assert.Equal("ASYNC_REQUIRED", registry.Dispatch(ready).Code);
        Assert.True((await registry.DispatchRemoteAsync(ready, default)).Success);
        using var stop = new CancellationTokenSource();
        var work = registry.DispatchRemoteAsync(Request.Create("info.wait"), stop.Token);
        await stop.CancelAsync();
        Assert.Equal("CANCELLED", (await work.WaitAsync(TimeSpan.FromSeconds(2))).Code);
        pending.SetCanceled();
        Assert.Equal("CANCELLED", (await registry.DispatchRemoteAsync(Request.Create("view.sidebar", "on"), stop.Token)).Code);
        Assert.Equal(0, writes);
        var details = await registry.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);
        var items = details.Data!.Value.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.True(items["info.wait"].GetProperty("isAsync").GetBoolean());
        Assert.Equal("ReadOnly", items["info.wait"].GetProperty("access").GetString());
        Assert.Equal("ViewState", items["view.sidebar"].GetProperty("access").GetString());
    }
}
