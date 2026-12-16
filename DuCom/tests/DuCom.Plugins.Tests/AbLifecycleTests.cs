using DuCom.PluginHost.Core;
using DuCom.PluginHost.Packages;
using DuCom.PluginHost.Registry;
using DuCom.Services.Plugins;
using Xunit;

namespace DuCom.Plugins.Tests;

[Collection("WorkerLifecycle")]
public sealed class AbLifecycleTests
{
    [HostBuildFact]
    public async Task EnabledLegacyAbEntryCannotCreateAWorkerOrMenu()
    {
        const string id = "com.ducom.ab-toolchain";
        await using var harness=BedHarness.Create("ab-legacy");
        Assert.DoesNotContain(PluginSystemHost.BuildFactoryPacks(),p=>p.PluginId==id);
        harness.Service.Registry.Mutate(data=>data.Plugins[id]=new PluginRegistryEntry
        {
            Id=id, SelectedVersion="1.1.0", Enabled=true, BuiltIn=true,
            InstalledVersions=[new InstalledVersionRecord { Version="1.1.0",Path=Path.Combine(harness.Paths.InstalledRoot,id,"1.1.0"),Digest=new string('A',64) }]
        });
        Assert.False(await harness.Service.StartRegisteredAsync(id));
        Assert.Null(harness.Service.GetOrCreateController(id));
        Assert.DoesNotContain(harness.Service.BuildManagerRows(),r=>r.Id==id);
        Assert.True(harness.Service.Registry.Current.Plugins[id].Enabled);
        Assert.Empty(harness.Environment.FaultNotices);
    }

    // Keep the real worker lifecycle assertions on a remaining embedded plugin.
    [HostBuildFact]
    public async Task EmbeddedTimerPluginStartsAndStopsWithoutDeviceAccess()
    {
        const string id = "com.ducom.timer";
        await using var harness = BedHarness.Create("ab-lifecycle");
        var pack = Assert.Single(PluginSystemHost.BuildFactoryPacks(),p=>p.PluginId==id);
        var folder = Path.Combine(harness.Paths.InstalledRoot,id,pack.Version);
        Directory.CreateDirectory(folder);
        foreach (var file in pack.Files) File.WriteAllBytes(Path.Combine(folder,file.RelativePath),file.Content());
        var digest = PluginPackageInstaller.ComputeDirectoryDigest(folder);
        harness.Service.Registry.Mutate(data=>data.Plugins[id]=new PluginRegistryEntry
        {
            Id=id, SelectedVersion=pack.Version, Enabled=false, BuiltIn=true,
            ApprovedPermissions=["storage.own","files.user-selected.write"],
            InstalledVersions=[new InstalledVersionRecord { Version=pack.Version, Path=folder, Digest=digest, Source=InstalledVersionRecord.SourceBuiltIn }]
        });
        Assert.False(await harness.Service.StartRegisteredAsync(id));
        harness.Service.SetEnabled(id,true);
        var outcome = await harness.Service.StartRegisteredWithOutcomeAsync(id);
        var row = Assert.Single(harness.Service.BuildManagerRows(),r=>r.Id==id);
        Assert.True(row.State == PluginRuntimeState.Active, $"{outcome} {row.State}: {row.FaultReason} {string.Join(';',harness.Environment.FaultNotices)}");
        Assert.Equal("BuiltIn",row.Source);
        Assert.Equal(PluginRuntimeState.Active,row.State);
        harness.Service.SetEnabled(id,false,false);
        await harness.Service.StopAsync(id);
        Assert.False(Assert.Single(harness.Service.BuildManagerRows(),r=>r.Id==id).Enabled);
    }
}
