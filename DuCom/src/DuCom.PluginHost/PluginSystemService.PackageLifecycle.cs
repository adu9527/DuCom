using DuCom.PluginHost.Core;
using DuCom.PluginHost.Packages;
using DuCom.PluginHost.Registry;

namespace DuCom.PluginHost;

public sealed partial class PluginSystemService
{
    public PackageValidationResult InspectPack(string dcpackPath) => _installer.InspectDcPack(dcpackPath, _isOfficialNamespace);

    public PackageValidationResult InstallPack(string dcpackPath, string? expectedDigest = null, bool replaceExisting = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(dcpackPath);
        PackageValidationResult result = _installer.InstallDcPack(dcpackPath, _isOfficialNamespace, expectedDigest, replaceExisting);
        if (result.Accepted)
        {
            _registry.Mutate(data =>
            {
                PluginRegistryEntry entry = data.Plugins.TryGetValue(result.Manifest.Id, out PluginRegistryEntry? existing)
                    ? existing
                    : new PluginRegistryEntry { Id = result.Manifest.Id };
                List<InstalledVersionRecord> versions = [.. entry.InstalledVersions.Where(v => v.Version != result.Manifest.Version)];
                versions.Add(new InstalledVersionRecord
                {
                    Version = result.Manifest.Version,
                    Path = _installer.GetVersionDirectory(result.Manifest.Id, result.Manifest.Version),
                    Digest = result.Digest,
                    InstalledAtUtc = DateTime.UtcNow,
                    Source = InstalledVersionRecord.SourceDcPack,
                });
                data.Plugins[result.Manifest.Id] = entry with
                {
                    InstalledVersions = versions,
                    Enabled = entry.InstalledVersions.Count == 0 ? false : entry.Enabled,
                    SelectedVersion = string.IsNullOrEmpty(entry.SelectedVersion) ? result.Manifest.Version : entry.SelectedVersion,
                // Installation confirmation establishes grants only for a first install. Do not
                // treat an intentionally empty approved set as an uninitialized record.
                ApprovedPermissions = entry.InstalledVersions.Count == 0 ? [.. result.Manifest.Permissions] : entry.ApprovedPermissions,
                };
                // A real package now occupies the slot, so an "uninstalled embedded plugin"
                // marker must stop blocking materialization for this id.
                data.RemovedFactoryPlugins.RemoveAll(id => string.Equals(id, result.Manifest.Id, StringComparison.Ordinal));
            });
            Changed?.Invoke();
        }

        return result;
    }

    public bool StageUpdate(string dcpackPath, string? expectedDigest = null, bool approveNewPermissions = false)
    {
        PackageValidationResult result = InstallPack(dcpackPath, expectedDigest);
        if (!result.Accepted)
        {
            return false;
        }

        _registry.Mutate(data =>
        {
            if (!data.Plugins.TryGetValue(result.Manifest.Id, out PluginRegistryEntry? entry))
            {
                return data;
            }

            if (string.Equals(entry.SelectedVersion, result.Manifest.Version, StringComparison.Ordinal))
            {
                return data;
            }

            IReadOnlyList<string> newPermissions = [.. result.Manifest.Permissions.Where(p => !entry.ApprovedPermissions.Contains(p, StringComparer.Ordinal))];
            data.Plugins[result.Manifest.Id] = entry with
            {
                ApprovedPermissions = approveNewPermissions
                    ? [.. entry.ApprovedPermissions.Union(newPermissions, StringComparer.Ordinal)]
                    : entry.ApprovedPermissions,
                PendingUpdate = new PendingUpdateRecord
                {
                    Version = result.Manifest.Version,
                    Digest = result.Digest,
                    PreviousVersion = entry.SelectedVersion,
                    RequiresPermissionConsent = newPermissions.Count > 0 && !approveNewPermissions,
                    NewPermissions = newPermissions,
                },
            };

            return data;
        });
        Changed?.Invoke();
        return true;
    }

    public bool StageUpdate(string dcpackPath, bool approveNewPermissions) =>
        StageUpdate(dcpackPath, expectedDigest: null, approveNewPermissions);

    public async Task<PackageValidationResult> ReplaceSameVersionAsync(string dcpackPath, string expectedDigest)
    {
        PackageValidationResult inspected = InspectPack(dcpackPath);
        if (!inspected.Accepted)
        {
            return inspected;
        }

        bool restart = false;
        PackageValidationResult installed;
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_registry.Current.Plugins.TryGetValue(inspected.Manifest.Id, out PluginRegistryEntry? entry) ||
                !string.Equals(entry.SelectedVersion, inspected.Manifest.Version, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Same-version replacement requires the package's version to be selected.");
            }
            ThrowIfBuiltIn(inspected.Manifest.Id);
            await StopLockedAsync(inspected.Manifest.Id).ConfigureAwait(false);
            EnsurePluginExitConfirmed(inspected.Manifest.Id);

            installed = InstallPack(dcpackPath, expectedDigest, replaceExisting: true);
            lock (_controllers)
            {
                _controllers.Remove(inspected.Manifest.Id);
            }
            restart = entry.Enabled;
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (restart)
        {
            _ = await StartRegisteredAsync(inspected.Manifest.Id).ConfigureAwait(false);
        }
        return installed;
    }

    public IReadOnlyList<string> ApplyPendingUpdates()
    {
        // The switch is deliberately performed during the next startup, after the stopped
        // application has persisted its intent and the target package can be revalidated.
        Changed?.Invoke();
        return [];
    }

    private static bool IsBuiltIn(InstalledVersionRecord record) => string.Equals(record.Source, InstalledVersionRecord.SourceBuiltIn, StringComparison.Ordinal);

    private static IEnumerable<string> GetAllPermissionsForVersion(PluginRegistryEntry entry, string version) =>
        entry.InstalledVersions.Where(v => v.Version == version).SelectMany(_ => Array.Empty<string>()).Concat(entry.ApprovedPermissions);

    public void SetEnabled(string pluginId, bool enabled, bool stopImmediately = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);
        _lifecycleGate.Wait();
        try
        {
            if (!enabled)
            {
                _budgetRecoveryPending.Remove(pluginId);
            }
            _registry.Mutate(data =>
            {
                if (data.Plugins.TryGetValue(pluginId, out PluginRegistryEntry? entry))
                {
                    data.Plugins[pluginId] = entry with { Enabled = enabled };
                }
            });
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (!enabled && stopImmediately)
        {
            _ = StopAsync(pluginId);
        }

        Changed?.Invoke();
    }

    public void ClearFaultDisable(string pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);
        _registry.Mutate(data =>
        {
            if (data.Plugins.TryGetValue(pluginId, out PluginRegistryEntry? entry))
            {
                data.Plugins[pluginId] = entry with { FaultDisabled = null };
            }
        });
        Changed?.Invoke();
    }

    public void Uninstall(string pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);
        ThrowIfBuiltIn(pluginId);
        lock (_controllers)
        {
            if (_controllers.TryGetValue(pluginId, out PluginRuntimeController? controller)
                && controller.State is PluginRuntimeState.Starting or PluginRuntimeState.Activating or PluginRuntimeState.Active or PluginRuntimeState.Stopping)
            {
                throw new InvalidOperationException("Use UninstallAsync to stop a running plugin before uninstalling.");
            }
        }

        if (!_lifecycleGate.Wait(0))
        {
            throw new InvalidOperationException("A plugin lifecycle operation is in progress; use UninstallAsync.");
        }
        try
        {
            UninstallStopped(pluginId);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task UninstallAsync(string pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);
        ThrowIfBuiltIn(pluginId);
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            PluginRuntimeController? controller;
            lock (_controllers)
            {
                _controllers.TryGetValue(pluginId, out controller);
            }

            // Keep an independent process handle: the controller currently discards its wait result.
            uint pid = controller?.WorkerPid ?? 0;
            using System.Diagnostics.Process? process = pid > 0
                ? System.Diagnostics.Process.GetProcessById(checked((int)pid)) : null;
            if (process is not null)
            {
                _ = process.Handle;
            }
            await StopLockedAsync(pluginId).ConfigureAwait(false);
            if (process is not null)
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            UninstallStopped(pluginId, process?.HasExited == true);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void UninstallStopped(string pluginId, bool exitConfirmed = false)
    {
        ThrowIfBuiltIn(pluginId);
        if (!_registry.Current.Plugins.TryGetValue(pluginId, out PluginRegistryEntry? entry))
        {
            return;
        }

        lock (_controllers)
        {
            if (_controllers.TryGetValue(pluginId, out PluginRuntimeController? controller)
                && (controller.WorkerPid != 0 || controller.State is PluginRuntimeState.Starting or PluginRuntimeState.Activating or PluginRuntimeState.Active or PluginRuntimeState.Stopping))
            {
                throw new InvalidOperationException("Plugin exit has not been confirmed; package retained.");
            }
            if (!exitConfirmed && (entry.FaultDisabled is { ExitConfirmed: false }
                || entry.LastAttempt is { EndedCleanly: null or false }
                    && !(entry.FaultDisabled is { ExitConfirmed: true } fault && fault.ActivationId == entry.LastAttempt.ActivationId)))
            {
                throw new InvalidOperationException("Plugin exit has not been confirmed; package retained.");
            }
        }

        // An embedded external pack (BES and friends) would be extracted again on the next
        // launch, so the removal itself has to be remembered. Official factory plugins never
        // reach this point: ThrowIfBuiltIn rejects them above.
        bool embeddedPack = entry.BuiltIn;
        DeletePluginFiles(pluginId, entry);
        _registry.Mutate(data =>
        {
            data.Plugins.Remove(pluginId);
            data.PendingNotices.RemoveAll(notice => string.Equals(notice.PluginId, pluginId, StringComparison.Ordinal));
            if (embeddedPack && !data.RemovedFactoryPlugins.Contains(pluginId, StringComparer.Ordinal))
            {
                data.RemovedFactoryPlugins.Add(pluginId);
            }
        });
        lock (_controllers)
        {
            _controllers.Remove(pluginId);
        }
        _startupRejections.TryRemove(pluginId, out _);
        Changed?.Invoke();
    }

    /// <summary>
    /// Removes everything the plugin owns on disk: package versions, private storage,
    /// per-activation scratch/output/snapshot folders, installer temp and its diagnostics
    /// log. Deletion is best effort — a file still held by another process is logged and
    /// skipped, because leaving the registry entry behind would resurrect a half-uninstalled
    /// plugin on the next launch.
    /// </summary>
    private void DeletePluginFiles(string pluginId, PluginRegistryEntry entry)
    {
        if (!IsPluginIdPathSegment(pluginId))
        {
            ProgramLog?.Invoke($"Refusing to delete plugin files for an unexpected plugin id '{pluginId}'.");
            return;
        }

        foreach (InstalledVersionRecord version in entry.InstalledVersions)
        {
            TryDeleteDirectory(version.Path);
        }

        TryDeleteDirectory(Path.Combine(_paths.InstalledRoot, pluginId));
        TryDeleteDirectory(Path.Combine(_paths.StorageRoot, pluginId));
        TryDeleteDirectory(Path.Combine(_paths.TempRoot, "WorkerScratch", pluginId));
        TryDeleteDirectory(Path.Combine(_paths.TempRoot, "HostOutput", pluginId));
        TryDeleteDirectory(Path.Combine(_paths.TempRoot, "HostSnapshots", pluginId));
        // The installer keeps its own scratch root per id; older layouts also used Temp/<id>.
        TryDeleteDirectory(_installer.GetTempRoot(pluginId));
        TryDeleteDirectory(Path.Combine(_paths.TempRoot, pluginId));
        TryDeleteFile(_paths.GetDiagnosticsFilePath(pluginId));
    }

    private static bool IsPluginIdPathSegment(string pluginId) =>
        pluginId.Length > 0
        && pluginId is not "." and not ".."
        && pluginId.IndexOfAny(['\\', '/', ':']) < 0
        && string.Equals(Path.GetFileName(pluginId), pluginId, StringComparison.Ordinal);

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProgramLog?.Invoke($"Could not remove plugin data '{path}': {exception.Message}");
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProgramLog?.Invoke($"Could not remove plugin file '{path}': {exception.Message}");
        }
    }

    private void EnsurePluginExitConfirmed(string pluginId)
    {
        PluginRegistryEntry entry = _registry.Current.Plugins[pluginId];
        lock (_controllers)
        {
            if (_controllers.TryGetValue(pluginId, out PluginRuntimeController? controller) &&
                (controller.WorkerPid != 0 || controller.State is PluginRuntimeState.Starting or PluginRuntimeState.Activating or PluginRuntimeState.Active or PluginRuntimeState.Stopping))
            {
                throw new InvalidOperationException("Plugin exit has not been confirmed; existing package retained.");
            }
        }
        if (entry.FaultDisabled is { ExitConfirmed: false } ||
            entry.LastAttempt is { EndedCleanly: null or false } &&
            !(entry.FaultDisabled is { ExitConfirmed: true } fault && fault.ActivationId == entry.LastAttempt.ActivationId))
        {
            throw new InvalidOperationException("Plugin exit has not been confirmed; existing package retained.");
        }
    }

    private static void ThrowIfBuiltIn(string pluginId)
    {
        // Only the official factory plugins are protected. A private/external plugin that was
        // packed into this executable (the BES runtime, for example) is flagged BuiltIn by
        // materialization but is still a normal uninstallable plugin.
        if (FactoryIds.Contains(pluginId, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("Built-in plugins ship with the app and cannot be uninstalled or replaced.");
        }
    }
}
