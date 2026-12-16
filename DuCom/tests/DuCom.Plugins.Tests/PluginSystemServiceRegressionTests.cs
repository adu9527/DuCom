using System.IO.Compression;
using System.Reflection;
using DuCom.PluginHost;
using DuCom.PluginHost.Core;
using DuCom.PluginHost.Packages;
using DuCom.PluginHost.Registry;
using Xunit;

namespace DuCom.Plugins.Tests;

public sealed class PluginSystemServiceRegressionTests : IAsyncLifetime
{
    private const string Id = "org.example.regression";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ducom-service-regression-{Guid.NewGuid():N}");
    private readonly List<PluginSystemService> _services = [];

    private PluginSystemService Create(IPluginHostEnvironment? environment = null, BudgetGovernorConfig? budget = null)
    {
        Directory.CreateDirectory(_root);
        string host = Path.Combine(_root, "fixture-host.exe");
        File.WriteAllText(host, "Not executable: these tests must never launch a worker.");
        PluginSystemService service = new(new PluginHostPaths(_root), environment ?? new FakeEnvironment(),
            host, budget ?? new BudgetGovernorConfig
            {
                TotalBudgetBytes = 8_000_000_000,
                WarningThresholdBytes = 7_000_000_000,
            });
        _services.Add(service);
        return service;
    }

    private string StageDirectory(string pluginId, string version) => Path.Combine(_root, $"stage-{pluginId}-{version}");

    private string Pack(string version, string[]? permissions = null, string? id = null)
    {
        string pluginId = id ?? Id;
        string stage = StageDirectory(pluginId, version);
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "plugin.manifest.json"), $$"""
            {
              "manifestVersion": 1, "id": "{{pluginId}}", "name": "Regression",
              "version": "{{version}}", "protocolVersion": "1.0", "minHostVersion": "0.0.1",
              "entryAssembly": "Test.dll", "entryType": "Test.Plugin",
              "runtime": { "framework": "net10.0", "rid": "win-x64" },
              "capabilities": ["menu"], "permissions": {{System.Text.Json.JsonSerializer.Serialize(permissions ?? [])}}
            }
            """);
        File.WriteAllText(Path.Combine(stage, "Test.dll"), "test fixture");
        string path = Path.Combine(_root, $"{pluginId}-{version}.dcpack");
        ZipFile.CreateFromDirectory(stage, path);
        return path;
    }

    [Fact]
    public async Task StartOutcomeDistinguishesBudgetDeferralFromNonBudgetFailure()
    {
        PluginSystemService service = Create(budget: new BudgetGovernorConfig { StandardPluginPoolBytes = 79_999_999 });
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        service.Budget.Sample();
        List<string> log = [];
        service.ProgramLog += log.Add;

        Assert.Equal(PluginStartOutcome.Failed, await service.StartRegisteredWithOutcomeAsync(Id));
        Assert.DoesNotContain(log, message => message.Contains("activation deferred", StringComparison.Ordinal));
        service.SetEnabled(Id, true, stopImmediately: false);

        Assert.Equal(PluginStartOutcome.BudgetDeferred, await service.StartRegisteredWithOutcomeAsync(Id));
        Assert.Contains(log, message => message.Contains("activation deferred. Stage=BeforeAuthorization; Scope=Standard; UsedBytes=0; LimitBytes=79999999; ReserveBytes=80000000.", StringComparison.Ordinal));
        Assert.False(await service.StartRegisteredAsync(Id));
        Assert.True(service.Registry.Current.Plugins[Id].Enabled);
    }

    [Fact]
    public async Task FirstInstallSelectsVersionButDoesNotEnableAndUpdateKeepsSelection()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        Assert.Equal("1.0.0", service.Registry.Current.Plugins[Id].SelectedVersion);
        Assert.False(service.Registry.Current.Plugins[Id].Enabled);
        Assert.NotNull(service.GetOrCreateController(Id));
        Assert.True(service.StageUpdate(Pack("2.0.0")));
        Assert.Equal("1.0.0", service.Registry.Current.Plugins[Id].SelectedVersion);
        Assert.Equal("2.0.0", service.Registry.Current.Plugins[Id].PendingUpdate!.Version);
    }

    [Fact]
    public async Task ProductionCompatibleHostVersionAcceptsBuiltInMinimumAndRetainsOlderHostRejection()
    {
        PluginSystemService compatible = Create(new VersionEnvironment("0.0.1"));
        await compatible.InitializeAsync([]);
        Assert.True(compatible.InstallPack(Pack("1.0.0")).Accepted);
        Assert.NotNull(compatible.GetOrCreateController(Id));

        PluginSystemService older = Create(new VersionEnvironment("0.0.0"));
        await older.InitializeAsync([]);
        Assert.True(older.InstallPack(Pack("1.0.1")).Accepted);
        Assert.Null(older.GetOrCreateController(Id));
        Assert.Contains("host 0.0.0 is below minHostVersion 0.0.1", Assert.Single(older.BuildManagerRows()).FaultReason);
    }

    [Fact]
    public async Task ExistingPluginInstallIsStagedAndNewPermissionsNeedExplicitConsent()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        Assert.True(service.StageUpdate(Pack("2.0.0", ["storage.own"])));

        PendingUpdateRecord pending = Assert.IsType<PendingUpdateRecord>(service.Registry.Current.Plugins[Id].PendingUpdate);
        Assert.Equal("2.0.0", pending.Version);
        Assert.True(pending.RequiresPermissionConsent);
        Assert.Empty(service.Registry.Current.Plugins[Id].ApprovedPermissions);
    }

    [Fact]
    public async Task NewFactoryBuiltInsAreEnabledByDefaultButExistingUserDisableIsPreserved()
    {
        PluginSystemService service = Create();
        Pack("1.0.0");
        string stage = StageDirectory(Id, "1.0.0");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id,
            Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };

        await service.InitializeAsync([factory]);
        Assert.True(service.Registry.Current.Plugins[Id].Enabled);
        service.SetEnabled(Id, false);

        PluginSystemService restarted = Create();
        await restarted.InitializeAsync([factory]);
        Assert.False(restarted.Registry.Current.Plugins[Id].Enabled);
    }

    [Theory]
    [InlineData("1.0.0", false, "1.0.1")]
    [InlineData("1.0.0", true, "1.0.0")]
    [InlineData("2.0.0", false, "2.0.0")]
    public async Task FactoryUpgradeSelectsNewEmbeddedVersionEvenWhenAlreadyMaterialized(string selectedVersion, bool addsPermission, string expectedVersion)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack(selectedVersion)).Accepted);
        Assert.True(seed.InstallPack(Pack("1.0.1", addsPermission ? ["storage.own"] : [])).Accepted);
        seed.Registry.Mutate(data =>
        {
            PluginRegistryEntry entry = data.Plugins[Id];
            data.Plugins[Id] = entry with
            {
                BuiltIn = true, Enabled = false, PendingUpdate = null,
                InstalledVersions = entry.InstalledVersions.Select(version => version with { Source = InstalledVersionRecord.SourceBuiltIn }).ToList(),
            };
        });
        string stage = StageDirectory(Id, "1.0.1");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id, Version = "1.0.1",
            Files = Directory.GetFiles(stage).Select(path => FactoryPackFile.FromStream(Path.GetFileName(path), () => File.OpenRead(path))).ToList(),
        };
        PluginSystemService restarted = Create();
        await restarted.InitializeAsync([factory]);
        PluginRegistryEntry updated = restarted.Registry.Current.Plugins[Id];
        Assert.Equal(expectedVersion, updated.SelectedVersion);
        Assert.False(updated.Enabled);
        Assert.Empty(updated.ApprovedPermissions);
        Assert.Null(updated.PendingUpdate);
    }

    [Fact]
    public async Task FactoryTakeoverReplacesOlderExternalImportAndPrunesStaleVersions()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        string externalDirectory = seed.Registry.Current.Plugins[Id].InstalledVersions.Single().Path;
        Pack("1.1.0");
        string stage = StageDirectory(Id, "1.1.0");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id,
            Version = "1.1.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };

        PluginSystemService restarted = Create();
        await restarted.InitializeAsync([factory]);
        PluginRegistryEntry updated = restarted.Registry.Current.Plugins[Id];
        Assert.Equal("1.1.0", updated.SelectedVersion);
        InstalledVersionRecord embedded = Assert.Single(updated.InstalledVersions);
        Assert.Equal(InstalledVersionRecord.SourceBuiltIn, embedded.Source);
        Assert.False(Directory.Exists(externalDirectory));
    }

    [Fact]
    public async Task FactoryKeepsNewerExternalSelectionAndDoesNotPrune()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        Assert.True(seed.InstallPack(Pack("2.0.0")).Accepted);
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with { SelectedVersion = "2.0.0" };
        });
        InstalledVersionRecord[] external = [.. seed.Registry.Current.Plugins[Id].InstalledVersions];
        Pack("1.1.0");
        string stage = StageDirectory(Id, "1.1.0");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id,
            Version = "1.1.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };

        PluginSystemService restarted = Create();
        await restarted.InitializeAsync([factory]);
        PluginRegistryEntry updated = restarted.Registry.Current.Plugins[Id];
        Assert.Equal("2.0.0", updated.SelectedVersion);
        Assert.Equal(external.Length + 1, updated.InstalledVersions.Count);
        Assert.All(external, record => Assert.True(Directory.Exists(record.Path)));
    }

    [Fact]
    public async Task SetEnabledWaitsForLifecycleGateBeforeChangingRegistry()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        service.SetEnabled(Id, true, stopImmediately: false);
        SemaphoreSlim gate = Assert.IsType<SemaphoreSlim>(typeof(PluginSystemService)
            .GetField("_lifecycleGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service));
        await gate.WaitAsync();
        Task disable;
        try
        {
            disable = Task.Run(() => service.SetEnabled(Id, false, stopImmediately: false));
            await Task.Delay(50);

            Assert.False(disable.IsCompleted);
            Assert.True(service.Registry.Current.Plugins[Id].Enabled);
        }
        finally
        {
            gate.Release();
        }
        await disable;
        Assert.False(service.Registry.Current.Plugins[Id].Enabled);
    }

    [Fact]
    public async Task ControllerOnlyGrantsPermissionsPersistentlyApprovedForTheSelectedVersion()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0", ["storage.own"])).Accepted);
        service.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with { ApprovedPermissions = ["storage.own"] };
            return data;
        });

        PluginRuntimeController controller = Assert.IsType<PluginRuntimeController>(service.GetOrCreateController(Id));
        Assert.Equal(["storage.own"], controller.GrantedPermissions);
    }

    [Fact]
    public async Task EmptyApprovalDoesNotGrantPermissionsOnUpdate()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        service.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with { ApprovedPermissions = [] };
            return data;
        });

        Assert.True(service.InstallPack(Pack("2.0.0", ["storage.own"])).Accepted);
        Assert.Empty(service.Registry.Current.Plugins[Id].ApprovedPermissions);
        service.Registry.Mutate(data =>
        {
            PluginRegistryEntry entry = data.Plugins[Id];
            data.Plugins[Id] = entry with { SelectedVersion = "2.0.0", Enabled = true };
            return data;
        });

        Assert.Null(service.GetOrCreateController(Id));
        Assert.False(await service.StartRegisteredAsync(Id));
        Assert.Null(service.Registry.Current.Plugins[Id].LastAttempt);
    }

    [Fact]
    public async Task RefusesReplacedInstalledContentBeforeWorkerExecution()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        PluginRegistryEntry entry = service.Registry.Current.Plugins[Id];
        File.AppendAllText(Path.Combine(entry.InstalledVersions.Single().Path, "Test.dll"), "replacement");
        service.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with { Enabled = true };
            return data;
        });

        Assert.Null(service.GetOrCreateController(Id));
        Assert.False(await service.StartRegisteredAsync(Id));
        Assert.Null(service.Registry.Current.Plugins[Id].LastAttempt);
    }

    [Theory]
    [InlineData("1.1", "0.0.1", "net10.0", "win-x64")]
    [InlineData("2.0", "0.0.1", "net10.0", "win-x64")]
    [InlineData("1.0", "9.0.0", "net10.0", "win-x64")]
    [InlineData("1.0", "0.0.1", "net9.0", "win-x64")]
    [InlineData("1.0", "0.0.1", "net10.0", "win-arm64")]
    public async Task RefusesIncompatibleRegisteredPackageBeforeWorkerExecution(string protocol, string minHost, string framework, string rid)
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        string manifest = Path.Combine(service.Registry.Current.Plugins[Id].InstalledVersions.Single().Path, "plugin.manifest.json");
        string json = File.ReadAllText(manifest)
            .Replace("\"protocolVersion\": \"1.0\"", $"\"protocolVersion\": \"{protocol}\"")
            .Replace("\"minHostVersion\": \"0.0.1\"", $"\"minHostVersion\": \"{minHost}\"")
            .Replace("\"framework\": \"net10.0\"", $"\"framework\": \"{framework}\"")
            .Replace("\"rid\": \"win-x64\"", $"\"rid\": \"{rid}\"");
        File.WriteAllText(manifest, json);
        string digest = DuCom.PluginHost.Packages.PluginPackageInstaller.ComputeDirectoryDigest(Path.GetDirectoryName(manifest)!);
        service.Registry.Mutate(data =>
        {
            PluginRegistryEntry entry = data.Plugins[Id];
            InstalledVersionRecord version = entry.InstalledVersions.Single();
            entry.InstalledVersions[entry.InstalledVersions.IndexOf(version)] = version with { Digest = digest };
            data.Plugins[Id] = entry with { Enabled = true };
            return data;
        });

        Assert.Null(service.GetOrCreateController(Id));
        Assert.False(await service.StartRegisteredAsync(Id));
        Assert.Null(service.Registry.Current.Plugins[Id].LastAttempt);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task StartRejectsDisabledAndFaultDisabledEvenWithCachedController(bool enabled, bool fault)
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        PluginRuntimeController controller = Assert.IsType<PluginRuntimeController>(service.GetOrCreateController(Id));
        service.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with
            {
                Enabled = enabled,
                FaultDisabled = fault ? new FaultDisableRecord { Reason = "test" } : null,
            };
        });
        Assert.False(await service.StartRegisteredAsync(Id));
        Assert.Equal(PluginRuntimeState.Discovered, controller.State);
        Assert.Null(service.Registry.Current.Plugins[Id].LastAttempt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UninstallDeletesStorageAndEvictsController(bool asynchronous)
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        string pack = Pack("1.0.0");
        Assert.True(service.InstallPack(pack).Accepted);
        PluginRuntimeController? first = service.GetOrCreateController(Id);
        Assert.NotNull(first);
        string versionPath = service.Registry.Current.Plugins[Id].InstalledVersions.Single().Path;
        string storage = Path.Combine(service.Paths.StorageRoot, Id, "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(storage)!);
        File.WriteAllText(storage, "user data");
        if (asynchronous)
            await service.UninstallAsync(Id);
        else
            service.Uninstall(Id);
        // Uninstall is destructive by design: private data and configuration go with it.
        Assert.False(File.Exists(storage));
        Assert.False(Directory.Exists(versionPath));
        Assert.False(service.Registry.Current.Plugins.ContainsKey(Id));
        Assert.Null(service.GetOrCreateController(Id));
        Assert.True(service.InstallPack(pack).Accepted);
        Assert.NotSame(first, service.GetOrCreateController(Id));
    }

    [Fact]
    public async Task UninstallAllowsSameVersionDifferentContentReplacement()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        string first = Pack("1.0.0");
        Assert.True(service.InstallPack(first).Accepted);
        service.Uninstall(Id);

        string stage = StageDirectory(Id, "1.0.0");
        File.WriteAllText(Path.Combine(stage, "Test.dll"), "replacement content");
        File.Delete(first);
        ZipFile.CreateFromDirectory(stage, first);

        PackageValidationResult installed = service.InstallPack(first);
        Assert.True(installed.Accepted);
        Assert.Equal(installed.Digest, service.Registry.Current.Plugins[Id].InstalledVersions.Single().Digest);
    }

    [Fact]
    public async Task ReplaceSameVersionPreservesRegistryStateAndUsesNewContent()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        string pack = Pack("1.0.0", ["storage.own"]);
        PackageValidationResult first = service.InstallPack(pack);
        Assert.True(first.Accepted);
        service.SetEnabled(Id, false);

        string stage = StageDirectory(Id, "1.0.0");
        File.WriteAllText(Path.Combine(stage, "Test.dll"), "replacement content");
        File.Delete(pack);
        ZipFile.CreateFromDirectory(stage, pack);
        PackageValidationResult inspected = service.InspectPack(pack);

        PackageValidationResult replaced = await service.ReplaceSameVersionAsync(pack, inspected.Digest);

        PluginRegistryEntry entry = service.Registry.Current.Plugins[Id];
        Assert.True(replaced.Accepted);
        Assert.Equal(inspected.Digest, entry.InstalledVersions.Single().Digest);
        Assert.Contains("storage.own", entry.ApprovedPermissions);
        Assert.False(entry.Enabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfficialBuiltInPluginStillCannotBeUninstalled(bool asynchronous)
    {
        const string builtInId = "com.ducom.audio";
        PluginSystemService service = Create();
        await service.InitializeAsync([FactoryPack(builtInId)]);
        string versionPath = service.Registry.Current.Plugins[builtInId].InstalledVersions.Single().Path;

        if (asynchronous)
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UninstallAsync(builtInId));
        else
            Assert.Throws<InvalidOperationException>(() => service.Uninstall(builtInId));

        Assert.True(service.Registry.Current.Plugins.ContainsKey(builtInId));
        Assert.True(Directory.Exists(versionPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmbeddedExternalPluginCanBeUninstalledAndStaysRemovedAfterRestart(bool asynchronous)
    {
        // The private BES runtime is an external plugin that is only packed into the exe; it
        // is flagged BuiltIn by materialization but must uninstall like any dcpack plugin.
        const string embeddedId = "internal.ducom.bes-download";
        PluginSystemService service = Create();
        await service.InitializeAsync([FactoryPack(embeddedId)]);
        Assert.True(service.Registry.Current.Plugins[embeddedId].BuiltIn);
        string versionPath = service.Registry.Current.Plugins[embeddedId].InstalledVersions.Single().Path;

        if (asynchronous)
            await service.UninstallAsync(embeddedId);
        else
            service.Uninstall(embeddedId);

        Assert.False(service.Registry.Current.Plugins.ContainsKey(embeddedId));
        Assert.Contains(embeddedId, service.Registry.Current.RemovedFactoryPlugins, StringComparer.Ordinal);
        Assert.False(Directory.Exists(versionPath));

        // The embedded pack must not resurrect an uninstalled plugin on the next launch.
        PluginSystemService restart = Create();
        await restart.InitializeAsync([FactoryPack(embeddedId)]);
        Assert.False(restart.Registry.Current.Plugins.ContainsKey(embeddedId));
        Assert.False(Directory.Exists(versionPath));
    }

    [Fact]
    public async Task UninstallDeletesPluginDataCacheAndDiagnostics()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        string versionPath = service.Registry.Current.Plugins[Id].InstalledVersions.Single().Path;

        string storage = Path.Combine(_root, "Data", Id);
        string scratch = Path.Combine(_root, "Temp", "WorkerScratch", Id, "activation");
        string output = Path.Combine(_root, "Temp", "HostOutput", Id, "activation");
        string snapshots = Path.Combine(_root, "Temp", "HostSnapshots", Id, "activation");
        string installerTemp = Path.Combine(_root, "Temp", Id);
        foreach (string directory in new[] { storage, scratch, output, snapshots, installerTemp })
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "cached-state.bin"), "cached");
        }

        string diagnostics = Path.Combine(_root, "Diag", Id + ".log");
        Directory.CreateDirectory(Path.GetDirectoryName(diagnostics)!);
        File.WriteAllText(diagnostics, "diagnostics");

        await service.UninstallAsync(Id);

        Assert.False(Directory.Exists(versionPath));
        Assert.False(Directory.Exists(Path.Combine(_root, "Installed", Id)));
        foreach (string directory in new[] { storage, scratch, output, snapshots, installerTemp })
        {
            Assert.False(Directory.Exists(directory));
        }

        Assert.False(File.Exists(diagnostics));
        Assert.False(service.Registry.Current.Plugins.ContainsKey(Id));
    }

    [Fact]
    public async Task RestoreReinstallsAnUninstalledEmbeddedPlugin()
    {
        const string embeddedId = "internal.ducom.bes-download";
        PluginSystemService service = Create();
        await service.InitializeAsync([FactoryPack(embeddedId)]);
        await service.UninstallAsync(embeddedId);
        Assert.Contains(embeddedId, service.Registry.Current.RemovedFactoryPlugins, StringComparer.Ordinal);

        int restored = await service.RestoreRemovedFactoryPluginsAsync();

        Assert.Equal(1, restored);
        Assert.True(service.Registry.Current.Plugins.ContainsKey(embeddedId));
        Assert.Empty(service.Registry.Current.RemovedFactoryPlugins);
        Assert.True(Directory.Exists(Path.Combine(_root, "Installed", embeddedId, "1.0.0")));
    }

    [Fact]
    public async Task UserInstalledPackageSurvivesTheEmbeddedCopyOnRestart()
    {
        const string embeddedId = "internal.ducom.bes-download";
        PluginSystemService service = Create();
        await service.InitializeAsync([FactoryPack(embeddedId)]);
        await service.UninstallAsync(embeddedId);
        Assert.True(service.InstallPack(Pack("1.0.0", id: embeddedId)).Accepted);
        string installed = service.Registry.Current.Plugins[embeddedId].InstalledVersions.Single().Path;
        string marker = Path.Combine(installed, "user-marker.txt");
        File.WriteAllText(marker, "keep");

        // The embedded pack must not replace a package the user installed for the same id.
        PluginSystemService restart = Create();
        await restart.InitializeAsync([FactoryPack(embeddedId)]);

        Assert.True(File.Exists(marker));
        Assert.Equal(InstalledVersionRecord.SourceDcPack, restart.Registry.Current.Plugins[embeddedId].InstalledVersions.Single().Source);
    }

    [Fact]
    public async Task NewerBesBundleDoesNotPruneOrReplaceSelectedUserVersion()
    {
        const string id = "internal.ducom.bes-download";
        var seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0", id: id)).Accepted);
        seed.SetEnabled(id, false);
        var restarted = Create();
        await restarted.InitializeAsync([FactoryPack(id, "2.0.0")]);
        var entry = restarted.Registry.Current.Plugins[id];
        Assert.Equal("1.0.0", entry.SelectedVersion);
        Assert.Equal(InstalledVersionRecord.SourceDcPack, Assert.Single(entry.InstalledVersions).Source);
        Assert.False(entry.Enabled);
    }

    private static FactoryPackDefinition FactoryPack(string id, string version = "1.0.0") => new()
    {
        PluginId = id,
        Version = version,
        Files =
        [
            new FactoryPackFile("plugin.manifest.json", () => System.Text.Encoding.UTF8.GetBytes($$"""
                {
                  "manifestVersion": 1, "id": "{{id}}", "name": "Factory fixture",
                  "version": "{{version}}", "protocolVersion": "1.0", "minHostVersion": "0.0.1",
                  "entryAssembly": "Test.dll", "entryType": "Test.Plugin",
                  "runtime": { "framework": "net10.0", "rid": "win-x64" },
                  "capabilities": ["menu"], "permissions": []
                }
                """)),
            new FactoryPackFile("Test.dll", () => System.Text.Encoding.UTF8.GetBytes("factory-body")),
        ],
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UninstallRefusesUnconfirmedExitWithoutDeletingPackageOrCache(bool fault)
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        PluginRuntimeController? controller = service.GetOrCreateController(Id);
        string versionPath = service.Registry.Current.Plugins[Id].InstalledVersions.Single().Path;
        service.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with
            {
                LastAttempt = new AttemptRecord { ActivationId = "a1", EndedCleanly = fault ? false : null },
                FaultDisabled = fault ? new FaultDisableRecord { ActivationId = "a1", ExitConfirmed = false } : null,
            };
        });
        Assert.Throws<InvalidOperationException>(() => service.Uninstall(Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UninstallAsync(Id));
        Assert.True(Directory.Exists(versionPath));
        Assert.True(service.Registry.Current.Plugins.ContainsKey(Id));
        Assert.Same(controller, service.GetOrCreateController(Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task RecoveryRestoresPersistedEnabledStateWithoutPopup(bool? clean)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with
            {
                Enabled = true,
                LastAttempt = new AttemptRecord { ActivationId = "old-activation", HostRunId = "old-host", Version = "1.0.0", EndedCleanly = clean },
            };
        });
        FakeEnvironment firstEnvironment = new();
        PluginSystemService first = Create(firstEnvironment);
        await first.InitializeAsync([]);
        PluginRegistryEntry recovered = first.Registry.Current.Plugins[Id];
        Assert.True(recovered.Enabled);
        Assert.NotEqual("old-activation", recovered.LastAttempt!.ActivationId);
        Assert.Empty(firstEnvironment.FaultNotices);
        Assert.Empty(first.Registry.Current.PendingNotices);
        Assert.True(first.BuildManagerRows().Single(row => row.Id == Id).Enabled);
        Assert.False(await first.StartRegisteredAsync(Id));
        FakeEnvironment secondEnvironment = new();
        PluginSystemService second = Create(secondEnvironment);
        await second.InitializeAsync([]);
        Assert.Empty(secondEnvironment.FaultNotices);
        Assert.NotNull(second.Registry.Current.Plugins[Id].FaultDisabled);
        Assert.Empty(second.Registry.Current.PendingNotices);
    }

    [Fact]
    public async Task BuiltInRecoveryRestoresEnabledStateWithoutPopupAndRemovesLegacyNotice()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        seed.Registry.Mutate(data =>
        {
            PluginRegistryEntry entry = data.Plugins[Id];
            data.Plugins[Id] = entry with
            {
                BuiltIn = true,
                Enabled = true,
                LastAttempt = new AttemptRecord { ActivationId = "built-in-old", HostRunId = "old-host", Version = "1.0.0" },
            };
            data.PendingNotices.Add(new PendingNoticeRecord { PluginId = Id, Version = "1.0.0", ActivationId = "legacy", Reason = "legacy" });
        });

        FakeEnvironment environment = new();
        PluginSystemService restarted = Create(environment);
        await restarted.InitializeAsync([]);

        Assert.Empty(environment.FaultNotices);
        Assert.DoesNotContain(restarted.Registry.Current.PendingNotices, notice => notice.PluginId == Id);
        Assert.True(restarted.Registry.Current.Plugins[Id].LastAttempt!.RecoveryNotified);
        Assert.True(restarted.Registry.Current.Plugins[Id].Enabled);
        Assert.NotEqual("built-in-old", restarted.Registry.Current.Plugins[Id].LastAttempt!.ActivationId);
    }

    [Fact]
    public async Task LegacyRecoveryNoticeIsSilentlyConsumed()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = new PluginRegistryEntry
            {
                Id = Id,
                LastAttempt = new AttemptRecord { ActivationId = "a1", HostRunId = "old" },
            };
        });
        seed.Registry.Mutate(data =>
        {
            data.PendingNotices.Add(new PendingNoticeRecord { PluginId = Id, ActivationId = "a1", Reason = "legacy" });
        });
        FakeEnvironment environment = new();
        PluginSystemService restarted = Create(environment);
        await restarted.InitializeAsync([]);
        Assert.Empty(environment.FaultNotices);
        Assert.Empty(restarted.Registry.Current.PendingNotices);
        Assert.True(restarted.Registry.Current.Plugins[Id].LastAttempt!.RecoveryNotified);
    }

    [Fact]
    public async Task RuntimeFaultIsPersistedWithoutRequestingPopup()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with
            {
                FaultDisabled = new FaultDisableRecord { ActivationId = "a1", Reason = "fault", Notified = false },
                LastAttempt = new AttemptRecord { ActivationId = "a1", EndedCleanly = false },
            };
            return data;
        });
        FakeEnvironment environment = new();
        PluginSystemService service = Create(environment);
        await service.InitializeAsync([]);
        var controller = Assert.IsType<PluginRuntimeController>(service.GetOrCreateController(Id));

        await controller.FaultAsync("test failure", exitConfirmed: true);

        Assert.Empty(environment.FaultNotices);
        Assert.Empty(service.Registry.Current.PendingNotices);
        Assert.True(service.Registry.Current.Plugins[Id].FaultDisabled!.Notified);
        Assert.Contains("test failure", service.BuildManagerRows().Single(row => row.Id == Id).FaultReason);
    }

    [Fact]
    public async Task CorruptRegistryPreventsFactoryAutoStart()
    {
        PluginSystemService service = Create();
        Directory.CreateDirectory(Path.GetDirectoryName(service.Paths.RegistryPath)!);
        File.WriteAllText(service.Paths.RegistryPath, "broken json");
        Pack("1.0.0");
        string stage = StageDirectory(Id, "1.0.0");
        await service.InitializeAsync([new FactoryPackDefinition
        {
            PluginId = Id,
            Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        }]);
        Assert.True(service.SafeStartAllPlugins);
        Assert.True(service.Registry.Current.Plugins[Id].Enabled);
        Assert.Null(service.Registry.Current.Plugins[Id].LastAttempt);
        Assert.False(await service.StartRegisteredAsync(Id));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task FactoryRefreshUsesEmbeddedContentAndPreservesUserState(bool legacyDigest, bool changedContent, bool streamed)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0", ["storage.own"])).Accepted);
        PluginRegistryEntry original = seed.Registry.Current.Plugins[Id];
        string target = original.InstalledVersions.Single().Path;
        string originalContent = File.ReadAllText(Path.Combine(target, "Test.dll"));
        FaultDisableRecord fault = new() { ActivationId = "fault", Reason = "keep disabled", Notified = true, ExitConfirmed = true };
        AttemptRecord attempt = new() { ActivationId = "fault", HostRunId = "old", EndedCleanly = true };
        RememberedGrantRecord grant = new() { Path = "remembered.txt" };
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = original with
            {
                BuiltIn = true,
                Enabled = true,
                ApprovedPermissions = [],
                RememberedGrants = [grant],
                FaultDisabled = fault,
                LastAttempt = attempt,
                InstalledVersions = [original.InstalledVersions.Single() with
                {
                    Digest = legacyDigest ? new string('A', 64) : original.InstalledVersions.Single().Digest,
                    Source = InstalledVersionRecord.SourceBuiltIn,
                }],
            };
        });
        string config = Path.Combine(seed.Paths.StorageRoot, Id, "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "user configuration");
        string stage = StageDirectory(Id, "1.0.0");
        if (changedContent) File.WriteAllText(Path.Combine(stage, "Test.dll"), "current embedded build");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id, Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };

        PluginSystemService restarted = Create();
        if (streamed)
            factory = factory with { Files = Directory.GetFiles(stage).Select(path => FactoryPackFile.FromStream(Path.GetFileName(path), () => File.OpenRead(path))).ToList() };
        await restarted.InitializeAsync([factory]);
        PluginRegistryEntry refreshed = restarted.Registry.Current.Plugins[Id];
        Assert.Equal(DuCom.PluginHost.Packages.PluginPackageInstaller.ComputeDirectoryDigest(stage), refreshed.InstalledVersions.Single().Digest);
        Assert.Equal(File.ReadAllText(Path.Combine(stage, "Test.dll")), File.ReadAllText(Path.Combine(target, "Test.dll")));
        // Successful re-materialization must not leave the swapped-out directory behind:
        // factory backups have no reader and used to accumulate unbounded across runs.
        Assert.False(Directory.Exists(Path.Combine(restarted.Paths.InstalledRoot, "Backups")));
        Assert.Equal("user configuration", File.ReadAllText(config));
        Assert.Empty(refreshed.ApprovedPermissions);
        Assert.Equal(grant, Assert.Single(refreshed.RememberedGrants));
        Assert.Equal(fault, refreshed.FaultDisabled);
        Assert.Equal(attempt, refreshed.LastAttempt);
        Assert.True(refreshed.Enabled);
        Assert.False(await restarted.StartRegisteredAsync(Id));
        Assert.Equal(PluginRuntimeState.FaultDisabled, Assert.Single(restarted.BuildManagerRows()).State);

        PluginSystemService next = Create();
        await next.InitializeAsync([factory]);
        Assert.False(Directory.Exists(Path.Combine(next.Paths.InstalledRoot, "Backups")));
        next.ClearFaultDisable(Id);
        Assert.Null(next.GetOrCreateController(Id));
        Assert.Contains("not been approved", Assert.Single(next.BuildManagerRows()).FaultReason);
        next.Registry.Mutate(data => { data.Plugins[Id] = data.Plugins[Id] with { ApprovedPermissions = ["storage.own"] }; });
        Assert.NotNull(next.GetOrCreateController(Id));
        Assert.Empty(Assert.Single(next.BuildManagerRows()).FaultReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommunityDigestMismatchRemainsRejectedAcrossRestart(bool legacyDigest)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        InstalledVersionRecord installed = seed.Registry.Current.Plugins[Id].InstalledVersions.Single();
        if (!legacyDigest) File.AppendAllText(Path.Combine(installed.Path, "Test.dll"), "tampered");
        seed.Registry.Mutate(data =>
        {
            data.Plugins[Id] = data.Plugins[Id] with
            {
                Enabled = true,
                InstalledVersions = [installed with { Digest = legacyDigest ? new string('B', 64) : installed.Digest }],
            };
        });
        PluginSystemService restarted = Create();
        await restarted.InitializeAsync([]);
        Assert.Null(restarted.Registry.Current.Plugins[Id].LastAttempt);
        PluginManagerRow row = Assert.Single(restarted.BuildManagerRows());
        Assert.Equal(PluginRuntimeState.Rejected, row.State);
        Assert.Contains("registered identity or digest", row.FaultReason);
        Assert.Contains("actual=", row.FaultReason);
        Assert.Equal(legacyDigest ? new string('B', 64) : installed.Digest, restarted.Registry.Current.Plugins[Id].InstalledVersions.Single().Digest);
    }

    [Fact]
    public async Task RevalidationRejectionOverridesNonRunningCachedController()
    {
        PluginSystemService service = Create();
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        Assert.NotNull(service.GetOrCreateController(Id));
        string dll = Path.Combine(service.Registry.Current.Plugins[Id].InstalledVersions.Single().Path, "Test.dll");
        File.AppendAllText(dll, "tampered");
        int changes = 0;
        service.Changed += () => changes++;
        Assert.Null(service.GetOrCreateController(Id));
        Assert.Equal(PluginRuntimeState.Rejected, Assert.Single(service.BuildManagerRows()).State);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task FactoryIdentityMismatchDoesNotReplaceInstalledPackageOrRegistry()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        InstalledVersionRecord installed = seed.Registry.Current.Plugins[Id].InstalledVersions.Single();
        string stage = StageDirectory(Id, "1.0.0");
        string manifest = Path.Combine(stage, "plugin.manifest.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(Id, "org.example.wrong"));
        PluginSystemService restarted = Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.InitializeAsync([new FactoryPackDefinition
        {
            PluginId = Id, Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        }]));
        Assert.Equal(installed, restarted.Registry.Current.Plugins[Id].InstalledVersions.Single());
        Assert.Equal(installed.Digest, DuCom.PluginHost.Packages.PluginPackageInstaller.ComputeDirectoryDigest(installed.Path));
        Assert.False(Directory.Exists(Path.Combine(restarted.Paths.InstalledRoot, "Backups")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FactoryRepairsTamperingDuringSafeStartAndSkipsIdenticalReinstall(bool streamed)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        seed.SafeStartAllPlugins = true;
        seed.SetEnabled(Id, true, stopImmediately: false);
        InstalledVersionRecord installed = seed.Registry.Current.Plugins[Id].InstalledVersions.Single();
        File.WriteAllText(Path.Combine(installed.Path, "Test.dll"), "tampered");
        File.WriteAllText(Path.Combine(installed.Path, "extra.bin"), "injected");
        string stage = StageDirectory(Id, "1.0.0");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id, Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };

        PluginSystemService restarted = Create();
        if (streamed)
            factory = factory with { Files = Directory.GetFiles(stage).Select(path => FactoryPackFile.FromStream(Path.GetFileName(path), () => File.OpenRead(path))).ToList() };
        await restarted.InitializeAsync([factory]);
        InstalledVersionRecord repaired = restarted.Registry.Current.Plugins[Id].InstalledVersions.Single();
        Assert.Equal(installed.Digest, PluginPackageInstaller.ComputeDirectoryDigest(repaired.Path));
        Assert.False(File.Exists(Path.Combine(repaired.Path, "extra.bin")));
        Assert.True(restarted.SafeStartAllPlugins);
        Assert.Null(restarted.Registry.Current.Plugins[Id].LastAttempt);
        Assert.False(await restarted.StartRegisteredAsync(Id));
        Assert.Empty(Directory.GetDirectories(Path.Combine(restarted.Paths.InstalledRoot, "Staging")));

        PluginSystemService next = Create();
        await next.InitializeAsync([factory]);
        Assert.Equal(repaired, next.Registry.Current.Plugins[Id].InstalledVersions.Single());
        Assert.False(Directory.Exists(Path.Combine(next.Paths.InstalledRoot, "Backups")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FactoryReadFailureOrPathEscapePreservesInstalledFilesAndRegistry(bool escape)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        InstalledVersionRecord installed = seed.Registry.Current.Plugins[Id].InstalledVersions.Single();
        string registry = File.ReadAllText(seed.Paths.RegistryPath);
        string stage = StageDirectory(Id, "1.0.0");
        FactoryPackDefinition factory = new()
        {
            PluginId = Id, Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => new FactoryPackFile(Path.GetFileName(path), () => File.ReadAllBytes(path))).ToList(),
        };
        factory.Files.Add(escape
            ? new FactoryPackFile("../escape.bin", () => [1, 2, 3])
            : new FactoryPackFile("broken.bin", () => throw new IOException("Source failed.")));

        PluginSystemService restarted = Create();
        if (escape)
            await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.InitializeAsync([factory]));
        else
            await Assert.ThrowsAsync<IOException>(() => restarted.InitializeAsync([factory]));
        Assert.Equal(registry, File.ReadAllText(seed.Paths.RegistryPath));
        Assert.Equal(installed, restarted.Registry.Current.Plugins[Id].InstalledVersions.Single());
        Assert.Equal(installed.Digest, PluginPackageInstaller.ComputeDirectoryDigest(installed.Path));
        Assert.False(Directory.Exists(Path.Combine(restarted.Paths.InstalledRoot, "Backups")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(restarted.Paths.InstalledRoot, "Staging")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FactoryStreamsHandleShortReadsAndDisposeOnSuccessOrFailure(bool fail)
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        Assert.True(seed.InstallPack(Pack("1.0.0")).Accepted);
        InstalledVersionRecord installed = seed.Registry.Current.Plugins[Id].InstalledVersions.Single();
        string registry = File.ReadAllText(seed.Paths.RegistryPath);
        string stage = StageDirectory(Id, "1.0.0");
        byte[] payload = Enumerable.Range(0, 200_003).Select(i => (byte)i).ToArray();
        ShortReadStream? opened = null;
        FactoryPackDefinition factory = new()
        {
            PluginId = Id, Version = "1.0.0",
            Files = Directory.GetFiles(stage).Select(path => FactoryPackFile.FromStream(Path.GetFileName(path), () => File.OpenRead(path))).ToList(),
        };
        factory.Files.Add(FactoryPackFile.FromStream("nested/payload.bin", () => opened = new ShortReadStream(payload, fail)));
        PluginSystemService restarted = Create();
        if (fail)
        {
            await Assert.ThrowsAsync<IOException>(() => restarted.InitializeAsync([factory]));
            Assert.Equal(registry, File.ReadAllText(seed.Paths.RegistryPath));
            Assert.Equal(installed.Digest, PluginPackageInstaller.ComputeDirectoryDigest(installed.Path));
            Assert.False(Directory.Exists(Path.Combine(restarted.Paths.InstalledRoot, "Backups")));
        }
        else
        {
            await restarted.InitializeAsync([factory]);
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(installed.Path, "nested", "payload.bin")));
        }
        Assert.NotNull(opened);
        Assert.True(opened.Disposed);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(restarted.Paths.InstalledRoot, "Staging")));
    }

    [Fact]
    public void FactoryStreamModelRetainsLegacyContentAndRecordCopies()
    {
        FactoryPackFile file = FactoryPackFile.FromStream("file.bin", () => new MemoryStream([1, 2, 3]));
        var (path, content) = file;
        Assert.Equal("file.bin", path);
        Assert.Equal(new byte[] { 1, 2, 3 }, content());
        using Stream first = file.OpenRead();
        using Stream second = file.OpenRead();
        Assert.NotSame(first, second);
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
        using Stream replaced = (file with { Content = () => [9] }).OpenRead();
        Assert.Equal(9, replaced.ReadByte());
        using Stream legacy = new FactoryPackFile("old.bin", () => [8]).OpenRead();
        Assert.Equal(8, legacy.ReadByte());
    }

    [Fact]
    public async Task EmbeddedFactoryPacksMaterializeExactResourceBytesDuringSafeStart()
    {
        PluginSystemService seed = Create();
        await seed.InitializeAsync([]);
        seed.SafeStartAllPlugins = true;
        IReadOnlyList<FactoryPackDefinition> packs = DuCom.Services.Plugins.PluginSystemHost.BuildFactoryPacks();
        Assert.Equal(PluginSystemService.FactoryIds.Order(), packs.Where(pack => pack.PluginId != "internal.ducom.bes-download").Select(pack => pack.PluginId).Order());
        foreach (FactoryPackDefinition pack in packs)
        {
            using Stream manifestStream = Assert.Single(pack.Files, file => file.RelativePath == "plugin.manifest.json").OpenRead();
            using System.Text.Json.JsonDocument manifest = System.Text.Json.JsonDocument.Parse(manifestStream);
            Assert.Equal(pack.PluginId, manifest.RootElement.GetProperty("id").GetString());
            Assert.Equal(pack.Version, manifest.RootElement.GetProperty("version").GetString());
            if (pack.PluginId == "internal.ducom.bes-download")
            {
                Assert.Contains(pack.Files, file => file.RelativePath == "helpers/win-x86/BesBurnRunner.exe");
                Assert.Contains(pack.Files, file => file.RelativePath == "helpers/win-x86/lib_transfer.dll");
                Assert.Contains(pack.Files, file => file.RelativePath.StartsWith("helpers/win-x86/programmer/", StringComparison.Ordinal) && file.RelativePath.EndsWith(".bin", StringComparison.Ordinal));
                Assert.DoesNotContain(pack.Files, file => file.RelativePath.EndsWith(".cs", StringComparison.Ordinal) || file.RelativePath.EndsWith(".pdb", StringComparison.Ordinal));
            }
        }
        PluginSystemService restarted = Create();
        await restarted.InitializeAsync(packs);
        foreach (FactoryPackDefinition pack in packs)
        {
            PluginRegistryEntry entry = restarted.Registry.Current.Plugins[pack.PluginId];
            InstalledVersionRecord installed = Assert.Single(entry.InstalledVersions);
            Assert.Null(entry.LastAttempt);
            Assert.Equal(pack.Files.Count, Directory.GetFiles(installed.Path, "*", SearchOption.AllDirectories).Length);
            foreach (FactoryPackFile file in pack.Files)
            {
                using Stream embedded = typeof(DuCom.Services.Plugins.PluginSystemHost).Assembly.GetManifestResourceStream(
                    $"DuCom.Factory.{pack.PluginId}/{pack.Version}/{file.RelativePath}")!;
                using Stream actual = File.OpenRead(Path.Combine(installed.Path, file.RelativePath));
                Assert.Equal(System.Security.Cryptography.SHA256.HashData(embedded), System.Security.Cryptography.SHA256.HashData(actual));
            }
            Assert.Equal(installed.Digest, PluginPackageInstaller.ComputeDirectoryDigest(installed.Path));
        }
    }

    private sealed class ShortReadStream(byte[] bytes, bool fail) : Stream
    {
        private int _position;
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (fail && _position >= 14) throw new IOException("Source interrupted.");
            int read = Math.Min(Math.Min(count, 7), bytes.Length - _position);
            bytes.AsSpan(_position, read).CopyTo(buffer.AsSpan(offset, read));
            _position += read;
            return read;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AutomaticFaultNeverCallsPopupEnvironment()
    {
        DeferredNoticeEnvironment environment = new();
        PluginSystemService service = Create(environment);
        await service.InitializeAsync([]);
        Assert.True(service.InstallPack(Pack("1.0.0")).Accepted);
        PluginRuntimeController controller = Assert.IsType<PluginRuntimeController>(service.GetOrCreateController(Id));
        await controller.FaultAsync("test failure", exitConfirmed: true);

        Assert.False(environment.Requested.Task.IsCompleted);
        Assert.Empty(service.Registry.Current.PendingNotices);
        Assert.True(service.Registry.Current.Plugins[Id].FaultDisabled!.Notified);
    }

    private sealed class DeferredNoticeEnvironment : UnavailableNoticeEnvironment
    {
        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Displayed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<bool> ShowFaultNoticeAsync(HostFaultNotice notice)
        {
            Requested.TrySetResult();
            return Displayed.Task;
        }
    }

    private class UnavailableNoticeEnvironment : IPluginHostEnvironment
    {
        public virtual string HostVersion => "1.0.0";
        public string Culture => "en-US";
        public event EventHandler<string>? SessionClosed { add { } remove { } }
        public Task<HostSerialLeaseResult> AcquireSerialLeaseAsync(HostSerialLeaseRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<HostSerialLeaseResult> ReleaseSerialLeaseAsync(string pluginId, string activationId, string leaseId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void RevokeSerialLeases(string pluginId, string activationId) { }
        public virtual Task<bool> ShowFaultNoticeAsync(HostFaultNotice notice) => Task.FromResult(false);
        public IReadOnlyList<HostSerialSession> GetSerialSessions() => [];
        public IReadOnlyList<HostSerialPort> GetSerialPorts() => [];
        public Task<IReadOnlyList<HostLogSnapshot>> CreateLogSnapshotsAsync(string? sessionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public IDisposable SubscribeRawBlocks(Action<string, ReadOnlyMemory<byte>, DateTimeOffset> handler) => throw new NotSupportedException();
        public Task<HostPickResult?> PickReadAsync(string pluginId, HostPickRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<HostPickResult?> PickWriteAsync(string pluginId, HostPickRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public string GetLogDirectory() => throw new NotSupportedException();
        public Task<bool> ShowNoticeAsync(HostPluginNotice notice) => Task.FromResult(false);
        public string? TryResolveRememberedReadPath(string pluginId, string requestedPath) => null;
        public void ForgetRememberedReadPath(string pluginId, string path) { }
        public void PublishActivation(PluginPublishedActivation activation) => throw new NotSupportedException();
        public void UpdateToolPage(string pluginId, string contributionId, IReadOnlyList<DuCom.Plugin.UiNode> nodes) => throw new NotSupportedException();
        public void RemoveActivation(string pluginId) { }
        public void ApplyBackground(BackgroundApply apply) => throw new NotSupportedException();
    }

    private sealed class ThrowingNoticeEnvironment : UnavailableNoticeEnvironment
    {
        public override Task<bool> ShowFaultNoticeAsync(HostFaultNotice notice) => throw new InvalidOperationException("UI unavailable");
    }

    private sealed class VersionEnvironment(string hostVersion) : UnavailableNoticeEnvironment
    {
        public override string HostVersion => hostVersion;
    }

    public async Task DisposeAsync()
    {
        foreach (PluginSystemService service in _services)
            await service.DisposeAsync();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
