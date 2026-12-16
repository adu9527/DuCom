namespace DuCom.Services;

// Cooperative checkpoints only. Never suspend the vendor writer or leave a frozen process behind.
internal sealed class AbBuildGate
{
    private TaskCompletionSource? _resume;
    internal bool Paused => Volatile.Read(ref _resume) != null;
    internal void Pause() => Interlocked.CompareExchange(ref _resume,new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),null);
    internal void Resume() => Interlocked.Exchange(ref _resume,null)?.TrySetResult();
    internal void Wait(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (Volatile.Read(ref _resume) is { } next) next.Task.Wait(token);
    }
    internal async Task WaitAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (Volatile.Read(ref _resume) is { } next) await next.Task.WaitAsync(token).ConfigureAwait(false);
    }
}
