using System.Diagnostics;
using System.Globalization;
using DuCom.Core.Diagnostics;
using DuCom.PluginHost.Core;

namespace DuCom.Services;

internal sealed class ResourceUsageLogger : IAsyncDisposable
{
    private readonly Func<(long TxBytes, long RxBytes)> _sampleTraffic;
    private readonly Func<PrivateWorkingSetMonitor.Snapshot> _sampleMemory;
    private readonly DiagnosticFileLog _log;
    private readonly PeriodicBackgroundWorker _worker;
    private long _lastTimestamp;
    private long _lastTxBytes;
    private long _lastRxBytes;

    internal ResourceUsageLogger(Func<(long TxBytes, long RxBytes)> sampleTraffic,
        Func<PrivateWorkingSetMonitor.Snapshot> sampleMemory, DiagnosticFileLog log, TimeSpan? interval = null)
    {
        _sampleTraffic = sampleTraffic;
        _sampleMemory = sampleMemory;
        _log = log;
        _lastTimestamp = Stopwatch.GetTimestamp();
        (_lastTxBytes, _lastRxBytes) = _sampleTraffic();
        _worker = new PeriodicBackgroundWorker("resource-usage", interval ?? TimeSpan.FromSeconds(1), SampleAsync,
            (name, exception) => _log.Warning($"Background service '{name}' failed.", exception));
    }

    internal void Start() => _worker.Start();

    private Task SampleAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_log.IsAvailable) return Task.CompletedTask;

        PrivateWorkingSetMonitor.Snapshot memory = _sampleMemory();
        long timestamp = Stopwatch.GetTimestamp();
        (long txBytes, long rxBytes) = _sampleTraffic();
        double elapsedMs = Stopwatch.GetElapsedTime(_lastTimestamp, timestamp).TotalMilliseconds;
        _log.Information(string.Create(CultureInfo.InvariantCulture,
            $"Resource usage. IntervalMs={elapsedMs:F1}; HostPrivateWorkingSetBytes={FormatBytes(memory.HostBytes)}; PluginPrivateWorkingSetBytes={FormatBytes(memory.PluginBytes)}; TotalPrivateWorkingSetBytes={FormatBytes(memory.TotalBytes)}; ManagedHeapBytes={GC.GetTotalMemory(forceFullCollection: false)}; TxBytes={txBytes - _lastTxBytes}; RxBytes={rxBytes - _lastRxBytes}; TxTotalBytes={txBytes}; RxTotalBytes={rxBytes}"));
        _lastTimestamp = timestamp;
        _lastTxBytes = txBytes;
        _lastRxBytes = rxBytes;
        return Task.CompletedTask;
    }

    private static string FormatBytes(ulong? bytes) => bytes?.ToString(CultureInfo.InvariantCulture) ?? "NA";

    public ValueTask DisposeAsync() => _worker.DisposeAsync();
}
