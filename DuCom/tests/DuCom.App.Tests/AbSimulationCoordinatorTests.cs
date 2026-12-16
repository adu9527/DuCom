using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbSimulationCoordinatorTests
{
    private sealed class FakeClock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }
    private const string Xml = "<CodeBlocks_project_file><Project><Option title='app'/><Build><Target title='Debug'><Option compiler='riscv32-v3'/><Option output='bin/app.bin'/></Target></Build></Project></CodeBlocks_project_file>";
    private static readonly string Digest = new('b', 64);
    private static readonly AbArtifactMetadata Before = new(true, "Debug", 8, new string('a', 64), null);
    private static readonly AbArtifactMetadata After = new(true, "Debug", 8, Digest, null);
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);
    private readonly FakeClock _clock = new();
    private readonly AbSimulationCoordinator _runner;
    public AbSimulationCoordinatorTests() => _runner = new(_clock);
    private AbSimulationKey Start()
    {
        var key = _runner.Schedule(Xml, "Debug", Before, Budget)!.Key;
        Assert.True(_runner.Review(key, true));
        return key;
    }
    private bool Done(AbSimulationKey key) => _runner.Complete(key, 0, After, Digest, 8);

    [Fact]
    public void ExplicitReviewCannotBeBypassed()
    {
        Assert.Null(_runner.Schedule(Xml, "Release", Before, Budget));
        Assert.Null(_runner.Schedule(Xml.Replace("</Target>", "<ExtraCommands><Add after='postbuild.bat'/></ExtraCommands></Target>", StringComparison.Ordinal), "Debug", Before, Budget));
        Assert.Null(_runner.Schedule(Xml, "Debug", Before with { ContentDigest = null }, Budget));
        var s = _runner.Schedule(Xml, "Debug", Before, Budget)!;
        Assert.Equal(AbSimulationPhase.AwaitingReview, s.Phase);
        Assert.False(Done(s.Key));
        Assert.False(_runner.RequestCancellation(s.Key));
        Assert.False(_runner.Review(s.Key with { Target = "Release" }, true));
        Assert.True(_runner.Review(s.Key, false));
        Assert.False(_runner.Review(s.Key, true));
        Assert.Equal(AbSimulationPhase.Rejected, _runner.Read()!.Phase);
    }

    [Fact]
    public void BindsEveryKeyAndRetiresGeneration()
    {
        var k = Start();
        Assert.Null(_runner.Schedule(Xml, "Debug", Before, Budget));
        Assert.False(Done(k with { Id = Guid.NewGuid() }));
        Assert.False(Done(k with { Generation = 2 }));
        Assert.False(Done(k with { Target = "debug" }));
        Assert.False(Done(k with { Output = "other.bin" }));
        Assert.False(_runner.Complete(k, 0, After with { TargetName = "Release" }, Digest, 8));
        Assert.False(_runner.Complete(k, 0, After, "invalid", 8));
        Assert.True(Done(k));
        var r = _runner.Read()!.Result!;
        Assert.True(r.SimulationOnly && r.CanReportBuildSucceededSimulated);
        Assert.False(r.AutomaticRetryPermitted || r.DownloadOutcomeInferred);
        var next = Start();
        Assert.Equal(k.Generation + 1, next.Generation);
        Assert.NotEqual(k.Id, next.Id);
        Assert.False(Done(k));
        Assert.False(_runner.RequestCancellation(k));
        Assert.True(Done(next));
    }

    [Fact]
    public void CancellationRequiresIndependentConfirmation()
    {
        var k = Start();
        Assert.False(_runner.ConfirmCancellation(k));
        Assert.True(_runner.RequestCancellation(k));
        Assert.False(_runner.Read()!.IsTerminal);
        Assert.False(_runner.RequestCancellation(k));
        Assert.True(_runner.ConfirmCancellation(k));
        Assert.False(Done(k));
        Assert.Equal(AbBuildDecisionState.Cancelled, _runner.Read()!.Result!.State);
    }

    [Fact]
    public void CompletionDuringCancellationRemainsUnknown()
    {
        var k = Start();
        Assert.True(_runner.RequestCancellation(k));
        Assert.True(Done(k));
        Assert.False(_runner.ConfirmCancellation(k));
        Assert.Equal(AbBuildDecisionState.Unknown, _runner.Read()!.Result!.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeadlineWinsEvenWithoutPolling(bool cancel)
    {
        var k = Start();
        if (cancel) Assert.True(_runner.RequestCancellation(k));
        _clock.Now = 999;
        Assert.False(_runner.Read()!.IsTerminal);
        _clock.Now = 1000;
        Assert.False(Done(k));
        Assert.False(_runner.ConfirmCancellation(k));
        Assert.Equal(AbBuildDecisionState.TimedOut, _runner.Read()!.Result!.State);
    }

    [Fact]
    public void MissingExitOrStaleOutputNeverSucceeds()
    {
        var k = Start();
        Assert.True(_runner.Complete(k, null, After, Digest, 8));
        Assert.Equal(AbBuildDecisionState.Unknown, _runner.Read()!.Result!.State);
        k = Start();
        Assert.True(_runner.Complete(k, 0, Before, Before.ContentDigest, 8));
        Assert.Equal(AbBuildDecisionState.OnlyStaleArtifact, _runner.Read()!.Result!.State);
    }

    [Fact]
    public async Task ConcurrentConfirmationAndCompletionCommitOnce()
    {
        var k = Start();
        Assert.True(_runner.RequestCancellation(k));
        var results = await Task.WhenAll(Task.Run(() => Done(k)), Task.Run(() => _runner.ConfirmCancellation(k)));
        Assert.Single(results, b => b);
        Assert.True(_runner.Read()!.Result!.State is AbBuildDecisionState.Unknown or AbBuildDecisionState.Cancelled);
    }
}
