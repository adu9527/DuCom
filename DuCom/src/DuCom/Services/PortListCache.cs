using System.IO;
using System.Text.Json;
using DuCom.Core.Persistence;

namespace DuCom.Services;

/// <summary>
/// Remembers the last serial-port snapshot so the port list can render immediately at startup.
/// The first live SetupAPI enumeration replaces it as soon as it completes, but it no longer
/// leaves the left pane empty for the one-to-four seconds a cold enumeration can take.
/// </summary>
internal sealed class PortListCache
{
    private const int CurrentVersion = 1;
    private const int MaximumCachedPorts = 256;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private string? _lastSignature;

    public PortListCache()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DuCom",
            "port-list-cache.json"))
    {
    }

    internal PortListCache(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public bool TryLoad(out PortDiscoverySnapshot snapshot)
    {
        snapshot = null!;
        try
        {
            if (!File.Exists(_filePath))
            {
                return false;
            }

            CachedPortList? cached = JsonSerializer.Deserialize<CachedPortList>(File.ReadAllText(_filePath), JsonOptions);
            if (cached is not { Ports.Count: > 0 })
            {
                return false;
            }

            Dictionary<string, DiscoveredPort> details = new(StringComparer.OrdinalIgnoreCase);
            foreach (CachedPort port in cached.Ports.Take(MaximumCachedPorts))
            {
                if (string.IsNullOrWhiteSpace(port.PortName) || !Com0ComService.IsValidPortName(port.PortName))
                {
                    continue;
                }

                details[port.PortName] = new DiscoveredPort(
                    port.PortName,
                    port.Type,
                    port.Description,
                    port.DeviceName,
                    port.Manufacturer,
                    port.VidPid,
                    port.SerialNumber,
                    port.DeviceInstanceId,
                    port.LocationInfo);
            }

            if (details.Count == 0)
            {
                return false;
            }

            snapshot = new PortDiscoverySnapshot(
                [.. details.Keys.Order(StringComparer.OrdinalIgnoreCase)],
                details);
            _lastSignature = Signature(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Program.DiagnosticLog?.Warning($"Cached serial-port list could not be read from {_filePath}.", exception);
            return false;
        }
    }

    public void Save(PortDiscoverySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string signature = Signature(snapshot);
        if (string.Equals(_lastSignature, signature, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            CachedPortList cached = new(CurrentVersion, [.. snapshot.Names.Take(MaximumCachedPorts).Select(name =>
                snapshot.Details.TryGetValue(name, out DiscoveredPort? detail)
                    ? new CachedPort(name, detail.Type, detail.Description, detail.DeviceName, detail.Manufacturer,
                        detail.VidPid, detail.SerialNumber, detail.DeviceInstanceId, detail.LocationInfo)
                    : new CachedPort(name, DiscoveredPortType.Unknown, string.Empty, name, string.Empty, string.Empty,
                        string.Empty, string.Empty, string.Empty))]);
            AtomicFileStore.WriteAllText(_filePath, JsonSerializer.Serialize(cached, JsonOptions));
            _lastSignature = signature;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Program.DiagnosticLog?.Warning($"Cached serial-port list could not be written to {_filePath}.", exception);
        }
    }

    private static string Signature(PortDiscoverySnapshot snapshot) => string.Join(
        '|',
        snapshot.Names.Select(name => snapshot.Details.TryGetValue(name, out DiscoveredPort? detail)
            ? $"{name}:{detail.Type}:{detail.Description}:{detail.DeviceInstanceId}:{detail.LocationInfo}"
            : $"{name}:missing"));

    private sealed record CachedPortList(int Version, List<CachedPort> Ports);

    private sealed record CachedPort(
        string PortName,
        DiscoveredPortType Type,
        string Description,
        string DeviceName,
        string Manufacturer,
        string VidPid,
        string SerialNumber,
        string DeviceInstanceId,
        string LocationInfo);
}
