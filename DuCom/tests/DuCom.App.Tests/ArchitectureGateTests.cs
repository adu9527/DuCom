using System.IO;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class ArchitectureGateTests
{
    private const string Xml = "<CodeBlocks_project_file><Project><Option title='app'/><Build><Target title='Debug'><Option compiler='riscv32-v3'/><Option output='bin/app.bin'/></Target></Build></Project></CodeBlocks_project_file>";
    private static readonly string Digest = new('a', 64);
    private static AbBuildDecisionRequest Complete() => new(7, 7, "Debug", AbBuildRequestDisposition.ApprovedSimulated,
        AbBuildRunState.Running, AbBuildRunState.Completed, 0, false, false, false,
        new(false, null, null, null, null), new(true, "Debug", 120, Digest, null), Digest, 120);

    [Fact]
    public void OnlyMatchingPlanCanCompleteAndLateEventsCannotFlipIt()
    {
        var plan = new AbBuildPlan(Xml, "Debug", 7);
        Assert.True(plan.AllowsSimulation, plan.Inspection.Code);
        var r = Complete();
        Assert.Null(plan.Observe(Guid.NewGuid(), "bin/app.bin", r));
        Assert.Null(plan.Observe(plan.Id, "bin/app.bin", r with { ResultGeneration = 6 }));
        Assert.Null(plan.Observe(plan.Id, "bin/other.bin", r));
        Assert.Null(plan.Observe(plan.Id, "bin/app.bin", r with { TargetName = "Release" }));
        var result = plan.Observe(plan.Id, "bin/app.bin", r);
        Assert.True(result!.CanReportBuildSucceededSimulated);
        Assert.False(result.DownloadOutcomeInferred);
        Assert.Same(result, plan.Observe(plan.Id, "bin/app.bin", r with { TimedOut = true }));
    }

    [Fact]
    public void TimeoutCannotBecomeSuccess()
    {
        var plan = new AbBuildPlan(Xml, "Debug", 7);
        var timeout = plan.Observe(plan.Id, "bin/app.bin", Complete() with { TimedOut = true });
        Assert.Equal(AbBuildDecisionState.TimedOut, timeout!.State);
        Assert.Same(timeout, plan.Observe(plan.Id, "bin/app.bin", Complete()));
    }

    [Fact]
    public void SizeOnlyIsNotProof()
    {
        var plan = new AbBuildPlan(Xml, "Debug", 7);
        Assert.False(plan.Observe(plan.Id, "bin/app.bin", Complete() with { SimulatedDigest = null })!.CanReportBuildSucceededSimulated);
    }

    [Fact]
    public void HookAndWrongToolchainBlockSimulation()
    {
        Assert.False(new AbBuildPlan(Xml.Replace("</Target>", "<ExtraCommands><Add after='postbuild.bat'/></ExtraCommands></Target>", StringComparison.Ordinal), "Debug", 7).AllowsSimulation);
        Assert.False(new AbBuildPlan(Xml.Replace("riscv32-v3", "gcc", StringComparison.Ordinal), "Debug", 7).AllowsSimulation);
    }

    [Fact]
    public async Task LocalInputIsBoundedAndStrict()
    {
        using var big = new MemoryStream(new byte[262145]);
        await Assert.ThrowsAsync<InvalidDataException>(() => AbBuildPlan.ReadBoundedAsync(big, default));
        using var invalid = new MemoryStream([0xff]);
        await Assert.ThrowsAsync<System.Text.DecoderFallbackException>(() => AbBuildPlan.ReadBoundedAsync(invalid, default));
        using var bom = new MemoryStream([0xef, 0xbb, 0xbf, 65]);
        Assert.Equal("A", await AbBuildPlan.ReadBoundedAsync(bom, default));
    }

    [Fact]
    public void DisappearanceIdentityAndDuplicatesInvalidateDeviceEpoch()
    {
        var epochs = new SerialDeviceEpochs();
        epochs.Refresh([("COM7", "one")]);
        int first = epochs.Read("com7", "one");
        Assert.True(first > 0);
        epochs.Refresh([("com7", "one")]);
        Assert.Equal(first, epochs.Read("COM7", "one"));
        epochs.Refresh([]);
        epochs.Refresh([("COM7", "one")]);
        Assert.True(epochs.Read("COM7", "one") > first);
        epochs.Refresh([("COM7", "two")]);
        Assert.Equal(0, epochs.Read("COM7", "one"));
        epochs.Refresh([("COM7", "two"), ("com7", "two")]);
        Assert.Equal(0, epochs.Read("COM7", "two"));
    }

    [Fact]
    public void UnknownResultsCannotBeEvictedOrRetried()
    {
        var ledger = new SerialOperationLedger(2);
        var id = Guid.NewGuid();
        Assert.Equal("OK", ledger.Begin(id, "COM7"));
        Assert.Equal("SESSION_BUSY", ledger.Begin(Guid.NewGuid(), "com7"));
        Assert.True(ledger.Finish(id, false));
        Assert.False(ledger.Finish(id, true));
        for (int i = 0; i < 5; i++)
        {
            var other = Guid.NewGuid();
            Assert.Equal("OK", ledger.Begin(other, "COM8"));
            Assert.True(ledger.Finish(other, true));
            Assert.Equal("DUPLICATE_REQUEST", ledger.Begin(other, "COM8"));
        }
        Assert.Equal("RESULT_UNKNOWN", ledger.Begin(id, "COM7"));
    }

    [Fact]
    public async Task ConcurrentRequestsHaveOneWinner()
    {
        var ledger = new SerialOperationLedger();
        var id = Guid.NewGuid();
        var codes = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => ledger.Begin(id, "COM7"))));
        Assert.Single(codes, c => c == "OK");
        Assert.Equal(31, codes.Count(c => c == "REQUEST_IN_FLIGHT"));
    }
}
