using System.Text.Json;
using DuCom.Automation;
using Xunit;

namespace DuCom.App.Tests;

public sealed class FullControlJobTests
{
    [Fact]
    public void ControlStartupOptionsRequireExplicitFlags()
    {
        Assert.Equal(new ControlStartupOptions(false, false, false),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments([])));
        Assert.Equal(new ControlStartupOptions(false, false, false),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments(["--enable-write"])));
        Assert.Equal(new ControlStartupOptions(true, false, false),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments(["--enable-control"])));
        Assert.Equal(new ControlStartupOptions(true, true, false),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments(["--enable-control", "--allow-serial-read"])));
        Assert.Equal(new ControlStartupOptions(true, false, true),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments(["--enable-control", "--enable-write"])));
        Assert.Equal(new ControlStartupOptions(true, true, true),
            StartupOptions.ResolveControlOptions(StartupOptions.ParseArguments(
                ["--enable-control", "--allow-serial-read", "--enable-write"])));
    }

    [Fact]
    public async Task WriteCommandsAreHiddenAndDeniedUntilHostEnablesWrites()
    {
        int calls = 0;
        var locked = new CommandRegistry([
            new CommandSpec("demo.write", "demo write", request => Reply.Ok(request, ++calls), CommandAccess.Write),
            new CommandSpec("demo.read", "demo read", request => Reply.Ok(request, "read"), CommandAccess.ReadOnly),
        ]);

        Reply list = await locked.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);
        string[] ids = [.. list.Data!.Value.EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
        Assert.Equal(["commands.list", "demo.read"], ids);
        Request write = Request.Create("demo.write");
        Assert.Equal("PERMISSION_DENIED", (await locked.DispatchRemoteAsync(write, default)).Code);
        Assert.Equal(0, calls);
        Assert.True(locked.Dispatch(write).Success);
        Assert.Equal(1, calls);

        var enabled = new CommandRegistry([
            new CommandSpec("demo.write", "demo write", request => Reply.Ok(request, ++calls), CommandAccess.Write),
        ], allowWrites: true);
        Reply enabledList = await enabled.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);
        JsonElement item = Assert.Single(enabledList.Data!.Value.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == "demo.write");
        Assert.Equal("Write", item.GetProperty("access").GetString());
        Assert.True((await enabled.DispatchRemoteAsync(write, default)).Success);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AsyncWriteCommandRequiresWritePermissionAndHonorsCancellation()
    {
        int started = 0;
        var gate = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncCommand command = new("demo.async", "demo async", CommandAccess.Write, (request, _) =>
        {
            Interlocked.Increment(ref started);
            return gate.Task;
        });
        var locked = new CommandRegistry(Array.Empty<CommandSpec>(), asyncCommands: [command]);
        Request request = Request.Create("demo.async");
        Assert.Equal("PERMISSION_DENIED", (await locked.DispatchRemoteAsync(request, default)).Code);
        Assert.Equal(0, started);

        var enabled = new CommandRegistry(Array.Empty<CommandSpec>(), asyncCommands: [command], allowWrites: true);
        Assert.Equal("ASYNC_REQUIRED", enabled.Dispatch(request).Code);
        using var stop = new CancellationTokenSource();
        Task<Reply> pending = enabled.DispatchRemoteAsync(request, stop.Token);
        await stop.CancelAsync();
        Assert.Equal("CANCELLED", (await pending.WaitAsync(TimeSpan.FromSeconds(2))).Code);
        gate.SetResult(Reply.Ok(request, new { ignored = true }));
        Assert.Equal(1, started);
        Reply details = await enabled.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);
        JsonElement row = Assert.Single(details.Data!.Value.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == "demo.async");
        Assert.Equal("Write", row.GetProperty("access").GetString());
        Assert.True(row.GetProperty("isAsync").GetBoolean());
    }

    [Fact]
    public async Task JobCompletesWithStructuredResultAndStableTerminalState()
    {
        var jobs = new JobManager();
        JobSnapshot? started = jobs.Start("demo.read", async token =>
        {
            await Task.Yield();
            return JobResult.Success(new { answer = 42 });
        }, mutating: false);
        Assert.NotNull(started);
        Assert.False(started!.IsTerminal);

        JobSnapshot? completed = await jobs.WaitAsync(started.Id).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(completed);
        Assert.Equal(JobStates.Succeeded, completed!.State);
        Assert.Equal("OK", completed.Code);
        Assert.True(completed.IsTerminal);
        Assert.False(completed.Mutating);
        Assert.Equal(42, completed.Result!.Value.GetProperty("answer").GetInt32());
        Assert.NotNull(completed.CompletedAtUtc);
    }

    [Fact]
    public async Task JobFailureAndMutatingExceptionMapToStableStates()
    {
        var jobs = new JobManager();
        JobSnapshot? failedStart = jobs.Start("demo.fail", _ => Task.FromResult(JobResult.Failure("DEMO_REJECTED", "safe")));
        JobSnapshot failed = (await jobs.WaitAsync(failedStart!.Id).WaitAsync(TimeSpan.FromSeconds(5)))!;
        Assert.Equal(JobStates.Failed, failed.State);
        Assert.Equal("DEMO_REJECTED", failed.Code);
        Assert.Equal("safe", failed.Message);

        JobSnapshot? readStart = jobs.Start("demo.read-ex", _ => Task.FromException<JobResult>(new InvalidOperationException("secret")));
        JobSnapshot readException = (await jobs.WaitAsync(readStart!.Id).WaitAsync(TimeSpan.FromSeconds(5)))!;
        Assert.Equal(JobStates.Failed, readException.State);
        Assert.Equal("COMMAND_FAILED", readException.Code);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(readException, JsonSerializerOptions.Web), StringComparison.Ordinal);

        JobSnapshot? writeStart = jobs.Start("demo.write-ex", _ => Task.FromException<JobResult>(new InvalidOperationException("secret")), mutating: true);
        JobSnapshot writeException = (await jobs.WaitAsync(writeStart!.Id).WaitAsync(TimeSpan.FromSeconds(5)))!;
        Assert.Equal(JobStates.OutcomeUnknown, writeException.State);
        Assert.Equal("RESULT_UNKNOWN", writeException.Code);
        Assert.True(writeException.Mutating);
    }

    [Fact]
    public async Task CancellationIsARequestAndMissingWorkerCompletesCancelled()
    {
        var jobs = new JobManager();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JobSnapshot? job = jobs.Start("demo.wait", async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JobResult.Success();
        });
        Assert.NotNull(job);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        JobSnapshot? requested = jobs.Cancel(job!.Id);
        Assert.NotNull(requested);
        Assert.Equal(JobStates.Cancelling, requested!.State);
        JobSnapshot? completed = await jobs.WaitAsync(job.Id).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobStates.Cancelled, completed!.State);
        Assert.Equal("CANCELLED", completed.Code);
        Assert.True(completed.IsTerminal);
        Assert.Equal(JobStates.Cancelled, jobs.Cancel(job.Id)!.State);
    }

    [Fact]
    public async Task TimeoutNeverReportsSuccessForMutatingWork()
    {
        var jobs = new JobManager();
        JobSnapshot? write = jobs.Start("demo.write-timeout", async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JobResult.Success();
        }, mutating: true, timeout: TimeSpan.FromMilliseconds(50));
        JobSnapshot writeResult = (await jobs.WaitAsync(write!.Id).WaitAsync(TimeSpan.FromSeconds(5)))!;
        Assert.Equal(JobStates.OutcomeUnknown, writeResult.State);
        Assert.Equal("RESULT_UNKNOWN", writeResult.Code);

        JobSnapshot? read = jobs.Start("demo.read-timeout", async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JobResult.Success();
        }, mutating: false, timeout: TimeSpan.FromMilliseconds(50));
        JobSnapshot readResult = (await jobs.WaitAsync(read!.Id).WaitAsync(TimeSpan.FromSeconds(5)))!;
        Assert.Equal(JobStates.TimedOut, readResult.State);
        Assert.Equal("OPERATION_TIMEOUT", readResult.Code);
    }

    [Fact]
    public async Task JobTableEvictsOnlyTerminalEntriesAndRejectsWhenFull()
    {
        var jobs = new JobManager(capacity: 2);
        JobSnapshot first = await CompleteAsync(jobs, "demo.first");
        JobSnapshot second = await CompleteAsync(jobs, "demo.second");
        JobSnapshot third = await CompleteAsync(jobs, "demo.third");
        Assert.Null(jobs.Read(first.Id));
        Assert.NotNull(jobs.Read(second.Id));
        Assert.NotNull(jobs.Read(third.Id));

        var gate = new TaskCompletionSource<JobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new JobManager(capacity: 1);
        JobSnapshot? running = active.Start("demo.active", _ => gate.Task);
        Assert.NotNull(running);
        Assert.Null(active.Start("demo.second", _ => Task.FromResult(JobResult.Success())));
        active.Cancel(running!.Id);
        gate.SetResult(JobResult.Cancelled());
        await active.WaitAsync(running.Id).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task JobCommandsRespectPermissionsAndValidateIds()
    {
        var jobs = new JobManager();
        var locked = new CommandRegistry(JobCommands.Create(jobs));
        Assert.Contains("job.list", locked.Dispatch(Request.Create("commands.list")).Data!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("PERMISSION_DENIED", (await locked.DispatchRemoteAsync(Request.Create("job.cancel", new string('a', 32)), default)).Code);

        var enabled = new CommandRegistry(JobCommands.Create(jobs), allowWrites: true);
        Assert.Equal("INVALID_ARGUMENT", (await enabled.DispatchRemoteAsync(Request.Create("job.status", "bad"), default)).Code);
        Assert.Equal("JOB_NOT_FOUND", (await enabled.DispatchRemoteAsync(Request.Create("job.status", new string('a', 32)), default)).Code);
        JobSnapshot first = await CompleteAsync(jobs, "demo.command");
        Reply status = await enabled.DispatchRemoteAsync(Request.Create("job.status", first.Id), default);
        Assert.True(status.Success);
        Assert.Equal(JobStates.Succeeded, status.Data!.Value.GetProperty("state").GetString());
        Reply list = await enabled.DispatchRemoteAsync(Request.Create("job.list"), default);
        Assert.Equal(1, list.Data!.Value.GetProperty("jobs").GetArrayLength());
    }

    private static async Task<JobSnapshot> CompleteAsync(JobManager jobs, string kind)
    {
        JobSnapshot? started = jobs.Start(kind, _ => Task.FromResult(JobResult.Success(new { kind })));
        Assert.NotNull(started);
        JobSnapshot? completed = await jobs.WaitAsync(started!.Id).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(completed);
        return completed!;
    }
}
