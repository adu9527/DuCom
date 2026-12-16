using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class SerialOperationLedgerTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }
    private const SerialActionKind Action = SerialActionKind.SendHex;
    private const SerialSnapshotPane Pane = SerialSnapshotPane.Right;
    private readonly Guid _session = Guid.NewGuid();
    private SerialOperationLedger.Approval Ticket(SerialOperationLedger ledger, int epoch = 1) =>
        ledger.Approve(Guid.NewGuid(), "COM7", epoch, _session, Pane, Action)!;
    private string Use(SerialOperationLedger ledger, SerialOperationLedger.Approval ticket) =>
        ledger.BeginApproved(ticket, "com7", 1, _session, Pane, Action);

    [Fact]
    public void CapacityNeverDisplacesInFlightOrUnresolved()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SerialOperationLedger(0));
        var ledger = new SerialOperationLedger(2);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.Equal("OK", ledger.Begin(a, "COM7"));
        Assert.Equal("OK", ledger.Begin(b, "COM8"));
        Assert.True(ledger.Finish(a, false));
        Assert.Equal("SESSION_BUSY", ledger.Begin(Guid.NewGuid(), "COM9"));
        Assert.Equal("RESULT_UNKNOWN", ledger.Begin(Guid.NewGuid(), "com7"));
        Assert.Equal("REQUEST_IN_FLIGHT", ledger.Begin(b, "COM8"));
        Assert.True(ledger.Finish(b, true));
        Assert.Equal("OK", ledger.Begin(Guid.NewGuid(), "COM9"));
        Assert.Equal("RESULT_UNKNOWN", ledger.Begin(a, "COM7"));
    }

    [Fact]
    public void ReconciliationNeedsExactIdPortAndManualDecision()
    {
        var ledger = new SerialOperationLedger();
        Guid a = Guid.NewGuid();
        Assert.Equal("OK", ledger.Begin(a, "COM7"));
        Assert.False(ledger.AcknowledgeUnknown(a, "COM7", true));
        Assert.True(ledger.Finish(a, false));
        Assert.False(ledger.AcknowledgeUnknown(Guid.NewGuid(), "COM7", true));
        Assert.False(ledger.AcknowledgeUnknown(a, "COM8", true));
        Assert.False(ledger.AcknowledgeUnknown(a, "COM7", false));
        Assert.Equal("RESULT_UNKNOWN", Use(ledger, Ticket(ledger)));
        var old = Ticket(ledger);
        Assert.True(ledger.AcknowledgeUnknown(a, "com7", true));
        Assert.False(ledger.AcknowledgeUnknown(a, "COM7", true));
        Assert.Equal("DUPLICATE_REQUEST", ledger.Begin(a, "COM7"));
        Assert.Equal("PERMISSION_DENIED", Use(ledger, old));
        Assert.Equal("OK", Use(ledger, Ticket(ledger)));
    }

    [Fact]
    public void RestartRejectsPreviousAuthorityButIsNotPersistentDeduplication()
    {
        var ledger = new SerialOperationLedger();
        var ticket = Ticket(ledger);
        var restarted = new SerialOperationLedger();
        Assert.Equal("PERMISSION_DENIED", Use(restarted, ticket));
        Assert.Equal("OK", Use(ledger, ticket));
        Assert.True(ledger.Finish(ticket.RequestId, false));
        Assert.Equal("OK", restarted.Begin(ticket.RequestId, "COM7"));
    }

    [Fact]
    public void ReplacedDeviceInvalidatesApprovalEvenWhenPortAndSessionMatch()
    {
        var ledger = new SerialOperationLedger();
        var devices = new SerialDeviceEpochs();
        devices.Refresh([("COM7", "A")]);
        var ticket = Ticket(ledger, devices.Read("COM7", "A"));
        devices.Refresh([("COM7", "B")]);
        Assert.Equal("PERMISSION_DENIED", ledger.BeginApproved(ticket, "COM7", devices.Read("COM7", "B"), _session, Pane, Action));
        Assert.Equal("PERMISSION_DENIED", Use(ledger, ticket));
    }

    [Fact]
    public void RevocationExpiryAndSupersessionDenyStaleApproval()
    {
        var clock = new Clock();
        var ledger = new SerialOperationLedger(clock: clock);
        var ticket = Ticket(ledger);
        ledger.Revoke();
        Assert.Equal("PERMISSION_DENIED", Use(ledger, ticket));
        var expired = Ticket(ledger);
        clock.Milliseconds = 6000;
        Assert.Equal("PERMISSION_DENIED", Use(ledger, expired));
        var old = Ticket(ledger);
        var current = Ticket(ledger);
        Assert.Equal("PERMISSION_DENIED", Use(ledger, old));
        Assert.Equal("PERMISSION_DENIED", Use(ledger, current with { RequestId = Guid.NewGuid() }));
        clock.Milliseconds += 5999;
        Assert.Equal("OK", Use(ledger, current));
        Assert.Equal("PERMISSION_DENIED", Use(ledger, current));
    }

    [Fact]
    public void ApprovalDoesNotTransferBetweenTargetsOrActions()
    {
        var ledger = new SerialOperationLedger();
        Assert.Equal("PERMISSION_DENIED", ledger.BeginApproved(Ticket(ledger), "COM8", 1, _session, Pane, Action));
        Assert.Equal("PERMISSION_DENIED", ledger.BeginApproved(Ticket(ledger), "COM7", 1, Guid.NewGuid(), Pane, Action));
        Assert.Equal("PERMISSION_DENIED", ledger.BeginApproved(Ticket(ledger), "COM7", 1, _session, SerialSnapshotPane.Left, Action));
        Assert.Equal("PERMISSION_DENIED", ledger.BeginApproved(Ticket(ledger), "COM7", 1, _session, Pane, SerialActionKind.Close));
    }

    [Fact]
    public async Task ConcurrentUseAndResolutionHaveSingleWinners()
    {
        var ledger = new SerialOperationLedger();
        var ticket = Ticket(ledger);
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => Use(ledger, ticket))));
        Assert.Single(results, code => code == "OK");
        Assert.Equal(31, results.Count(code => code == "PERMISSION_DENIED"));
        Assert.True(ledger.Finish(ticket.RequestId, false));
        var reconciled = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => ledger.AcknowledgeUnknown(ticket.RequestId, "COM7", true))));
        Assert.Single(reconciled, won => won);
    }
}
