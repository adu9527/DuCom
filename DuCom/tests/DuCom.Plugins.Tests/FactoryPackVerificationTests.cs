using System.Text;
using DuCom.PluginHost;
using DuCom.PluginHost.Core;
using Xunit;

namespace DuCom.Plugins.Tests;

/// <summary>
/// The embedded factory pack is only re-extracted and re-hashed when something observable
/// changed. These tests pin that behavior so startup cannot silently go back to copying tens
/// of megabytes on every launch, and that a modified install is still repaired.
/// </summary>
public sealed class FactoryPackVerificationTests : IDisposable
{
    // First-install opt-in plugin: initialization never tries to launch a worker here.
    private const string Id = "com.ducom.audio";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ducom-factory-verify-{Guid.NewGuid():N}");

    private PluginSystemService Create(List<string>? logs = null)
    {
        Directory.CreateDirectory(_root);
        string host = Path.Combine(_root, "fixture-host.exe");
        if (!File.Exists(host))
        {
            File.WriteAllText(host, "Not executable: these tests must never launch a worker.");
        }

        PluginSystemService service = new(
            new PluginHostPaths(_root),
            new FakeEnvironment(),
            host,
            new BudgetGovernorConfig { TotalBudgetBytes = 8_000_000_000, WarningThresholdBytes = 7_000_000_000 },
            isOfficialNamespace: _ => true);
        if (logs is not null)
        {
            service.ProgramLog += logs.Add;
        }

        return service;
    }

    private static FactoryPackDefinition Pack(string version, string assemblyBody) => new()
    {
        PluginId = Id,
        Version = version,
        Files =
        [
            new FactoryPackFile("plugin.manifest.json", () => Encoding.UTF8.GetBytes($$"""
                {
                  "manifestVersion": 1, "id": "{{Id}}", "name": "Verification",
                  "version": "{{version}}", "protocolVersion": "1.0", "minHostVersion": "0.0.1",
                  "entryAssembly": "Test.dll", "entryType": "Test.Plugin",
                  "runtime": { "framework": "net10.0", "rid": "win-x64" },
                  "capabilities": ["menu"], "permissions": []
                }
                """)),
            new FactoryPackFile("Test.dll", () => Encoding.UTF8.GetBytes(assemblyBody)),
        ],
    };

    private string InstalledAssembly => Path.Combine(_root, "Installed", Id, "1.0.0", "Test.dll");

    [Fact]
    public async Task StartupSkipsRevalidationUntilTheInstalledPackChanges()
    {
        List<string> first = [];
        PluginSystemService initial = Create(first);
        await initial.InitializeAsync([Pack("1.0.0", "embedded-body")]);
        Assert.Contains(first, message => message.Contains("materialized from embedded content", StringComparison.Ordinal));
        Assert.Equal("embedded-body", File.ReadAllText(InstalledAssembly));
        Assert.NotNull(initial.Registry.Current.Plugins[Id].FactoryVerification);

        List<string> second = [];
        PluginSystemService restart = Create(second);
        await restart.InitializeAsync([Pack("1.0.0", "embedded-body")]);
        Assert.Contains(second, message => message.Contains("skipping extraction and digest comparison", StringComparison.Ordinal));
        Assert.DoesNotContain(second, message => message.Contains("materialized from embedded content", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifiedInstallIsDetectedAndRepaired()
    {
        PluginSystemService first = Create();
        await first.InitializeAsync([Pack("1.0.0", "embedded-body")]);
        File.WriteAllText(InstalledAssembly, "tampered-body");

        List<string> logs = [];
        PluginSystemService restart = Create(logs);
        await restart.InitializeAsync([Pack("1.0.0", "embedded-body")]);

        Assert.Contains(logs, message => message.Contains("materialized from embedded content", StringComparison.Ordinal));
        Assert.Equal("embedded-body", File.ReadAllText(InstalledAssembly));
    }

    [Fact]
    public async Task NewEmbeddedVersionStillMaterializes()
    {
        PluginSystemService first = Create();
        await first.InitializeAsync([Pack("1.0.0", "v1-body")]);

        List<string> logs = [];
        PluginSystemService restart = Create(logs);
        await restart.InitializeAsync([Pack("1.0.1", "v2-body")]);

        Assert.Contains(logs, message => message.Contains("materialized from embedded content", StringComparison.Ordinal));
        Assert.Equal("v2-body", File.ReadAllText(Path.Combine(_root, "Installed", Id, "1.0.1", "Test.dll")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // A lingering handle only leaves a temp directory behind for the OS to clean up.
        }
    }
}
