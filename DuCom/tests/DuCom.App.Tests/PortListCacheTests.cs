using System.IO;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class PortListCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ducom-port-cache-{Guid.NewGuid():N}");

    [Fact]
    public void CachedSnapshotRoundTripsWithDetails()
    {
        string path = CachePath();
        PortListCache cache = new(path);
        PortDiscoverySnapshot snapshot = new(
            ["COM7", "COM9"],
            new Dictionary<string, DiscoveredPort>(StringComparer.OrdinalIgnoreCase)
            {
                ["COM7"] = new DiscoveredPort("COM7", DiscoveredPortType.UsbSerial, "USB-SERIAL CH340", "USB-SERIAL CH340",
                    "wch.cn", "1A86:7523", "SN-7", @"USB\VID_1A86&PID_7523\5&1", "Port_#0001.Hub_#0003"),
                ["COM9"] = new DiscoveredPort("COM9", DiscoveredPortType.Virtual, "com0com", "com0com",
                    "com0com", string.Empty, string.Empty, @"ROOT\COM0COM\0000", string.Empty),
            });

        cache.Save(snapshot);
        Assert.True(new PortListCache(path).TryLoad(out PortDiscoverySnapshot restored));

        Assert.Equal(["COM7", "COM9"], restored.Names);
        Assert.Equal(DiscoveredPortType.UsbSerial, restored.Details["COM7"].Type);
        Assert.Equal("USB-SERIAL CH340", restored.Details["COM7"].Description);
        Assert.Equal(@"USB\VID_1A86&PID_7523\5&1", restored.Details["COM7"].DeviceInstanceId);
        Assert.Equal(DiscoveredPortType.Virtual, restored.Details["COM9"].Type);
    }

    [Fact]
    public void MissingOrUnreadableCacheFallsBackToLiveDiscovery()
    {
        Assert.False(new PortListCache(CachePath()).TryLoad(out _));

        string corrupt = CachePath();
        Directory.CreateDirectory(Path.GetDirectoryName(corrupt)!);
        File.WriteAllText(corrupt, "{ not json");
        Assert.False(new PortListCache(corrupt).TryLoad(out _));
    }

    [Fact]
    public void EmptySnapshotIsNotCachedAsAUsableList()
    {
        string path = CachePath();
        PortListCache cache = new(path);
        cache.Save(new PortDiscoverySnapshot([], new Dictionary<string, DiscoveredPort>(StringComparer.OrdinalIgnoreCase)));

        Assert.True(File.Exists(path));
        Assert.False(new PortListCache(path).TryLoad(out _));
    }

    private string CachePath()
    {
        Directory.CreateDirectory(_directory);
        return Path.Combine(_directory, "port-list-cache.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
