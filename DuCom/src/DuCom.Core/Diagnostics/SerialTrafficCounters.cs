namespace DuCom.Core.Diagnostics;

/// <summary>Process-lifetime raw byte totals shared by the application's serial sessions.</summary>
public sealed class SerialTrafficCounters
{
    private long _txBytes;
    private long _rxBytes;

    internal void AddTransmit(int bytes) => Interlocked.Add(ref _txBytes, bytes);

    internal void AddReceive(int bytes) => Interlocked.Add(ref _rxBytes, bytes);

    public (long TxBytes, long RxBytes) Snapshot() => (Interlocked.Read(ref _txBytes), Interlocked.Read(ref _rxBytes));
}
