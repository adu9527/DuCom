using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using DuCom.Automation;
using DuCom.Plugin;
using DuCom.PluginHost;
using DuCom.PluginHost.Core;
using DuCom.PluginHost.Packages;
using DuCom.Services.Plugins;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddPluginCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("plugin.list", "plugin list", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return Reply.Ok(request, new
            {
                plugins = system.Service.BuildManagerRows()
                    .OrderBy(row => row.Id, StringComparer.Ordinal)
                    .Select(PluginDto).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("plugin.menus", "plugin menus", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return Reply.Ok(request, new
            {
                menus = system.Ui.BuildMenuEntries()
                    .OrderBy(entry => entry.PluginId, StringComparer.Ordinal)
                    .ThenBy(entry => entry.CommandId, StringComparer.Ordinal)
                    .Select(entry => new
                    {
                        pluginId = entry.PluginId,
                        commandId = entry.CommandId,
                        pageId = entry.PageId,
                    }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("plugin.pending", "plugin pending", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return Reply.Ok(request, new
            {
                pending = system.Service.BuildManagerRows()
                    .Where(row => row.PendingUpdate)
                    .OrderBy(row => row.Id, StringComparer.Ordinal)
                    .Select(row => new
                    {
                        pluginId = row.Id,
                        version = row.PendingUpdateVersion,
                    }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("plugin.enable", "plugin enable <pluginId>", request =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!HasPluginRow(system, pluginId)) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            return StartControlJob(request, "plugin.enable", async token =>
            {
                try
                {
                    if (system.Service.SafeStartAllPlugins) return JobResult.Failure("PLUGIN_SAFE_START_ACTIVE");
                    PluginManagerRow? row = FindPluginRow(system, pluginId);
                    if (row is null) return JobResult.Failure("PLUGIN_NOT_FOUND");
                    if (row.State == PluginRuntimeState.FaultDisabled) return JobResult.Failure("PLUGIN_FAULT_DISABLED");
                    if (row.IsActive) return JobResult.Success(new { pluginId, row = PluginDto(row) });
                    system.Service.SetEnabled(pluginId, true, stopImmediately: false);
                    PluginStartOutcome outcome = await system.Service.StartRegisteredWithOutcomeAsync(pluginId);
                    return outcome is PluginStartOutcome.Started or PluginStartOutcome.AlreadyActive
                        ? JobResult.Success(new { pluginId, row = PluginDto(FindPluginRow(system, pluginId)) })
                        : JobResult.Failure(outcome == PluginStartOutcome.BudgetDeferred
                            ? "PLUGIN_BUDGET_DEFERRED" : "PLUGIN_START_FAILED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.disable", "plugin disable <pluginId>", request =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!HasPluginRow(system, pluginId)) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            return StartControlJob(request, "plugin.disable", async token =>
            {
                try
                {
                    system.Service.SetEnabled(pluginId, false, stopImmediately: false);
                    await system.Service.StopAsync(pluginId).WaitAsync(token);
                    return JobResult.Success(new { pluginId, enabled = false });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_STOP_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.restart", "plugin restart <pluginId>", request =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!HasPluginRow(system, pluginId)) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            return StartControlJob(request, "plugin.restart", async token =>
            {
                try
                {
                    if (system.Service.SafeStartAllPlugins) return JobResult.Failure("PLUGIN_SAFE_START_ACTIVE");
                    PluginManagerRow? row = FindPluginRow(system, pluginId);
                    if (row is null) return JobResult.Failure("PLUGIN_NOT_FOUND");
                    if (row.State == PluginRuntimeState.FaultDisabled) return JobResult.Failure("PLUGIN_FAULT_DISABLED");
                    if (row.IsActive) await system.Service.StopAsync(pluginId).WaitAsync(token);
                    system.Service.SetEnabled(pluginId, true, stopImmediately: false);
                    PluginStartOutcome outcome = await system.Service.StartRegisteredWithOutcomeAsync(pluginId).WaitAsync(token);
                    return outcome is PluginStartOutcome.Started or PluginStartOutcome.AlreadyActive
                        ? JobResult.Success(new { pluginId, restarted = true, row = PluginDto(FindPluginRow(system, pluginId)) })
                        : JobResult.Failure(outcome == PluginStartOutcome.BudgetDeferred
                            ? "PLUGIN_BUDGET_DEFERRED" : "PLUGIN_START_FAILED");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_RESTART_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.retry", "plugin retry <pluginId>", request =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!HasPluginRow(system, pluginId)) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            return StartControlJob(request, "plugin.retry", async token =>
            {
                try
                {
                    if (system.Service.SafeStartAllPlugins) return JobResult.Failure("PLUGIN_SAFE_START_ACTIVE");
                    PluginManagerRow? row = FindPluginRow(system, pluginId);
                    if (row is null) return JobResult.Failure("PLUGIN_NOT_FOUND");
                    if (row.State is not (PluginRuntimeState.FaultDisabled or PluginRuntimeState.Rejected))
                        return JobResult.Failure("PLUGIN_NOT_FAULTED");
                    system.Service.ClearFaultDisable(pluginId);
                    if (row.IsActive) await system.Service.StopAsync(pluginId).WaitAsync(token);
                    system.Service.SetEnabled(pluginId, true, stopImmediately: false);
                    PluginStartOutcome outcome = await system.Service.StartRegisteredWithOutcomeAsync(pluginId).WaitAsync(token);
                    return outcome is PluginStartOutcome.Started or PluginStartOutcome.AlreadyActive
                        ? JobResult.Success(new { pluginId, retried = true, row = PluginDto(FindPluginRow(system, pluginId)) })
                        : JobResult.Failure(outcome == PluginStartOutcome.BudgetDeferred
                            ? "PLUGIN_BUDGET_DEFERRED" : "PLUGIN_START_FAILED");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_RETRY_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.uninstall", "plugin uninstall <pluginId>", request =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            PluginManagerRow? row = FindPluginRow(system, pluginId);
            if (row is null) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            if (!row.CanUninstall) return Reply.Error(request, "PLUGIN_BUILT_IN");
            return StartControlJob(request, "plugin.uninstall", async token =>
            {
                try
                {
                    await system.Service.UninstallAsync(pluginId).WaitAsync(token);
                    system.ForgetPluginState(pluginId);
                    return JobResult.Success(new { pluginId, uninstalled = true });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_UNINSTALL_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_UNINSTALL_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.install", "plugin install <dcpackPath>", request =>
        {
            if (request.Arguments is not [string pathText] || !TryNormalizeExistingFile(pathText, out string path) ||
                !Path.GetExtension(path).Equals(".dcpack", StringComparison.OrdinalIgnoreCase))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return StartControlJob(request, "plugin.install", async token =>
            {
                try
                {
                    PackageValidationResult inspected = system.Service.InspectPack(path);
                    if (!inspected.Accepted) return JobResult.Failure("PLUGIN_PACKAGE_REJECTED");
                    string pluginId = inspected.Manifest.Id;
                    string version = inspected.Manifest.Version;
                    bool existing = system.Service.Registry.Current.Plugins.TryGetValue(pluginId, out var entry);
                    if (existing && entry is not null)
                    {
                        if (string.Equals(entry.SelectedVersion, version, StringComparison.Ordinal))
                        {
                            PackageValidationResult replaced = await system.Service.ReplaceSameVersionAsync(path, inspected.Digest).WaitAsync(token);
                            return replaced.Accepted
                                ? JobResult.Success(new { pluginId, version, replaced = true })
                                : JobResult.Failure("PLUGIN_PACKAGE_REJECTED");
                        }
                        if (!system.Service.StageUpdate(path, inspected.Digest, approveNewPermissions: true))
                            return JobResult.Failure("PLUGIN_UPDATE_FAILED");
                        return JobResult.Success(new { pluginId, version, staged = true, requiresRestart = true });
                    }
                    PackageValidationResult installed = system.Service.InstallPack(path, inspected.Digest);
                    if (!installed.Accepted) return JobResult.Failure("PLUGIN_PACKAGE_REJECTED");
                    system.Service.SetEnabled(pluginId, true, stopImmediately: false);
                    bool started = await system.Service.StartRegisteredAsync(pluginId).WaitAsync(token);
                    return JobResult.Success(new
                    {
                        pluginId,
                        version = installed.Manifest.Version,
                        installed = true,
                        started,
                        row = PluginDto(FindPluginRow(system, pluginId)),
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_INSTALL_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_INSTALL_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.enable-all", "plugin enable-all", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return StartControlJob(request, "plugin.enable-all", async token =>
            {
                try
                {
                    if (system.Service.SafeStartAllPlugins) return JobResult.Failure("PLUGIN_SAFE_START_ACTIVE");
                    int alreadyActive = 0, started = 0, deferred = 0, failed = 0;
                    foreach (PluginManagerRow row in system.Service.BuildManagerRows().OrderBy(item => item.Id, StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        PluginManagerRow? current = FindPluginRow(system, row.Id);
                        if (current?.IsActive == true) { alreadyActive++; continue; }
                        if (current?.State == PluginRuntimeState.FaultDisabled) system.Service.ClearFaultDisable(row.Id);
                        system.Service.SetEnabled(row.Id, true, stopImmediately: false);
                        PluginStartOutcome outcome = await system.Service.StartRegisteredWithOutcomeAsync(row.Id).WaitAsync(token);
                        switch (outcome)
                        {
                            case PluginStartOutcome.AlreadyActive: alreadyActive++; break;
                            case PluginStartOutcome.Started: started++; break;
                            case PluginStartOutcome.BudgetDeferred: deferred++; break;
                            default: failed++; break;
                        }
                    }
                    return JobResult.Success(new { alreadyActive, started, deferred, failed });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_BATCH_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.disable-all", "plugin disable-all", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return StartControlJob(request, "plugin.disable-all", async token =>
            {
                try
                {
                    int stopped = 0, failed = 0;
                    foreach (PluginManagerRow row in system.Service.BuildManagerRows().OrderBy(item => item.Id, StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        system.Service.SetEnabled(row.Id, false, stopImmediately: false);
                        try { await system.Service.StopAsync(row.Id).WaitAsync(token); stopped++; }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception exception) when (exception is not OutOfMemoryException) { failed++; }
                    }
                    return JobResult.Success(new { stopped, failed });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_BATCH_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.restore-embedded", "plugin restore-embedded", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            return StartControlJob(request, "plugin.restore-embedded", async token =>
            {
                try
                {
                    int restored = await system.Service.RestoreRemovedFactoryPluginsAsync().WaitAsync(token);
                    return JobResult.Success(new { restored });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_RESTORE_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_OPERATION_FAILED");
                }
            });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("plugin.open", "plugin open <pluginId>", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not [string pluginId] || !IsPluginIdSyntax(pluginId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            PluginPublishedActivation? activation = system.Ui.Activations
                .FirstOrDefault(candidate => string.Equals(candidate.PluginId, pluginId, StringComparison.Ordinal));
            if (activation is null) return Reply.Error(request, "PLUGIN_NOT_ACTIVE");
            ToolPageContribution? page = activation.ToolPages.Count > 0 ? activation.ToolPages[0] : null;
            if (page is null) return Reply.Error(request, "PLUGIN_NO_PAGE");
            PluginRuntimeController? controller = system.Service.GetOrCreateController(pluginId);
            if (controller is null || !controller.IsActive) return Reply.Error(request, "PLUGIN_NOT_ACTIVE");
            try { await InvokePluginCommandForManagerAsync(pluginId, "open", new Dictionary<string, string>()).WaitAsync(token); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { }
            system.Ui.OpenToolPage(pluginId, page.ContributionId,
                (commandId, values) => InvokePluginCommandForManagerAsync(pluginId, commandId, values));
            return Reply.Ok(request, new { opened = true, pluginId, pageId = page.ContributionId });
        }));

        specs.Add(new CommandSpec("plugin.apply-restart", "plugin apply-restart", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!system.Service.BuildManagerRows().Any(row => row.PendingUpdate))
                return Reply.Error(request, "NO_PENDING_UPDATES");
            DispatcherTimer timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(750) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                try
                {
                    (bool succeeded, string message) = await system.ApplyAndRestartAsync(
                        async () => await Workspace.CloseAllSessionsForRestartAsync(),
                        () => { SaveSettingsNow(); return Task.CompletedTask; },
                        async () =>
                        {
                            string executable = Environment.ProcessPath ??
                                throw new InvalidOperationException("Cannot determine the current executable path.");
                            Process.Start(new ProcessStartInfo(executable, $"--wait-parent {Environment.ProcessId}")
                            {
                                UseShellExecute = true,
                            });
                            if (Application.Current is App app) await app.PrepareShutdownAsync();
                            Application.Current.Shutdown(0);
                        });
                    if (!succeeded) Program.DiagnosticLog?.Warning($"CLI plugin apply-restart failed: {message}");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Program.DiagnosticLog?.Warning("CLI plugin apply-restart failed.", exception);
                }
            };
            timer.Start();
            return Reply.Ok(request, new { accepted = true, restarting = true });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("plugin.invoke", "plugin invoke <pluginId> <commandId> [key=value...]", request =>
        {
            if (request.Arguments.Length < 2 || request.Arguments.Length > 34 ||
                !IsPluginIdSyntax(request.Arguments[0]) || !IsPluginIdSyntax(request.Arguments[1]))
                return Reply.Error(request, "INVALID_ARGUMENT");
            string pluginId = request.Arguments[0];
            string commandId = request.Arguments[1];
            Dictionary<string, string> values = new(StringComparer.Ordinal);
            for (int index = 2; index < request.Arguments.Length; index++)
            {
                string tokenText = request.Arguments[index];
                int separator = tokenText.IndexOf('=');
                if (separator <= 0 || separator == tokenText.Length - 1) return Reply.Error(request, "INVALID_ARGUMENT");
                string key = tokenText[..separator];
                string value = tokenText[(separator + 1)..];
                if (!IsPluginIdSyntax(key) || value.Length > 4096 || values.ContainsKey(key)) return Reply.Error(request, "INVALID_ARGUMENT");
                values.Add(key, value);
            }
            if (values.Values.Sum(value => value.Length) > 16 * 1024) return Reply.Error(request, "INVALID_ARGUMENT");
            if (PluginSystem is not { } system) return Reply.Error(request, "PLUGIN_HOST_UNAVAILABLE");
            if (!HasPluginRow(system, pluginId)) return Reply.Error(request, "PLUGIN_NOT_FOUND");
            return StartControlJob(request, "plugin.invoke", async token =>
            {
                try
                {
                    PluginRuntimeController? controller = system.Service.GetOrCreateController(pluginId);
                    if (controller is null || !controller.IsActive) return JobResult.Failure("PLUGIN_NOT_ACTIVE");
                    if (controller.Published is null && system.Ui.Activations.All(activation => activation.PluginId != pluginId))
                        return JobResult.Failure("PLUGIN_NOT_PUBLISHED");
                    bool accepted = string.Equals(commandId, "stop", StringComparison.Ordinal)
                        ? await controller.NotifyPriorityCommandAsync(commandId, values).WaitAsync(token)
                        : await controller.InvokeCommandAsync(commandId, values).WaitAsync(token);
                    return accepted
                        ? JobResult.Success(new { pluginId, commandId, accepted = true })
                        : JobResult.Failure("PLUGIN_COMMAND_FAILED");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Unknown("PLUGIN_COMMAND_UNCONFIRMED");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return JobResult.Failure("PLUGIN_COMMAND_FAILED");
                }
            }, timeout: TimeSpan.FromSeconds(30));
        }, CommandAccess.Write));
    }

    private static bool IsPluginIdSyntax(string value) =>
        value.Length is >= 1 and <= 128 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');

    private static PluginManagerRow? FindPluginRow(PluginSystemHost system, string pluginId) =>
        system.Service.BuildManagerRows().FirstOrDefault(row => string.Equals(row.Id, pluginId, StringComparison.Ordinal));

    private static bool HasPluginRow(PluginSystemHost system, string pluginId) => FindPluginRow(system, pluginId) is not null;

    private static object PluginDto(PluginManagerRow? row) => row is null ? new { } : new
    {
        id = row.Id,
        name = row.Name,
        version = row.Version,
        state = row.State.ToString(),
        enabled = row.Enabled,
        active = row.IsActive,
        pendingUpdate = row.PendingUpdate,
        builtIn = row.IsBuiltIn,
        canUninstall = row.CanUninstall,
        hasFault = row.HasFaultReason,
    };
}
