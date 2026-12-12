using System.IO;
using DuCom.Core.Diagnostics;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class ResourceUsageLoggerTests
{
    [Fact]
    public async Task LogsIdleAndActiveIntervalsAndKeepsUnknownMemoryDistinctFromZero()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ducom-resource-test-");
        try
        {
            using DiagnosticFileLog log = new(directory.FullName);
            TaskCompletionSource sampledTwice = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int samples = 0;
            await using (ResourceUsageLogger usage = new(() => samples < 2 ? (0L, 0L) : (6L, 12L), () =>
            {
                if (Interlocked.Increment(ref samples) == 1) return new(1000, 24);
                sampledTwice.TrySetResult();
                return new(1000, null);
            }, log, TimeSpan.FromMilliseconds(20)))
            {
                usage.Start();
                await sampledTwice.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }

            using FileStream stream = new(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            string[] lines = (await reader.ReadToEndAsync()).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(Volatile.Read(ref samples), lines.Length);
            Assert.Contains("Resource usage. IntervalMs=", lines[0], StringComparison.Ordinal);
            Assert.Contains("HostPrivateWorkingSetBytes=1000; PluginPrivateWorkingSetBytes=24; TotalPrivateWorkingSetBytes=1024", lines[0], StringComparison.Ordinal);
            Assert.Contains("HostPrivateWorkingSetBytes=1000; PluginPrivateWorkingSetBytes=NA; TotalPrivateWorkingSetBytes=NA", lines[1], StringComparison.Ordinal);
            Assert.EndsWith("TxBytes=0; RxBytes=0; TxTotalBytes=0; RxTotalBytes=0", lines[0], StringComparison.Ordinal);
            Assert.EndsWith("TxBytes=6; RxBytes=12; TxTotalBytes=6; RxTotalBytes=12", lines[1], StringComparison.Ordinal);
            Assert.All(lines.Skip(2), line => Assert.EndsWith("TxBytes=0; RxBytes=0; TxTotalBytes=6; RxTotalBytes=12", line, StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
