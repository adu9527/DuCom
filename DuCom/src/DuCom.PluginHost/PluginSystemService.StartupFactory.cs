using DuCom.Plugin;
using DuCom.PluginHost.Packages;
using DuCom.PluginHost.Registry;

namespace DuCom.PluginHost;

public sealed partial class PluginSystemService
{
    // Embedded packs are the only install source for factory plugins, so restoring an
    // uninstalled built-in reuses the same definitions used at startup.
    private IReadOnlyList<FactoryPackDefinition> _factoryPacks = [];

    public async Task InitializeAsync(IReadOnlyList<FactoryPackDefinition> factoryPacks)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        // Keep legacy AB records on disk for rollback, but never install or start them.
        _factoryPacks = factoryPacks.Where(pack => pack.PluginId != RetiredAbId).ToArray();
        _registry.Load();
        _budget.Start();
        PruneLegacyFactoryBackups();

        HashSet<string> removedFactoryPlugins = new(_registry.Current.RemovedFactoryPlugins, StringComparer.Ordinal);
        foreach (FactoryPackDefinition pack in _factoryPacks)
        {
            if (removedFactoryPlugins.Contains(pack.PluginId))
            {
                // Re-extracting here would silently undo the user's uninstall.
                ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' is uninstalled; skipping materialization.");
                continue;
            }

            MaterializeFactoryPack(pack);
            SelectUpdatedFactoryPack(pack);
            PruneSupersededFactoryVersions(pack);
        }

        ValidatePendingUpdatesBeforeStartup();

        RecoverStartupAttempts();

        foreach (PluginRegistryEntry entry in _registry.Current.Plugins.Values.Where(entry => entry.Enabled && entry.Id != RetiredAbId).ToList())
        {
            if (_registry.Current.SafeStartAllPlugins)
            {
                ProgramLog?.Invoke($"Safe start is active; '{entry.Id}' stays stopped this run.");
                continue;
            }

            if (entry.FaultDisabled is not null)
            {
                continue;
            }

            try
            {
                await StartRegisteredAsync(entry.Id).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                string reason = $"Plugin '{entry.Id}' could not be restored after startup: {exception.Message}";
                _startupRejections[entry.Id] = reason;
                ProgramLog?.Invoke(reason);
            }
        }

        await ConsumePendingNoticesAsync().ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>
    /// Re-installs factory packs the user uninstalled, using the embedded content of this
    /// host. Ids that already have a package are left alone, so a user-supplied dcpack that
    /// reuses a built-in id is never replaced silently.
    /// </summary>
    public async Task<int> RestoreRemovedFactoryPluginsAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            HashSet<string> removed = new(_registry.Current.RemovedFactoryPlugins, StringComparer.Ordinal);
            if (removed.Count == 0)
            {
                return 0;
            }

            List<FactoryPackDefinition> restorable = [.. _factoryPacks.Where(pack =>
                removed.Contains(pack.PluginId) && !_registry.Current.Plugins.ContainsKey(pack.PluginId))];
            if (restorable.Count == 0)
            {
                return 0;
            }

            HashSet<string> restoredIds = new(restorable.Select(pack => pack.PluginId), StringComparer.Ordinal);
            _registry.Mutate(data => data with
            {
                RemovedFactoryPlugins = [.. data.RemovedFactoryPlugins.Where(id => !restoredIds.Contains(id))],
            });

            foreach (FactoryPackDefinition pack in restorable)
            {
                MaterializeFactoryPack(pack);
                SelectUpdatedFactoryPack(pack);
                PruneSupersededFactoryVersions(pack);
                ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' restored from embedded content.");
            }

            Changed?.Invoke();
            return restorable.Count;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void SelectUpdatedFactoryPack(FactoryPackDefinition pack)
    {
        PluginRegistryEntry entry = _registry.Current.Plugins[pack.PluginId];
        InstalledVersionRecord? selected = entry.InstalledVersions.FirstOrDefault(version => version.Version == entry.SelectedVersion);
        if (selected?.Source != InstalledVersionRecord.SourceBuiltIn || entry.PendingUpdate is not null
            || !PluginManifestValidator.TryCompareSemVer(pack.Version, entry.SelectedVersion, out int comparison)
            || comparison <= 0) return;

        InstalledVersionRecord target = entry.InstalledVersions.Single(version => version.Version == pack.Version);
        PluginPackageInstaller.ValidateExtractedPackage(target.Path, _isOfficialNamespace, out PackageValidationResult validation);
        if (!validation.Accepted || validation.Manifest.Permissions.Except(entry.ApprovedPermissions, StringComparer.Ordinal).Any()) return;

        _registry.Mutate(data =>
        {
            data.Plugins[pack.PluginId] = data.Plugins[pack.PluginId] with { SelectedVersion = pack.Version };
        });
        ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' upgraded from {entry.SelectedVersion} to {pack.Version} before startup.");
    }

    /// <summary>
    /// A factory pack is the trust anchor for its plugin id. Versions imported from external
    /// dcpacks before the plugin became built-in (and superseded built-in versions) have no
    /// upgrade path once the embedded content is installed: the manager correctly refuses to
    /// uninstall a built-in plugin, so leftovers would be stuck forever. Once the embedded
    /// version is materialized and selected, remove every other installed version of the same
    /// plugin from disk and registry. Selection only moves to the embedded build under the
    /// same consent rules as <see cref="SelectUpdatedFactoryPack"/>; when those rules refuse
    /// (pending update, newer external build, new permissions), nothing is pruned and the
    /// user keeps full control.
    /// </summary>
    private void PruneSupersededFactoryVersions(FactoryPackDefinition pack)
    {
        PluginRegistryEntry entry = _registry.Current.Plugins[pack.PluginId];
        InstalledVersionRecord? selected = entry.InstalledVersions.FirstOrDefault(version => version.Version == entry.SelectedVersion);
        if (selected is null || entry.PendingUpdate is not null) return;

        bool selectedIsEmbedded = selected.Version == pack.Version;
        bool canTakeOverExternal = !selectedIsEmbedded
            && !string.Equals(selected.Source, InstalledVersionRecord.SourceBuiltIn, StringComparison.Ordinal)
            && PluginManifestValidator.TryCompareSemVer(pack.Version, entry.SelectedVersion, out int comparison)
            && comparison > 0;
        if (!selectedIsEmbedded)
        {
            if (!canTakeOverExternal) return;
            InstalledVersionRecord target = entry.InstalledVersions.Single(version => version.Version == pack.Version);
            PluginPackageInstaller.ValidateExtractedPackage(target.Path, _isOfficialNamespace, out PackageValidationResult validation);
            if (!validation.Accepted || validation.Manifest.Permissions.Except(entry.ApprovedPermissions, StringComparer.Ordinal).Any()) return;
        }

        string installedRoot = Path.GetFullPath(_paths.InstalledRoot) + Path.DirectorySeparatorChar;
        List<InstalledVersionRecord> removable = [];
        foreach (InstalledVersionRecord record in entry.InstalledVersions)
        {
            if (record.Version == pack.Version) continue;
            try
            {
                string full = Path.GetFullPath(record.Path);
                // Never touch anything outside the managed plugins root, even if a record
                // was pointed there by an older host or a hand-edited registry.
                if (!full.StartsWith(installedRoot, StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
                removable.Add(record);
            }
            catch (Exception exception)
            {
                ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' keeps version {record.Version}: {exception.Message}");
            }
        }
        if (removable.Count == 0) return;

        bool selectionMoves = removable.Any(record => record.Version == entry.SelectedVersion);
        _registry.Mutate(data =>
        {
            PluginRegistryEntry current = data.Plugins[pack.PluginId];
            data.Plugins[pack.PluginId] = current with
            {
                InstalledVersions = [.. current.InstalledVersions.Where(version => removable.All(record => record.Version != version.Version))],
                SelectedVersion = selectionMoves ? pack.Version : current.SelectedVersion,
            };
        });
        ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' pruned superseded version(s) {string.Join(", ", removable.Select(record => record.Version))}; selection is '{(selectionMoves ? pack.Version : entry.SelectedVersion)}'.");
    }

    private void ValidatePendingUpdatesBeforeStartup()
    {
        _registry.Mutate(data =>
        {
            foreach ((string id, PluginRegistryEntry entry) in data.Plugins.ToList())
            {
                if (id == RetiredAbId || entry.PendingUpdate is not { RequiresPermissionConsent: false } pending) continue;
                InstalledVersionRecord? target = entry.InstalledVersions.FirstOrDefault(version => version.Version == pending.Version);
                if (target is null)
                {
                    ProgramLog?.Invoke($"Pending update for '{id}' has no installed target; retaining {entry.SelectedVersion}.");
                    data.Plugins[id] = entry with { PendingUpdate = null };
                    continue;
                }

                try
                {
                    PluginPackageInstaller.ValidateExtractedPackage(target.Path, _isOfficialNamespace, out PackageValidationResult validation);
                    if (!validation.Accepted || !string.Equals(validation.Digest, pending.Digest, StringComparison.OrdinalIgnoreCase))
                    {
                        ProgramLog?.Invoke($"Pending update for '{id}' failed startup validation; retaining {entry.SelectedVersion}.");
                        data.Plugins[id] = entry with { PendingUpdate = null };
                        continue;
                    }

                    data.Plugins[id] = entry with { SelectedVersion = pending.Version, PendingUpdate = null };
                }
                catch (Exception exception)
                {
                    ProgramLog?.Invoke($"Pending update for '{id}' failed startup validation: {exception.Message}");
                    data.Plugins[id] = entry with { PendingUpdate = null };
                }
            }
            return data;
        });
    }

    private void RecoverStartupAttempts()
    {
        foreach ((string id, PluginRegistryEntry entry) in _registry.Current.Plugins.ToList())
        {
            if (id == RetiredAbId) continue;
            if (entry.LastAttempt is { EndedCleanly: null or false } attempt
                && !string.Equals(attempt.HostRunId, _registry.HostRunId, StringComparison.Ordinal))
            {
                _registry.Mutate(data =>
                {
                    if (data.Plugins.TryGetValue(id, out PluginRegistryEntry? current) && current.LastAttempt == attempt)
                    {
                        data.PendingNotices.RemoveAll(notice => notice.PluginId == id);
                        data.Plugins[id] = current with
                        {
                            // An unfinished attempt from an older host proves only that DuCom
                            // did not shut down cleanly. Preserve any real plugin fault, but do
                            // not fault-disable an otherwise enabled plugin because the host died.
                            LastAttempt = attempt with
                            {
                                EndedCleanly = false,
                                EndedUtc = attempt.EndedUtc ?? DateTime.UtcNow,
                                RecoveryNotified = true,
                            },
                        };
                    }

                    return data;
                });
                ProgramLog?.Invoke($"Recovered stale activation for '{id}'; persisted enabled state will be restored.");
            }
        }
    }

    /// <summary>
    /// Factory backups only exist as a crash window while swapping the installed directory;
    /// nothing ever reads them afterwards, so any leftovers from older host versions are
    /// unbounded garbage and are removed on startup.
    /// </summary>
    private void PruneLegacyFactoryBackups()
    {
        string backups = Path.Combine(_paths.InstalledRoot, "Backups");
        try
        {
            if (Directory.Exists(backups))
            {
                Directory.Delete(backups, recursive: true);
            }
        }
        catch (Exception exception)
        {
            ProgramLog?.Invoke($"Legacy factory backups could not be pruned: {exception.Message}");
        }
    }

    /// <summary>True when the selected version for this id came from a dcpack, not from us.</summary>
    private bool HasUserInstalledPackage(string pluginId) =>
        _registry.Current.Plugins.TryGetValue(pluginId, out PluginRegistryEntry? entry)
        && entry.InstalledVersions.FirstOrDefault(version => version.Version == entry.SelectedVersion)
            is { Source: not InstalledVersionRecord.SourceBuiltIn };

    private void MaterializeFactoryPack(FactoryPackDefinition pack)
    {
        ArgumentNullException.ThrowIfNull(pack);

        // A package the user installed for this id is authoritative. An embedded external pack
        // (the private BES runtime) is only a convenience installer and must not replace a real
        // dcpack install on the next launch. Official factory ids can never reach this state —
        // installing over them is rejected — so their embedded copy stays the trust anchor.
        if (HasUserInstalledPackage(pack.PluginId))
        {
            ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' skipped: a package installed by the user is selected.");
            return;
        }

        string targetDir = _installer.GetVersionDirectory(pack.PluginId, pack.Version);
        if (IsFactoryPackVerificationCurrent(pack, targetDir))
        {
            ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' {pack.Version} matches the verified install; skipping extraction and digest comparison.");
            return;
        }

        string staging = Path.Combine(_paths.InstalledRoot, "Staging", $"factory-{pack.PluginId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (FactoryPackFile file in pack.Files)
            {
                string destination = Path.GetFullPath(Path.Combine(staging, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Factory pack file '{file.RelativePath}' escapes the staging root.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using Stream source = file.OpenRead();
                using FileStream output = File.Create(destination);
                source.CopyTo(output);
            }

            PluginPackageInstaller.ValidateExtractedPackage(staging, _isOfficialNamespace, out PackageValidationResult result);
            if (!result.Accepted
                || !string.Equals(result.Manifest.Id, pack.PluginId, StringComparison.Ordinal)
                || !string.Equals(result.Manifest.Version, pack.Version, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Factory pack '{pack.PluginId}' {pack.Version} failed validation or identity check: {string.Join("; ", result.Errors)}");
            }

            // Only the current embedded bytes are a trust anchor, never the installed directory
            // or its legacy digest. Same-version rebuilds must go through this comparison too.
            try
            {
                PluginPackageInstaller.ValidateExtractedPackage(targetDir, _isOfficialNamespace, out PackageValidationResult existing);
                if (existing.Accepted
                    && string.Equals(existing.Digest, result.Digest, StringComparison.OrdinalIgnoreCase)
                    && _registry.Current.Plugins.TryGetValue(pack.PluginId, out PluginRegistryEntry? registered)
                    && registered.InstalledVersions.Any(v => v.Version == pack.Version
                        && string.Equals(v.Path, targetDir, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(v.Digest, result.Digest, StringComparison.OrdinalIgnoreCase)))
                {
                    RememberFactoryVerification(pack, targetDir);
                    return;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            string? backup = null;
            if (Directory.Exists(targetDir))
            {
                backup = Path.Combine(_paths.InstalledRoot, "Backups", $"factory-{pack.PluginId}-{pack.Version}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                Directory.Move(targetDir, backup);
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
                Directory.Move(staging, targetDir);
            }
            catch
            {
                if (backup is not null) Directory.Move(backup, targetDir);
                throw;
            }
            string digest = result.Digest;
            _registry.Mutate(data =>
            {
                PluginRegistryEntry entry = data.Plugins.TryGetValue(pack.PluginId, out PluginRegistryEntry? existing) ? existing : new PluginRegistryEntry { Id = pack.PluginId };
                List<InstalledVersionRecord> versions = [.. entry.InstalledVersions.Where(v => v.Version != pack.Version)];
                versions.Add(new InstalledVersionRecord
                {
                    Version = pack.Version,
                    Path = targetDir,
                    Digest = digest,
                    InstalledAtUtc = DateTime.UtcNow,
                    Source = InstalledVersionRecord.SourceBuiltIn,
                });
                data.Plugins[pack.PluginId] = entry with
                {
                    InstalledVersions = versions,
                    SelectedVersion = entry.SelectedVersion.Length == 0 ? pack.Version : entry.SelectedVersion,
                    BuiltIn = true,
                    // Built-in plugins are installed for everyone but only the ones that shape
                    // the main window start on their own. The rest wait for an explicit opt-in,
                    // both to keep the idle memory baseline low and to make the cost of each
                    // plugin a conscious choice. Existing entries keep whatever the user chose.
                    Enabled = entry.InstalledVersions.Count == 0
                        ? IsEnabledOnFirstInstall(pack.PluginId)
                        : entry.Enabled,
                    // An empty grant list is an explicit valid decision. Only a newly created
                    // factory entry receives the version's factory-approved initial grants.
                    ApprovedPermissions = entry.InstalledVersions.Count == 0 ? [.. result.Manifest.Permissions] : entry.ApprovedPermissions,
                };
            });
            ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' {pack.Version} materialized from embedded content; digest={digest}; staleBackupRemoved={backup is not null}.");
            RememberFactoryVerification(pack, targetDir);
            // The backup only guards the directory swap above; once the new content and the
            // registry record are in place it has no reader and must not accumulate.
            if (backup is not null)
            {
                try
                {
                    Directory.Delete(backup, recursive: true);
                    // Remove the now-empty parent so no empty Backups shell is left behind;
                    // while other packs are mid-swap this throws and is safely ignored.
                    Directory.Delete(Path.GetDirectoryName(backup)!);
                }
                catch (Exception) { /* startup pruning retries later */ }
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Startup verification compares the embedded bytes against the installed directory by
    /// extracting a staging copy and hashing both trees, which costs tens of megabytes of IO
    /// on every launch. A recorded verification for the same host build and pack version with
    /// an unchanged file set is enough to skip that work; anything that looks different falls
    /// back to the full comparison.
    /// </summary>
    private bool IsFactoryPackVerificationCurrent(FactoryPackDefinition pack, string targetDir)
    {
        string appStamp = FactoryPackAppStamp();
        if (appStamp.Length == 0) return false;
        if (!_registry.Current.Plugins.TryGetValue(pack.PluginId, out PluginRegistryEntry? entry)) return false;
        FactoryVerificationRecord? verified = entry.FactoryVerification;
        if (verified is null
            || !string.Equals(verified.AppStamp, appStamp, StringComparison.Ordinal)
            || !string.Equals(verified.Version, pack.Version, StringComparison.Ordinal))
        {
            return false;
        }

        // Periodic re-verification catches silent corruption that keeps sizes and timestamps.
        if (DateTime.UtcNow - verified.VerifiedAtUtc >= FactoryVerificationLifetime) return false;
        if (!Directory.Exists(targetDir)) return false;
        if (!entry.InstalledVersions.Any(version => string.Equals(version.Version, pack.Version, StringComparison.Ordinal)
                && string.Equals(version.Path, targetDir, StringComparison.OrdinalIgnoreCase)
                && version.Digest.Length > 0))
        {
            return false;
        }

        return MeasureDirectory(targetDir) is { } measured
            && measured.Count == verified.FileCount
            && measured.TotalBytes == verified.TotalBytes
            && measured.NewestWriteUtc == verified.NewestFileWriteUtc;
    }

    private void RememberFactoryVerification(FactoryPackDefinition pack, string targetDir)
    {
        string appStamp = FactoryPackAppStamp();
        if (appStamp.Length == 0) return;
        if (MeasureDirectory(targetDir) is not { } measured) return;
        try
        {
            _registry.Mutate(data =>
            {
                if (!data.Plugins.TryGetValue(pack.PluginId, out PluginRegistryEntry? entry)) return data;
                data.Plugins[pack.PluginId] = entry with
                {
                    FactoryVerification = new FactoryVerificationRecord
                    {
                        Version = pack.Version,
                        AppStamp = appStamp,
                        FileCount = measured.Count,
                        TotalBytes = measured.TotalBytes,
                        NewestFileWriteUtc = measured.NewestWriteUtc,
                        VerifiedAtUtc = DateTime.UtcNow,
                    },
                };
                return data;
            });
        }
        catch (Exception exception)
        {
            ProgramLog?.Invoke($"Factory pack '{pack.PluginId}' verification stamp could not be recorded: {exception.Message}");
        }
    }

    /// <summary>Host build identity: a rebuilt executable invalidates every recorded verification.</summary>
    private static string FactoryPackAppStamp()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return string.Empty;
        try
        {
            FileInfo executable = new(path);
            return executable.Exists
                ? $"{executable.Length}|{executable.LastWriteTimeUtc.Ticks}"
                : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return string.Empty;
        }
    }

    private static (int Count, long TotalBytes, DateTime NewestWriteUtc)? MeasureDirectory(string directory)
    {
        try
        {
            int count = 0;
            long total = 0;
            DateTime newest = DateTime.MinValue;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                FileInfo info = new(file);
                count++;
                total += info.Length;
                if (info.LastWriteTimeUtc > newest) newest = info.LastWriteTimeUtc;
            }

            return (count, total, newest);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Built-in plugins that stay installed but off on first run. The background image and
    /// the stopwatch define the empty workspace and start on their own; the following are
    /// opt-in so the idle baseline stays small and their memory cost is a conscious choice.
    /// Any other factory or third-party pack keeps the historical default-on behavior.
    /// </summary>
    internal static bool IsEnabledOnFirstInstall(string pluginId) =>
        pluginId is not ("com.ducom.ab-toolchain"
            or "com.ducom.log-package"
            or "com.ducom.checksum"
            or "com.ducom.production"
            or "com.ducom.crc"
            or "com.ducom.audio");
}
