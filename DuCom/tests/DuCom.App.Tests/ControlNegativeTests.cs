using System.Text.Json;
using DuCom.Automation;
using Xunit;

namespace DuCom.App.Tests;

public sealed class ControlNegativeTests
{
    [Fact]
    public void EmptyRequestIdIsRejectedWithoutWrites()
    {
        var fixture = new Fixture();
        var request = Request.Create("view.sidebar", "on") with { RequestId = Guid.Empty };

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void MissingArgumentArrayIsRejectedWithoutWrites()
    {
        var fixture = new Fixture();
        var request = new Request(1, Guid.NewGuid(), "view.sidebar", null!);

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void NullArgumentElementIsRejectedWithoutWrites()
    {
        var fixture = new Fixture();
        var request = Request.Create("view.sidebar", "on", null!);

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, fixture.Writes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankCommandIsRejectedWithoutWrites(string command)
    {
        var fixture = new Fixture();
        var request = Request.Create(command, "on");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void InvalidArgumentCountIsRejectedWithoutWrites()
    {
        var fixture = new Fixture();
        Request[] requests =
        [
            Request.Create("view.sidebar"),
            Request.Create("view.sidebar", "get", "on"),
        ];

        foreach (Request request in requests)
        {
            Reply reply = fixture.Registry.Dispatch(request);
            AssertError(reply, request, "INVALID_ARGUMENT");
        }

        Assert.Equal(0, fixture.Writes);
    }

    [Theory]
    [InlineData("VIEW.SIDEBAR")]
    [InlineData("View.Sidebar")]
    public void CommandIdIsCaseSensitive(string command)
    {
        var fixture = new Fixture();
        var request = Request.Create(command, "on");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "UNKNOWN_COMMAND");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void UnregisteredCommandIsRejectedWithoutWrites()
    {
        var fixture = new Fixture();
        var request = Request.Create("serial.open", "COM1");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "UNKNOWN_COMMAND");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void CommandsListRejectsExtraArguments()
    {
        var fixture = new Fixture();
        var request = Request.Create("commands.list", "extra");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void RegisteringBuiltInCommandsListThrows()
    {
        var duplicate = new CommandSpec(
            "commands.list",
            "commands list",
            _ => throw new InvalidOperationException("The duplicate command must not execute."));

        Assert.Throws<ArgumentException>(() => new CommandRegistry([duplicate]));
    }

    [Fact]
    public void CommandsListIsSortedAndExposesOnlyIdAndUsage()
    {
        var demo = new CommandSpec("demo.alpha", "demo alpha", request => Reply.Ok(request, new { ok = true }), CommandAccess.ReadOnly);
        var fixture = new Fixture(demo);

        Reply reply = fixture.Registry.Dispatch(Request.Create("commands.list"));

        Assert.True(reply.Success);
        JsonElement data = reply.Data!.Value;
        Assert.Equal(JsonValueKind.Array, data.ValueKind);

        Assert.Collection(
            data.EnumerateArray(),
            item => Assert.Equal("commands.list", item.GetProperty("id").GetString()),
            item => Assert.Equal("demo.alpha", item.GetProperty("id").GetString()),
            item => Assert.Equal("view.sidebar", item.GetProperty("id").GetString()));

        foreach (JsonElement item in data.EnumerateArray())
        {
            Assert.Collection(
                item.EnumerateObject(),
                property => Assert.Equal("id", property.Name),
                property => Assert.Equal("usage", property.Name));
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("usage").GetString()));
        }
    }

    [Fact]
    public void ErrorReplySerializesRequestIdentityWithNullData()
    {
        var fixture = new Fixture();
        var request = Request.Create("VIEW.SIDEBAR", "on");
        Reply reply = fixture.Registry.Dispatch(request);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
        JsonElement root = document.RootElement;
        Assert.Equal(request.RequestId, root.GetProperty("requestId").GetGuid());
        Assert.Equal(request.Command, root.GetProperty("command").GetString());
        Assert.Equal("UNKNOWN_COMMAND", root.GetProperty("code").GetString());
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("data").ValueKind);
    }

    private static void AssertError(Reply reply, Request request, string code)
    {
        Assert.Equal(code, reply.Code);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(request.Command, reply.Command);
        Assert.False(reply.Success);
        Assert.Null(reply.Data);
    }

    private sealed class Fixture
    {
        private bool _visible;
        private int _writes;

        public Fixture(params CommandSpec[] commands)
        {
            List<CommandSpec> specs =
            [
                ViewCommands.Sidebar(() => _visible, value => { _visible = value; _writes++; }),
                .. commands,
            ];
            Registry = new CommandRegistry(specs);
        }

        public CommandRegistry Registry { get; }

        public int Writes => _writes;
    }
}
