using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class BottomSendViewCommandTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetReadsInitialVisibilityWithoutWriting(bool initialVisible)
    {
        var fixture = new Fixture(initialVisible);
        var request = Request.Create("view.bottom-send", "get");

        Reply reply = fixture.Registry.Dispatch(request);

        Assert.True(reply.Success);
        Assert.Equal(initialVisible, Visible(reply));
        Assert.Equal(initialVisible, fixture.Visible);
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void OnEnablesAndIsIdempotent()
    {
        var fixture = new Fixture(initialVisible: false);
        Request first = Request.Create("view.bottom-send", "on");
        Reply firstReply = fixture.Registry.Dispatch(first);

        Assert.True(firstReply.Success);
        Assert.Equal(first.RequestId, firstReply.RequestId);
        Assert.Equal("view.bottom-send", firstReply.Command);
        Assert.True(Visible(firstReply));
        Assert.True(fixture.Visible);
        Assert.Equal(1, fixture.Writes);

        Reply secondReply = fixture.Registry.Dispatch(Request.Create("view.bottom-send", "on"));

        Assert.True(secondReply.Success);
        Assert.True(Visible(secondReply));
        Assert.True(fixture.Visible);
        Assert.Equal(1, fixture.Writes);
    }

    [Fact]
    public void OffDisablesAndIsIdempotent()
    {
        var fixture = new Fixture(initialVisible: true);
        Request first = Request.Create("view.bottom-send", "off");
        Reply firstReply = fixture.Registry.Dispatch(first);

        Assert.True(firstReply.Success);
        Assert.Equal(first.RequestId, firstReply.RequestId);
        Assert.Equal("view.bottom-send", firstReply.Command);
        Assert.False(Visible(firstReply));
        Assert.False(fixture.Visible);
        Assert.Equal(1, fixture.Writes);

        Reply secondReply = fixture.Registry.Dispatch(Request.Create("view.bottom-send", "off"));

        Assert.True(secondReply.Success);
        Assert.False(Visible(secondReply));
        Assert.False(fixture.Visible);
        Assert.Equal(1, fixture.Writes);
    }

    [Fact]
    public void MissingArgumentIsRejectedWithoutWriting()
    {
        var fixture = new Fixture(initialVisible: true);
        var request = Request.Create("view.bottom-send");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.True(fixture.Visible);
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void ExtraArgumentsAreRejectedWithoutWriting()
    {
        var fixture = new Fixture(initialVisible: true);
        var request = Request.Create("view.bottom-send", "on", "off");

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.True(fixture.Visible);
        Assert.Equal(0, fixture.Writes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ON")]
    [InlineData("Get")]
    [InlineData("toggle")]
    [InlineData("on ")]
    public void InvalidArgumentIsRejectedWithoutChangingState(string argument)
    {
        var fixture = new Fixture(initialVisible: true);
        var request = Request.Create("view.bottom-send", argument);

        Reply reply = fixture.Registry.Dispatch(request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.True(fixture.Visible);
        Assert.Equal(0, fixture.Writes);
    }

    [Fact]
    public void CommandsListDiscoversBottomSendExactlyOnce()
    {
        var fixture = new Fixture(initialVisible: true);

        Reply reply = fixture.Registry.Dispatch(Request.Create("commands.list"));

        Assert.True(reply.Success);
        JsonElement[] matches = reply.Data!.Value.EnumerateArray()
            .Where(item => item.GetProperty("id").GetString() == "view.bottom-send")
            .ToArray();
        JsonElement match = Assert.Single(matches);
        Assert.Equal("view bottom-send get|on|off (global)", match.GetProperty("usage").GetString());
        Assert.Contains(
            reply.Data!.Value.EnumerateArray(),
            item => item.GetProperty("id").GetString() == "commands.list");
        Assert.Contains(
            reply.Data!.Value.EnumerateArray(),
            item => item.GetProperty("id").GetString() == "view.sidebar");
    }

    [Fact]
    public void BottomSendAndSidebarStatesAreIndependent()
    {
        bool sidebarVisible = true;
        bool bottomSendVisible = true;
        int sidebarWrites = 0;
        int bottomSendWrites = 0;
        var registry = new CommandRegistry([
            ViewCommands.Sidebar(
                () => sidebarVisible,
                value => { sidebarVisible = value; sidebarWrites++; }),
            BottomSendViewCommand.Create(
                () => bottomSendVisible,
                value => { bottomSendVisible = value; bottomSendWrites++; }),
        ]);

        Reply bottomOff = registry.Dispatch(Request.Create("view.bottom-send", "off"));

        Assert.True(bottomOff.Success);
        Assert.False(bottomSendVisible);
        Assert.True(sidebarVisible);
        Assert.Equal(0, sidebarWrites);
        Assert.Equal(1, bottomSendWrites);

        Reply sidebarOff = registry.Dispatch(Request.Create("view.sidebar", "off"));

        Assert.True(sidebarOff.Success);
        Assert.False(sidebarVisible);
        Assert.False(bottomSendVisible);
        Assert.Equal(1, sidebarWrites);
        Assert.Equal(1, bottomSendWrites);
    }

    [Fact]
    public void SuccessReturnsReadBackStateRatherThanRequestedValue()
    {
        bool actualVisible = false;
        int writes = 0;
        var registry = new CommandRegistry([
            BottomSendViewCommand.Create(() => actualVisible, _ => writes++),
        ]);

        Reply onReply = registry.Dispatch(Request.Create("view.bottom-send", "on"));

        Assert.True(onReply.Success);
        Assert.False(Visible(onReply));
        Assert.Equal(1, writes);

        Reply offReply = registry.Dispatch(Request.Create("view.bottom-send", "off"));

        Assert.True(offReply.Success);
        Assert.False(Visible(offReply));
        Assert.Equal(1, writes);
    }

    private static bool Visible(Reply reply) => reply.Data!.Value.GetProperty("visible").GetBoolean();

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

        public Fixture(bool initialVisible)
        {
            _visible = initialVisible;
            bool sidebarVisible = true;
            Registry = new CommandRegistry([
                ViewCommands.Sidebar(() => sidebarVisible, value => sidebarVisible = value),
                BottomSendViewCommand.Create(
                    () => _visible,
                    value => { _visible = value; _writes++; }),
            ]);
        }

        public CommandRegistry Registry { get; }

        public bool Visible => _visible;

        public int Writes => _writes;
    }
}
