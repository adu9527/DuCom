using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class SerialSnapshotCommandTests : SerialSnapshotTestBase
{
    private static readonly string[] CommandIds =
        ["commands.list", "serial.list", "serial.status", "session.list", "session.status"];

    private static readonly string[] PortListFields = ["ports"];
    private static readonly string[] SessionListFields = ["sessions"];
    private static readonly string[] PortFields = ["port"];
    private static readonly string[] PortStatusFields = ["port", "sessionCount", "isOpen", "isBusy", "leaseState"];
    private static readonly string[] SessionFields = ["port", "pane", "isOpen", "isBusy"];
    private static readonly string[] NumericPortOrder = ["COM1", "COM2", "COM10"];
    private static readonly string[] UpdatedPortOrder = ["COM2", "COM10"];

    [Fact]
    public async Task ExactIdsUsagesReadOnlyAndNoWriteCommands()
    {
        var provider = new SnapshotProvider(Snapshot());
        CommandRegistry registry = Registry(provider);

        Reply list = await SendAsync(registry, "commands.list");
        Assert.True(list.Success);
        JsonElement items = Data(list);
        Assert.Equal(5, items.GetArrayLength());
        string[] ids = [.. items.EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
        Assert.Equal(CommandIds, ids);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());

        Dictionary<string, string> usages = items.EnumerateArray().ToDictionary(
            item => item.GetProperty("id").GetString()!,
            item => item.GetProperty("usage").GetString()!,
            StringComparer.Ordinal);
        Assert.Equal("serial list", usages["serial.list"]);
        Assert.Equal("serial status COMn", usages["serial.status"]);
        Assert.Equal("session list", usages["session.list"]);
        Assert.Equal("session status COMn [left|right]", usages["session.status"]);

        Reply details = await SendAsync(registry, "commands.list", "--details");
        Assert.True(details.Success);
        foreach (JsonElement item in Data(details).EnumerateArray())
        {
            Assert.Equal(4, item.EnumerateObject().Count());
            Assert.Equal("ReadOnly", item.GetProperty("access").GetString());
            Assert.False(item.GetProperty("isAsync").GetBoolean());
        }

        Assert.Equal(0, provider.Calls);
        foreach (string unsupported in new[] { "serial.open", "serial.close", "serial.write", "session.close", "session.select" })
        {
            AssertError(await SendAsync(registry, unsupported), "UNKNOWN_COMMAND");
        }
    }

    [Fact]
    public async Task EmptySnapshotReturnsEmptyListsAndNotFoundStatuses()
    {
        var provider = new SnapshotProvider(Snapshot());
        CommandRegistry registry = Registry(provider);

        Reply ports = await SendAsync(registry, "serial.list");
        Assert.True(ports.Success);
        Assert.Equal(0, Data(ports).GetProperty("ports").GetArrayLength());
        Assert.Equal(PortListFields, PropertyNames(Data(ports)));

        Reply sessions = await SendAsync(registry, "session.list");
        Assert.True(sessions.Success);
        Assert.Equal(0, Data(sessions).GetProperty("sessions").GetArrayLength());
        Assert.Equal(SessionListFields, PropertyNames(Data(sessions)));

        AssertError(await SendAsync(registry, "serial.status", "COM1"), "PORT_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM1"), "SESSION_NOT_FOUND");
        Assert.Equal(4, provider.Calls);
    }

    [Fact]
    public async Task SerialListFiltersHiddenInvalidAndCaseDuplicatePortsInNumericOrder()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports:
            [
                Port("COM10"),
                Port("COM2"),
                Port("com2"),
                Port("COM1"),
                Port("COM7", visible: false),
                Port("COM03"),
                Port("COM0"),
                Port("COM１"),
                Port(" COM4"),
                Port("COM1234567890"),
            ]));
        CommandRegistry registry = Registry(provider);

        Reply reply = await SendAsync(registry, "serial.list");

        Assert.True(reply.Success);
        JsonElement[] items = [.. Data(reply).GetProperty("ports").EnumerateArray()];
        Assert.Equal(NumericPortOrder, items.Select(item => item.GetProperty("port").GetString()!).ToArray());
        Assert.All(items, item => Assert.Equal(PortFields, PropertyNames(item)));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task SerialStatusReportsAnySessionStateAndExcludesFileSessions()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM3"), Port("COM7", visible: false)],
            sessions:
            [
                Session("COM3", SerialSnapshotPane.Left, isOpen: true),
                Session("COM3", SerialSnapshotPane.Right, isBusy: true),
                Session("COM3", SerialSnapshotPane.Left, isBusy: true, kind: SerialSnapshotSessionKind.File),
            ],
            leases: [("COM3", SerialSnapshotLeaseState.Held)]));
        CommandRegistry registry = Registry(provider);

        Request request = Request.Create("serial.status", "com3");
        Reply reply = await registry.DispatchRemoteAsync(request, CancellationToken.None);

        Assert.True(reply.Success);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(request.Command, reply.Command);
        JsonElement data = Data(reply);
        Assert.Equal(PortStatusFields, PropertyNames(data));
        Assert.Equal("COM3", data.GetProperty("port").GetString());
        Assert.Equal(2, data.GetProperty("sessionCount").GetInt32());
        Assert.True(data.GetProperty("isOpen").GetBoolean());
        Assert.True(data.GetProperty("isBusy").GetBoolean());
        Assert.Equal("held", data.GetProperty("leaseState").GetString());
    }

    [Fact]
    public async Task IdlePortWithNoLeaseFactIsUnknownNotFree()
    {
        var provider = new SnapshotProvider(Snapshot(ports: [Port("COM4")]));
        CommandRegistry registry = Registry(provider);

        Reply reply = await SendAsync(registry, "serial.status", "COM4");

        Assert.True(reply.Success);
        JsonElement data = Data(reply);
        Assert.Equal(0, data.GetProperty("sessionCount").GetInt32());
        Assert.False(data.GetProperty("isOpen").GetBoolean());
        Assert.False(data.GetProperty("isBusy").GetBoolean());
        Assert.Equal("unknown", data.GetProperty("leaseState").GetString());
    }

    [Theory]
    [InlineData(false, false, "free", "free")]
    [InlineData(true, false, "held", "held")]
    [InlineData(false, true, "unknown", "unknown")]
    [InlineData(true, true, "free", "free")]
    public async Task LeaseStateComesOnlyFromInjectedFacts(
        bool isOpen,
        bool isBusy,
        string leaseName,
        string expected)
    {
        SerialSnapshotLeaseState lease = leaseName switch
        {
            "free" => SerialSnapshotLeaseState.Free,
            "held" => SerialSnapshotLeaseState.Held,
            _ => SerialSnapshotLeaseState.Unknown,
        };
        (string Port, SerialSnapshotLeaseState State)[] leases = lease == SerialSnapshotLeaseState.Unknown
            ? []
            : [("com4", lease)];
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM4")],
            sessions: [Session("COM4", isOpen: isOpen, isBusy: isBusy)],
            leases: leases));
        CommandRegistry registry = Registry(provider);

        Reply reply = await SendAsync(registry, "serial.status", "COM4");

        Assert.True(reply.Success);
        Assert.Equal(expected, Data(reply).GetProperty("leaseState").GetString());
        Assert.Equal(isOpen, Data(reply).GetProperty("isOpen").GetBoolean());
        Assert.Equal(isBusy, Data(reply).GetProperty("isBusy").GetBoolean());
    }

    [Fact]
    public async Task ConflictingLeaseFactsAreUnknown()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM5")],
            leases:
            [
                ("COM5", SerialSnapshotLeaseState.Held),
                ("com5", SerialSnapshotLeaseState.Free),
            ]));
        CommandRegistry registry = Registry(provider);

        Reply reply = await SendAsync(registry, "serial.status", "COM5");

        Assert.True(reply.Success);
        Assert.Equal("unknown", Data(reply).GetProperty("leaseState").GetString());
    }

    [Fact]
    public async Task HiddenAndMissingPortsAreIndistinguishable()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM7", visible: false)],
            sessions: [Session("COM7"), Session("COM9")]));
        CommandRegistry registry = Registry(provider);

        AssertError(await SendAsync(registry, "serial.status", "COM7"), "PORT_NOT_FOUND");
        AssertError(await SendAsync(registry, "serial.status", "COM9"), "PORT_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM7"), "SESSION_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM9"), "SESSION_NOT_FOUND");

        Reply ports = await SendAsync(registry, "serial.list");
        Assert.True(ports.Success);
        Assert.Equal(0, Data(ports).GetProperty("ports").GetArrayLength());
        Reply sessions = await SendAsync(registry, "session.list");
        Assert.True(sessions.Success);
        Assert.Equal(0, Data(sessions).GetProperty("sessions").GetArrayLength());
    }

    [Fact]
    public async Task SessionListExcludesFileHiddenAndMissingPortsAndSortsByPortThenPane()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM10"), Port("COM2"), Port("COM5", visible: false)],
            sessions:
            [
                Session("COM10", SerialSnapshotPane.Right, isOpen: true),
                Session("COM10", SerialSnapshotPane.Left, isBusy: true),
                Session("COM2", SerialSnapshotPane.Left, isOpen: true),
                Session("COM5", SerialSnapshotPane.Left),
                Session("COM9", SerialSnapshotPane.Left),
                Session("COM2", SerialSnapshotPane.Right, kind: SerialSnapshotSessionKind.File),
                Session("COM03", SerialSnapshotPane.Left),
            ]));
        CommandRegistry registry = Registry(provider);

        Reply reply = await SendAsync(registry, "session.list");

        Assert.True(reply.Success);
        JsonElement[] items = [.. Data(reply).GetProperty("sessions").EnumerateArray()];
        Assert.Equal(3, items.Length);
        Assert.Equal(SessionFields, PropertyNames(items[0]));
        Assert.Equal("COM2", items[0].GetProperty("port").GetString());
        Assert.Equal("left", items[0].GetProperty("pane").GetString());
        Assert.True(items[0].GetProperty("isOpen").GetBoolean());
        Assert.Equal("COM10", items[1].GetProperty("port").GetString());
        Assert.Equal("left", items[1].GetProperty("pane").GetString());
        Assert.True(items[1].GetProperty("isBusy").GetBoolean());
        Assert.Equal("COM10", items[2].GetProperty("port").GetString());
        Assert.Equal("right", items[2].GetProperty("pane").GetString());
        Assert.True(items[2].GetProperty("isOpen").GetBoolean());
    }

    [Fact]
    public async Task SamePortBothPanesAreIndependentSessions()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM3")],
            sessions:
            [
                Session("COM3", SerialSnapshotPane.Left),
                Session("COM3", SerialSnapshotPane.Right, isOpen: true, isBusy: true),
            ]));
        CommandRegistry registry = Registry(provider);

        Reply left = await SendAsync(registry, "session.status", "COM3", "left");
        Reply right = await SendAsync(registry, "session.status", "COM3", "right");
        Reply either = await SendAsync(registry, "session.status", "COM3");

        Assert.True(left.Success);
        Assert.Equal(SessionFields, PropertyNames(Data(left)));
        Assert.Equal("left", Data(left).GetProperty("pane").GetString());
        Assert.False(Data(left).GetProperty("isOpen").GetBoolean());
        Assert.True(right.Success);
        Assert.Equal(SessionFields, PropertyNames(Data(right)));
        Assert.Equal("right", Data(right).GetProperty("pane").GetString());
        Assert.True(Data(right).GetProperty("isOpen").GetBoolean());
        Assert.True(Data(right).GetProperty("isBusy").GetBoolean());
        AssertError(either, "AMBIGUOUS_SESSION");
    }

    [Fact]
    public async Task SessionStatusNeverFallsBackToAnotherSession()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM2"), Port("COM3"), Port("COM4")],
            sessions: [Session("COM2"), Session("COM4", SerialSnapshotPane.Right)]));
        CommandRegistry registry = Registry(provider);

        AssertError(await SendAsync(registry, "session.status", "COM3"), "SESSION_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM2", "right"), "SESSION_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM4", "left"), "SESSION_NOT_FOUND");

        Reply com4 = await SendAsync(registry, "session.status", "COM4");
        Assert.True(com4.Success);
        Assert.Equal("COM4", Data(com4).GetProperty("port").GetString());
        Assert.Equal("right", Data(com4).GetProperty("pane").GetString());
    }

    [Fact]
    public async Task DuplicateSessionsOnSamePortAndSideAreAmbiguousInsteadOfFirstWins()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM3")],
            sessions:
            [
                Session("COM3", SerialSnapshotPane.Left),
                Session("com3", SerialSnapshotPane.Left, isOpen: true),
            ]));
        CommandRegistry registry = Registry(provider);

        AssertError(await SendAsync(registry, "session.list"), "AMBIGUOUS_SESSION");
        AssertError(await SendAsync(registry, "session.status", "COM3"), "AMBIGUOUS_SESSION");
        AssertError(await SendAsync(registry, "session.status", "COM3", "left"), "AMBIGUOUS_SESSION");
        AssertError(await SendAsync(registry, "session.status", "COM3", "right"), "SESSION_NOT_FOUND");

        Reply status = await SendAsync(registry, "serial.status", "COM3");
        Assert.True(status.Success);
        Assert.Equal(2, Data(status).GetProperty("sessionCount").GetInt32());
        Assert.True(Data(status).GetProperty("isOpen").GetBoolean());
    }

    [Fact]
    public async Task RepeatedCallsReadTheLatestSnapshotExactlyOncePerRequest()
    {
        var provider = new SnapshotProvider(Snapshot(ports: [Port("COM2")]));
        CommandRegistry registry = Registry(provider);

        Reply first = await SendAsync(registry, "serial.list");
        Assert.True(first.Success);
        Assert.Equal(1, Data(first).GetProperty("ports").GetArrayLength());
        Assert.Equal(1, provider.Calls);

        provider.Current = Snapshot(
            ports: [Port("COM2"), Port("Com10")],
            sessions: [Session("COM2", isBusy: true)],
            leases: [("COM2", SerialSnapshotLeaseState.Held)]);
        Reply second = await SendAsync(registry, "serial.list");
        Reply status = await SendAsync(registry, "serial.status", "COM2");

        Assert.True(second.Success);
        Assert.Equal(UpdatedPortOrder,
            Data(second).GetProperty("ports").EnumerateArray().Select(item => item.GetProperty("port").GetString()!).ToArray());
        Assert.True(status.Success);
        Assert.True(Data(status).GetProperty("isBusy").GetBoolean());
        Assert.Equal("held", Data(status).GetProperty("leaseState").GetString());
        Assert.Equal(3, provider.Calls);
    }

    [Fact]
    public async Task EveryValidCommandReadsTheSnapshotExactlyOnce()
    {
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM3")],
            sessions: [Session("COM3")]));
        CommandRegistry registry = Registry(provider);
        (string Command, string[] Arguments)[] requests =
        [
            ("serial.list", []),
            ("serial.status", ["COM3"]),
            ("session.list", []),
            ("session.status", ["COM3"]),
        ];

        foreach ((string command, string[] arguments) in requests)
        {
            int before = provider.Calls;
            Reply reply = await SendAsync(registry, command, arguments);

            Assert.True(reply.Success);
            Assert.Equal(before + 1, provider.Calls);
        }

        Assert.Equal(requests.Length, provider.Calls);
    }

    [Fact]
    public async Task ResponsesDoNotLeakPathsHiddenPortsOrFileSessions()
    {
        const string path = @"C:\Users\Alice\secret-device\log.txt";
        var provider = new SnapshotProvider(Snapshot(
            ports: [Port("COM3"), Port("COM7", visible: false), Port("COM03")],
            sessions:
            [
                Session("COM3", isOpen: true),
                Session("COM7"),
                Session("COM9"),
                Session(path, kind: SerialSnapshotSessionKind.File),
                Session("COM3", kind: SerialSnapshotSessionKind.File),
            ],
            leases: [("COM3", SerialSnapshotLeaseState.Held)]));
        CommandRegistry registry = Registry(provider);

        Reply[] replies =
        [
            await SendAsync(registry, "serial.list"),
            await SendAsync(registry, "serial.status", "COM3"),
            await SendAsync(registry, "session.list"),
            await SendAsync(registry, "session.status", "COM3", "left"),
        ];

        foreach (Reply reply in replies)
        {
            Assert.True(reply.Success);
            string raw = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
            Assert.DoesNotContain("Alice", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", raw, StringComparison.Ordinal);
            Assert.DoesNotContain(@"C:\", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("COM7", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("COM9", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("COM03", raw, StringComparison.Ordinal);
        }
    }

    public static IEnumerable<object[]> InvalidRequests()
    {
        yield return ["serial.list", new[] { "extra" }];
        yield return ["serial.list", new[] { "" }];
        yield return ["serial.status", Array.Empty<string>()];
        yield return ["serial.status", new[] { "COM3", "extra" }];
        yield return ["serial.status", new[] { "COM3", "on" }];
        yield return ["session.list", new[] { "--details" }];
        yield return ["session.status", Array.Empty<string>()];
        yield return ["session.status", new[] { "COM3", "middle" }];
        yield return ["session.status", new[] { "COM3", "LEFT" }];
        yield return ["session.status", new[] { "COM3", "left", "extra" }];
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task InvalidArgumentsAreRejectedBeforeReadingSnapshot(string command, string[] arguments)
    {
        var provider = new SnapshotProvider(Snapshot([Port("COM3")], [Session("COM3")]));
        Request request = Request.Create(command, arguments);

        Reply reply = await SendAsync(Registry(provider), request);

        AssertError(reply, request, "INVALID_ARGUMENT");
        Assert.Equal(0, provider.Calls);
    }

    public static IEnumerable<object[]> InvalidPortNames()
    {
        foreach (string port in new[]
                 {
                     "", "COM", "COM0", "COM00", "COM01", " COM3", "COM3 ", "COM 3",
                     "COM+3", "COM-3", @"COM\3", "/dev/ttyS0", "COM1234567890",
                     "COM１", "COM١", "ＣＯＭ3", "COM3\r\n",
                 })
        {
            yield return [port];
        }
    }

    [Theory]
    [MemberData(nameof(InvalidPortNames))]
    public async Task PortCommandsRejectInvalidPortNamesBeforeReadingSnapshot(string port)
    {
        foreach (string command in new[] { "serial.status", "session.status" })
        {
            var provider = new SnapshotProvider(Snapshot([Port("COM3")], [Session("COM3")]));
            Request request = Request.Create(command, port);

            Reply reply = await SendAsync(Registry(provider), request);

            AssertError(reply, request, "INVALID_ARGUMENT");
            Assert.Equal(0, provider.Calls);
        }
    }

    [Theory]
    [InlineData("com3")]
    [InlineData("COM3")]
    [InlineData("CoM3")]
    public async Task PortNamesAreCaseInsensitiveAndCanonicalized(string requested)
    {
        var provider = new SnapshotProvider(Snapshot([Port("com3")], [Session("cOm3")]));
        CommandRegistry registry = Registry(provider);

        Reply status = await SendAsync(registry, "serial.status", requested);
        Reply session = await SendAsync(registry, "session.status", requested);
        Reply ports = await SendAsync(registry, "serial.list");
        Reply sessions = await SendAsync(registry, "session.list");

        Assert.True(status.Success);
        Assert.Equal("COM3", Data(status).GetProperty("port").GetString());
        Assert.True(session.Success);
        Assert.Equal("COM3", Data(session).GetProperty("port").GetString());
        Assert.Equal("COM3", Data(ports).GetProperty("ports")[0].GetProperty("port").GetString());
        Assert.Equal("COM3", Data(sessions).GetProperty("sessions")[0].GetProperty("port").GetString());
    }

    [Fact]
    public async Task NineDigitPortIsFormatValidButStillNotFoundWithoutSnapshot()
    {
        var provider = new SnapshotProvider(Snapshot());
        CommandRegistry registry = Registry(provider);

        AssertError(await SendAsync(registry, "serial.status", "COM999999999"), "PORT_NOT_FOUND");
        AssertError(await SendAsync(registry, "session.status", "COM999999999"), "SESSION_NOT_FOUND");
    }
}

internal sealed class SnapshotProvider(SerialSnapshot snapshot)
{
    public SerialSnapshot Current { get; set; } = snapshot;

    public Exception? Failure { get; set; }

    public int Calls { get; private set; }

    public SerialSnapshot Get()
    {
        Calls++;
        return Failure is null ? Current : throw Failure;
    }
}

public abstract class SerialSnapshotTestBase
{
    internal static SerialSnapshot Snapshot(
        IReadOnlyList<SerialSnapshotPort>? ports = null,
        IReadOnlyList<SerialSnapshotSession>? sessions = null,
        params (string Port, SerialSnapshotLeaseState State)[] leases) =>
        SerialSnapshotTestSupport.Snapshot(ports, sessions, leases);

    internal static SerialSnapshotPort Port(string name, bool visible = true) =>
        SerialSnapshotTestSupport.Port(name, visible);

    internal static SerialSnapshotSession Session(
        string port,
        SerialSnapshotPane pane = SerialSnapshotPane.Left,
        bool isOpen = false,
        bool isBusy = false,
        SerialSnapshotSessionKind kind = SerialSnapshotSessionKind.Serial) =>
        SerialSnapshotTestSupport.Session(port, pane, isOpen, isBusy, kind);

    internal static CommandRegistry Registry(SnapshotProvider provider) =>
        SerialSnapshotTestSupport.Registry(provider);

    internal static async Task<Reply> SendAsync(CommandRegistry registry, string command, params string[] arguments) =>
        await SerialSnapshotTestSupport.SendAsync(registry, command, arguments);

    internal static async Task<Reply> SendAsync(CommandRegistry registry, Request request) =>
        await SerialSnapshotTestSupport.SendAsync(registry, request);

    internal static JsonElement Data(Reply reply) => SerialSnapshotTestSupport.Data(reply);

    internal static string[] PropertyNames(JsonElement element) => SerialSnapshotTestSupport.PropertyNames(element);

    internal static void AssertError(Reply reply, string code) => SerialSnapshotTestSupport.AssertError(reply, code);

    internal static void AssertError(Reply reply, Request request, string code) =>
        SerialSnapshotTestSupport.AssertError(reply, request, code);
}

internal static class SerialSnapshotTestSupport
{
    internal static SerialSnapshot Snapshot(
        IReadOnlyList<SerialSnapshotPort>? ports = null,
        IReadOnlyList<SerialSnapshotSession>? sessions = null,
        params (string Port, SerialSnapshotLeaseState State)[] leases)
    {
        Dictionary<string, SerialSnapshotLeaseState> states = new(StringComparer.Ordinal);
        foreach ((string port, SerialSnapshotLeaseState state) in leases)
        {
            states[port] = state;
        }

        return new(ports ?? [], sessions ?? [], states);
    }

    internal static SerialSnapshotPort Port(string name, bool visible = true) => new(name, visible);

    internal static SerialSnapshotSession Session(
        string port,
        SerialSnapshotPane pane = SerialSnapshotPane.Left,
        bool isOpen = false,
        bool isBusy = false,
        SerialSnapshotSessionKind kind = SerialSnapshotSessionKind.Serial) =>
        new(port, pane, isOpen, isBusy, kind);

    internal static CommandRegistry Registry(SnapshotProvider provider) =>
        new(SerialSnapshotCommands.Create(provider.Get));

    internal static async Task<Reply> SendAsync(CommandRegistry registry, string command, params string[] arguments) =>
        await SendAsync(registry, Request.Create(command, arguments));

    internal static async Task<Reply> SendAsync(CommandRegistry registry, Request request) =>
        await registry.DispatchRemoteAsync(request, CancellationToken.None);

    internal static JsonElement Data(Reply reply) => reply.Data!.Value;

    internal static string[] PropertyNames(JsonElement element) =>
        [.. element.EnumerateObject().Select(property => property.Name)];

    internal static void AssertError(Reply reply, string code)
    {
        Assert.Equal(code, reply.Code);
        Assert.False(reply.Success);
        Assert.Null(reply.Data);
    }

    internal static void AssertError(Reply reply, Request request, string code)
    {
        AssertError(reply, code);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(request.Command, reply.Command);
    }
}
