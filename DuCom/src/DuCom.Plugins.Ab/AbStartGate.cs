namespace DuCom.Services;

// Only a pending probe can be withdrawn. Once committed, never send a second request.
internal sealed class AbStartGate
{
    private int _state;
    internal bool Pending => Volatile.Read(ref _state) == 0;
    internal bool TryCommit() => Interlocked.CompareExchange(ref _state,1,0) == 0;
    internal bool Withdraw() => Interlocked.CompareExchange(ref _state,2,0) == 0;
    internal bool Committed => Volatile.Read(ref _state) == 1;
    internal static string? Timeout(bool probing, bool committed, TimeSpan elapsed) =>
        probing && !committed && elapsed >= TimeSpan.FromSeconds(8) ? "PROBE_TIMEOUT" :
        elapsed >= TimeSpan.FromSeconds(25) ? "NO_DOWNLOAD_LOG" : null;
}
