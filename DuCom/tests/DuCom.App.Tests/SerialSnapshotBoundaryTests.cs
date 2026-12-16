using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace DuCom.App.Tests;

public sealed class SerialSnapshotBoundaryTests(ITestOutputHelper output) : SerialSnapshotTestBase
{
    public static IEnumerable<object[]> ValidRequests()
    {
        yield return ["serial.list", Array.Empty<string>()];
        yield return ["serial.status", new[] { "COM3" }];
        yield return ["session.list", Array.Empty<string>()];
        yield return ["session.status", new[] { "COM3" }];
        yield return ["session.status", new[] { "COM3", "left" }];
    }

    [Theory]
    [MemberData(nameof(ValidRequests))]
    public async Task PreCancelledRequestReturnsCancelledWithoutReadingSnapshot(string command, string[] arguments)
    {
        var provider = new SnapshotProvider(Snapshot([Port("COM3")], [Session("COM3")]));
        Request request = Request.Create(command, arguments);
        using CancellationTokenSource stop = new();
        stop.Cancel();

        Reply reply = await Registry(provider).DispatchRemoteAsync(request, stop.Token);

        AssertError(reply, request, "CANCELLED");
        Assert.Equal(0, provider.Calls);
    }

    [Theory]
    [MemberData(nameof(ValidRequests))]
    public async Task ProviderFailureReturnsCommandFailedWithoutDetails(string command, string[] arguments)
    {
        const string secret = "device-instance-id=USB\\VID_1234&PID_5678";
        var provider = new SnapshotProvider(Snapshot([Port("COM3")], [Session("COM3")]))
        {
            Failure = new InvalidOperationException(secret),
        };
        Request request = Request.Create(command, arguments);

        Reply reply = await Registry(provider).DispatchRemoteAsync(request, CancellationToken.None);

        AssertError(reply, request, "COMMAND_FAILED");
        Assert.Equal(1, provider.Calls);
        string serialized = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
        Assert.DoesNotContain(secret, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("USB\\", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoHundredFiftySixPortAndSessionRecordsAreAccepted()
    {
        SerialSnapshotPort[] ports = [.. Enumerable.Range(0, 256).Select(index => Port($"COM{100000000 + index}"))];
        SerialSnapshotSession[] sessions =
        [
            .. Enumerable.Range(0, 128).SelectMany(index => new[]
            {
                Session($"COM{100000000 + index}", SerialSnapshotPane.Left),
                Session($"COM{100000000 + index}", SerialSnapshotPane.Right),
            }),
        ];
        var provider = new SnapshotProvider(Snapshot(ports, sessions));
        CommandRegistry registry = Registry(provider);

        Reply portsReply = await SendAsync(registry, "serial.list");
        Reply sessionsReply = await SendAsync(registry, "session.list");
        Reply portStatus = await SendAsync(registry, "serial.status", "COM100000000");
        Reply sessionStatus = await SendAsync(registry, "session.status", "COM100000000", "left");

        Assert.True(portsReply.Success);
        Assert.Equal(256, Data(portsReply).GetProperty("ports").GetArrayLength());
        Assert.True(sessionsReply.Success);
        Assert.Equal(256, Data(sessionsReply).GetProperty("sessions").GetArrayLength());
        Assert.True(portStatus.Success);
        Assert.Equal(2, Data(portStatus).GetProperty("sessionCount").GetInt32());
        Assert.True(sessionStatus.Success);
        Assert.Equal(4, provider.Calls);
    }

    [Theory]
    [MemberData(nameof(ValidRequests))]
    public async Task TwoHundredFiftySevenPortRecordsRejectEveryCommand(string command, string[] arguments)
    {
        SerialSnapshotPort[] ports =
        [
            Port("COM3"),
            .. Enumerable.Range(0, 256).Select(index => Port($"COM{100000000 + index}")),
        ];
        var provider = new SnapshotProvider(Snapshot(ports, [Session("COM3")]));
        Request request = Request.Create(command, arguments);

        Reply reply = await Registry(provider).DispatchRemoteAsync(request, CancellationToken.None);

        AssertError(reply, request, "SNAPSHOT_TOO_LARGE");
        Assert.Equal(1, provider.Calls);
    }

    [Theory]
    [MemberData(nameof(ValidRequests))]
    public async Task TwoHundredFiftySevenSessionRecordsRejectEveryCommand(string command, string[] arguments)
    {
        SerialSnapshotSession[] sessions =
        [
            Session("COM3"),
            .. Enumerable.Range(0, 256).Select(index => Session($@"C:\Users\Alice\log-{index}.txt", kind: SerialSnapshotSessionKind.File)),
        ];
        var provider = new SnapshotProvider(Snapshot([Port("COM3")], sessions));
        Request request = Request.Create(command, arguments);

        Reply reply = await Registry(provider).DispatchRemoteAsync(request, CancellationToken.None);

        AssertError(reply, request, "SNAPSHOT_TOO_LARGE");
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task HiddenPortsAndFileSessionsStillCountTowardTheRawLimit()
    {
        SerialSnapshotPort[] hiddenPorts = [.. Enumerable.Range(0, 256).Select(index => Port($"COM{100000000 + index}", visible: false))];
        var provider = new SnapshotProvider(Snapshot(hiddenPorts));
        CommandRegistry registry = Registry(provider);

        Reply accepted = await SendAsync(registry, "serial.list");
        Assert.True(accepted.Success);
        Assert.Equal(0, Data(accepted).GetProperty("ports").GetArrayLength());

        provider.Current = Snapshot([.. hiddenPorts, Port("COM999999999", visible: false)]);
        AssertError(await SendAsync(registry, "serial.list"), "SNAPSHOT_TOO_LARGE");

        SerialSnapshotSession[] fileSessions = [.. Enumerable.Range(0, 256).Select(index => Session($@"C:\Users\Alice\log-{index}.txt", kind: SerialSnapshotSessionKind.File))];
        provider.Current = Snapshot([Port("COM3")], fileSessions);
        Reply noSessions = await SendAsync(registry, "session.list");
        Assert.True(noSessions.Success);
        Assert.Equal(0, Data(noSessions).GetProperty("sessions").GetArrayLength());

        provider.Current = Snapshot([Port("COM3")], [.. fileSessions, Session(@"C:\Users\Alice\extra.txt", kind: SerialSnapshotSessionKind.File)]);
        AssertError(await SendAsync(registry, "session.list"), "SNAPSHOT_TOO_LARGE");
    }

    [Fact]
    public async Task MaximumLegalSuccessResponsesFitTheTransportLimit()
    {
        SerialSnapshotPort[] singlePorts = [.. Enumerable.Range(0, 256).Select(index => Port($"COM{100000000 + index}"))];
        var provider = new SnapshotProvider(Snapshot(singlePorts));
        Reply portList = await SendAsync(Registry(provider), "serial.list");
        int portListBytes = JsonSerializer.SerializeToUtf8Bytes(portList, JsonSerializerOptions.Web).Length;

        SerialSnapshotPort[] splitPorts = [.. Enumerable.Range(0, 128).Select(index => Port($"COM{100000000 + index}"))];
        SerialSnapshotSession[] splitSessions =
        [
            .. Enumerable.Range(0, 128).SelectMany(index => new[]
            {
                Session($"COM{100000000 + index}", SerialSnapshotPane.Left, isOpen: true, isBusy: true),
                Session($"COM{100000000 + index}", SerialSnapshotPane.Right, isOpen: true, isBusy: true),
            }),
        ];
        provider.Current = Snapshot(splitPorts, splitSessions);
        Reply sessionList = await SendAsync(Registry(provider), "session.list");
        int sessionListBytes = JsonSerializer.SerializeToUtf8Bytes(sessionList, JsonSerializerOptions.Web).Length;

        // right and false have the longest wire representations; all 256 ports can share that pane.
        provider.Current = Snapshot(singlePorts, [.. singlePorts.Select(p => Session(p.Name, SerialSnapshotPane.Right, isOpen: false, isBusy: false))]);
        Reply longest = await SendAsync(Registry(provider), "session.list");
        Assert.True(longest.Success);
        Assert.Equal(256, Data(longest).GetProperty("sessions").GetArrayLength());
        int maximum = Math.Max(portListBytes, JsonSerializer.SerializeToUtf8Bytes(longest, JsonSerializerOptions.Web).Length);
        Assert.True(maximum > sessionListBytes);
        output.WriteLine($"serial.list UTF-8 bytes={portListBytes}; session.list UTF-8 bytes={sessionListBytes}; maximum={maximum}; limit=65536");
        Assert.True(portList.Success);
        Assert.True(sessionList.Success);
        Assert.InRange(maximum, 1, 65536);
    }
}
