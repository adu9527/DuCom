using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using DuCom.Automation;
using DuCom.Core.Diagnostics;
using DuCom.Core.Persistence;
using DuCom.Core.Processes;
using DuCom.Core.Telnet;
using DuCom.Services;
using DuCom.Services.Shortcuts;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddToolCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        AddShortcutCommandSpecs(specs);
        AddHistoryCommandSpecs(specs);
        AddTelnetCommandSpecs(specs, asyncCommands);
        AddMonitorWatchdogCommandSpecs(specs, asyncCommands);
        AddVirtualPortCommandSpecs(specs, asyncCommands);
    }

    private void AddShortcutCommandSpecs(List<CommandSpec> specs)
    {
        specs.Add(new CommandSpec("shortcut.list", "shortcut list", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, new
            {
                shortcuts = ShortcutManager.Definitions
                    .OrderBy(definition => definition.ActionId, StringComparer.Ordinal)
                    .Select(definition => new
                    {
                        actionId = definition.ActionId,
                        gesture = definition.GestureText,
                        defaultGesture = definition.DefaultGestureText,
                        enabled = definition.IsEnabled,
                        hasConflict = definition.HasConflict,
                    }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("shortcut.set", "shortcut set <actionId> <gesture|->", request =>
        {
            if (request.Arguments is not [string actionId, string gestureText])
                return Reply.Error(request, "INVALID_ARGUMENT");
            ShortcutDefinition? definition = ShortcutManager.GetDefinition(actionId);
            if (definition is null) return Reply.Error(request, "ACTION_NOT_FOUND");
            ShortcutKeyGesture? gesture = gestureText is "" or "-" ? null : ShortcutKeyGesture.Parse(gestureText);
            if (gestureText is not "" and not "-" && (gesture is null || gesture.IsModifierOnly))
                return Reply.Error(request, "INVALID_GESTURE");
            ShortcutKeyGesture? previous = definition.Gesture;
            ShortcutConflictResult result = ShortcutManager.SetGesture(actionId, gesture);
            if (!result.IsValid)
            {
                ShortcutManager.SetGesture(actionId, previous);
                return Reply.Error(request, "SHORTCUT_CONFLICT");
            }
            if (!SaveShortcutsOrRollback(() => ShortcutManager.SetGesture(actionId, previous)))
                return Reply.Error(request, "SAVE_FAILED");
            RefreshShortcutRowsFromManager();
            return Reply.Ok(request, ShortcutDto(definition));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("shortcut.enable", "shortcut enable <actionId> <on|off>", request =>
        {
            if (request.Arguments is not [string actionId, string state] || state is not ("on" or "off"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            ShortcutDefinition? definition = ShortcutManager.GetDefinition(actionId);
            if (definition is null) return Reply.Error(request, "ACTION_NOT_FOUND");
            bool previous = definition.IsEnabled;
            bool next = state == "on";
            if (previous != next)
            {
                ShortcutManager.SetEnabled(actionId, next);
                if (!SaveShortcutsOrRollback(() => ShortcutManager.SetEnabled(actionId, previous)))
                    return Reply.Error(request, "SAVE_FAILED");
                RefreshShortcutRowsFromManager();
            }
            return Reply.Ok(request, ShortcutDto(definition));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("shortcut.reset", "shortcut reset <actionId>", request =>
        {
            if (request.Arguments is not [string actionId]) return Reply.Error(request, "INVALID_ARGUMENT");
            ShortcutDefinition? definition = ShortcutManager.GetDefinition(actionId);
            if (definition is null) return Reply.Error(request, "ACTION_NOT_FOUND");
            ShortcutKeyGesture? previous = definition.Gesture;
            bool previousEnabled = definition.IsEnabled;
            ShortcutManager.ResetToDefault(actionId);
            if (!SaveShortcutsOrRollback(() =>
                {
                    ShortcutManager.SetGesture(actionId, previous);
                    ShortcutManager.SetEnabled(actionId, previousEnabled);
                }))
                return Reply.Error(request, "SAVE_FAILED");
            RefreshShortcutRowsFromManager();
            return Reply.Ok(request, ShortcutDto(definition));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("shortcut.reset-all", "shortcut reset-all", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            Dictionary<string, (ShortcutKeyGesture? Gesture, bool Enabled)> previous = ShortcutManager.Definitions
                .ToDictionary(definition => definition.ActionId,
                    definition => (definition.Gesture, definition.IsEnabled), StringComparer.OrdinalIgnoreCase);
            ShortcutManager.ResetAllToDefaults();
            if (!SaveShortcutsOrRollback(() =>
                {
                    foreach ((string actionId, (ShortcutKeyGesture? gesture, bool enabled)) in previous)
                    {
                        ShortcutManager.SetGesture(actionId, gesture);
                        ShortcutManager.SetEnabled(actionId, enabled);
                    }
                }))
                return Reply.Error(request, "SAVE_FAILED");
            RefreshShortcutRowsFromManager();
            return Reply.Ok(request, new { reset = true, count = ShortcutManager.Definitions.Count });
        }, CommandAccess.Write));
    }

    private bool SaveShortcutsOrRollback(Action rollback)
    {
        try
        {
            ShortcutManager.Save(ShortcutsFilePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            rollback();
            Program.DiagnosticLog?.Warning("Failed to save shortcuts through CLI.", exception);
            return false;
        }
    }

    private void RefreshShortcutRowsFromManager() => ShortcutsSettings.RefreshAfterExternalChange();

    private static object ShortcutDto(ShortcutDefinition definition) => new
    {
        actionId = definition.ActionId,
        gesture = definition.GestureText,
        defaultGesture = definition.DefaultGestureText,
        enabled = definition.IsEnabled,
        hasConflict = definition.HasConflict,
    };

    private void AddHistoryCommandSpecs(List<CommandSpec> specs)
    {
        specs.Add(new CommandSpec("history.list", "history list [query]", request =>
        {
            if (request.Arguments.Length > 1) return Reply.Error(request, "INVALID_ARGUMENT");
            string? query = request.Arguments.Length == 1 ? request.Arguments[0] : null;
            IReadOnlyList<string> entries = query is null ? SendHistoryEntries : SearchSendHistoryEntries(query);
            return Reply.Ok(request, new { entries = entries.ToArray() });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("history.use", "history use COMn [left|right] <entry>", request =>
        {
            if (request.Arguments.Length is < 2 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            if (!SerialSnapshotCommands.TryParsePort(request.Arguments[0], out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            SerialSnapshotPane? pane = null;
            if (request.Arguments.Length == 3)
            {
                if (request.Arguments[1] is not ("left" or "right")) return Reply.Error(request, "INVALID_ARGUMENT");
                pane = ParsePane(request.Arguments[1]);
            }
            string entry = request.Arguments[^1];
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, pane);
            if (session is null) return Reply.Error(request, error!);
            session.SendText = entry;
            return Reply.Ok(request, new { port, pane = PaneName(session), used = true });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("history.delete", "history delete <entry>", request =>
        {
            if (request.Arguments is not [string entry]) return Reply.Error(request, "INVALID_ARGUMENT");
            DeleteSendHistoryEntry(entry);
            return Reply.Ok(request, new { deleted = true, remaining = SendHistoryEntries.Count });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("history.clear", "history clear", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            ClearSendHistory();
            return Reply.Ok(request, new { cleared = true });
        }, CommandAccess.Write));
    }

    private void AddTelnetCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("telnet.status", "telnet status", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, TelnetStatus());
        }, CommandAccess.ReadOnly));

        asyncCommands.Add(new AsyncCommand("telnet.start", "telnet start [password]", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments.Length > 1) return Reply.Error(request, "INVALID_ARGUMENT");
            if (Telnet.IsRunning) return Reply.Ok(request, TelnetStatus());
            if (TelnetAllowRemote && !TelnetAuthenticationEnabled)
                return Reply.Error(request, "TELNET_AUTH_REQUIRED");
            string password = request.Arguments.Length == 1 ? request.Arguments[0] : string.Empty;
            if (TelnetAuthenticationEnabled && string.IsNullOrEmpty(password))
                return Reply.Error(request, "TELNET_CREDENTIALS_REQUIRED");
            try
            {
                Telnet.ConfigureAuthentication(new TelnetAuthenticationOptions(
                    TelnetAuthenticationEnabled, TelnetUsername.Trim(), password));
                Telnet.Start(new TelnetListenOptions(TelnetPort, TelnetAllowRemote, TelnetAuthenticationEnabled));
            }
            catch (ArgumentException)
            {
                return Reply.Error(request, "TELNET_CREDENTIALS_REQUIRED");
            }
            catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
            {
                return Reply.Error(request, "TELNET_START_FAILED");
            }
            return Reply.Ok(request, TelnetStatus());
        }));

        asyncCommands.Add(new AsyncCommand("telnet.stop", "telnet stop", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (Telnet.IsRunning) await Telnet.StopAsync().WaitAsync(token);
            return Reply.Ok(request, TelnetStatus());
        }));

        asyncCommands.Add(new AsyncCommand("telnet.bind", "telnet bind COMn", CommandAccess.Write, (request, token) =>
        {
            if (request.Arguments is not [string portText] ||
                !SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
            if (!IsControlPortVisible(port)) return Task.FromResult(Reply.Error(request, "PORT_NOT_FOUND"));
            (SessionViewModel? session, string? error) = ResolveControlSession(port, null);
            if (session is null) return Task.FromResult(Reply.Error(request, error!));
            if (!session.IsOpen) return Task.FromResult(Reply.Error(request, "SESSION_NOT_OPEN"));
            if (!Telnet.IsRunning) return Task.FromResult(Reply.Error(request, "TELNET_NOT_RUNNING"));
            try
            {
                Telnet.Bind(port);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                return Task.FromResult(Reply.Error(request, "TELNET_BIND_FAILED"));
            }
            return Task.FromResult(Reply.Ok(request, TelnetStatus()));
        }));

        specs.Add(new CommandSpec("telnet.unbind", "telnet unbind", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (Telnet.IsBound) Telnet.Unbind();
            return Reply.Ok(request, TelnetStatus());
        }, CommandAccess.Write));
    }

    private object TelnetStatus() => new
    {
        running = Telnet.IsRunning,
        boundPort = Telnet.BoundPortName,
        clientCount = Telnet.ClientCount,
        listenAddress = Telnet.LocalEndPoint,
    };

    private void AddMonitorWatchdogCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("monitor.rules-list", "monitor rules-list", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, new
            {
                rules = VariableMonitor.Rules.OrderBy(rule => rule.Order).Select(rule => new
                {
                    id = rule.Id.ToString("D"),
                    name = rule.Name,
                    pattern = rule.Pattern,
                    port = rule.PortName,
                    enabled = rule.IsEnabled,
                    unit = rule.Unit,
                }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("monitor.clear", "monitor clear", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            VariableMonitor.ClearPlot();
            return Reply.Ok(request, new { cleared = true });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("monitor.reload", "monitor reload", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            ApplyMonitorConfiguration(VariableMonitorRuleStore.LoadConfiguration());
            return Reply.Ok(request, new { reloaded = true, ruleCount = VariableMonitor.Rules.Count });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("monitor.rules-reset", "monitor rules-reset", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            VariableMonitorRuleStore.ResetDefaults();
            ApplyMonitorConfiguration(VariableMonitorRuleStore.LoadConfiguration());
            return Reply.Ok(request, new { reset = true, ruleCount = VariableMonitor.Rules.Count });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("monitor.export", "monitor export <csv|plot> <path>", request =>
        {
            if (request.Arguments is not [string format, string pathText] || format is not ("csv" or "plot") ||
                !TryNormalizeLocalFilePath(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            return StartControlJob(request, "monitor.export", async token =>
            {
                try
                {
                    string content = format == "csv" ? VariableMonitor.ExportCsv() : VariableMonitor.ExportPlotCsv();
                    await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), token).ConfigureAwait(false);
                    return JobResult.Success(new { exported = true, format, path, bytes = Encoding.UTF8.GetByteCount(content) });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Cancelled();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return JobResult.Failure("FILE_WRITE_FAILED");
                }
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("watchdog.list", "watchdog list", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            WatchdogRule[] rules = [.. WatchdogRules.OrderBy(rule => rule.Name, StringComparer.OrdinalIgnoreCase)];
            int limit = Math.Min(rules.Length, 64);
            return Reply.Ok(request, new
            {
                count = rules.Length,
                truncated = rules.Length > limit,
                rules = rules.Take(limit).Select(rule => new
                {
                    id = rule.Id.ToString("D"),
                    name = rule.Name,
                    enabled = rule.IsEnabled,
                    mode = rule.Mode.ToString(),
                    expectWithinSeconds = rule.ExpectWithinSeconds,
                    throttleSeconds = rule.ThrottleSeconds,
                    actionKind = rule.ActionKind.ToString(),
                }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("watchdog.export", "watchdog export <path>", request =>
        {
            if (request.Arguments is not [string pathText] || !TryNormalizeLocalFilePath(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            string json = JsonSerializer.Serialize(WatchdogRules.ToArray(), new JsonSerializerOptions { WriteIndented = true });
            return StartControlJob(request, "watchdog.export", async token =>
            {
                try
                {
                    await File.WriteAllTextAsync(path, json, new UTF8Encoding(false), token).ConfigureAwait(false);
                    return JobResult.Success(new { exported = true, path, count = WatchdogRules.Count });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Cancelled();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return JobResult.Failure("FILE_WRITE_FAILED");
                }
            });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("watchdog.import", "watchdog import <path>", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not [string pathText] || !TryNormalizeExistingFile(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            List<WatchdogRule> rules;
            int skipped;
            try
            {
                FileInfo info = new(path);
                if (info.Length > 1024 * 1024) return Reply.Error(request, "INVALID_CONTENT");
                string json = await File.ReadAllTextAsync(path, token);
                if (!TolerantJsonLoader.TryLoadList(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                        out List<WatchdogRule> parsed, out IReadOnlyList<int> skippedIndexes))
                    return Reply.Error(request, "INVALID_CONTENT");
                rules = parsed;
                skipped = skippedIndexes.Count;
                if (rules.Count > 256 || rules.Any(rule => rule is null) ||
                    rules.Any(rule => string.IsNullOrWhiteSpace(rule.Name) || string.IsNullOrWhiteSpace(rule.Pattern) ||
                        rule.Name.Length > 128 || rule.Pattern.Length > 1024 ||
                        rule.ExpectWithinSeconds is < 1 or > 86_400 || rule.ThrottleSeconds is < 1 or > 86_400 ||
                        rule.ActionCommand.Length > 1024))
                    return Reply.Error(request, "INVALID_CONTENT");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
            {
                return Reply.Error(request, "FILE_READ_FAILED");
            }
            SaveWatchdogRules([.. rules]);
            SaveSettingsNow();
            return Reply.Ok(request, new { imported = rules.Count, skipped });
        }));

        specs.Add(new CommandSpec("watchdog.reset", "watchdog reset", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            SaveWatchdogRules([]);
            return Reply.Ok(request, new { reset = true, count = 0 });
        }, CommandAccess.Write));
    }

    private static object WatchdogDto(WatchdogRule rule) => new
    {
        id = rule.Id.ToString("D"),
        name = rule.Name,
        pattern = rule.Pattern,
        mode = rule.Mode.ToString(),
        caseSensitive = rule.IsCaseSensitive,
        enabled = rule.IsEnabled,
        expectWithinSeconds = rule.ExpectWithinSeconds,
        throttleSeconds = rule.ThrottleSeconds,
        actionKind = rule.ActionKind.ToString(),
        actionCommand = rule.ActionCommand,
    };

    private void AddVirtualPortCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("virtual.status", "virtual status", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, new { available = ResolveVirtualSetupc().Length != 0 });
        }, CommandAccess.ReadOnly));

        asyncCommands.Add(new AsyncCommand("virtual.list", "virtual list", CommandAccess.Write, (request, token) =>
        {
            if (request.Arguments is not []) return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
            string setupc = ResolveVirtualSetupc();
            if (setupc.Length == 0) return Task.FromResult(Reply.Error(request, "VIRTUAL_TOOL_NOT_FOUND"));
            JobSnapshot? job = _controlJobs.Start("virtual.list", async jobToken =>
            {
                Com0ComCommandResult result = await Com0ComService.RunAsync(setupc, "list").WaitAsync(jobToken);
                if (!result.Succeeded) return JobResult.Failure("VIRTUAL_TOOL_FAILED");
                Com0ComPortPair[] pairs = [.. Com0ComService.PairEntries(Com0ComService.ParseList(result.Output))];
                return JobResult.Success(new
                {
                    pairs = pairs.Select(pair => new
                    {
                        pairNumber = pair.PairNumber,
                        portA = pair.SideA.PortName,
                        portB = pair.SideB.PortName,
                    }).ToArray(),
                });
            }, mutating: false, timeout: TimeSpan.FromSeconds(15));
            return Task.FromResult(job is null
                ? Reply.Error(request, "JOB_QUEUE_FULL")
                : Reply.Ok(request, new { jobId = job.Id, kind = job.Kind, state = job.State }));
        }));

        asyncCommands.Add(new AsyncCommand("virtual.install", "virtual install <portA> <portB> [key=value...]",
            CommandAccess.Write, (request, token) =>
            {
                if (request.Arguments.Length < 2 || request.Arguments.Length > 16 ||
                    !Com0ComService.IsValidPortName(request.Arguments[0]) ||
                    !Com0ComService.IsValidPortName(request.Arguments[1]) ||
                    string.Equals(request.Arguments[0].Trim(), request.Arguments[1].Trim(), StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
                if (!TryBuildCom0ComOptions(request.Arguments.Skip(2), out string options))
                    return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
                string setupc = ResolveVirtualSetupc();
                if (setupc.Length == 0) return Task.FromResult(Reply.Error(request, "VIRTUAL_TOOL_NOT_FOUND"));
                string portA = request.Arguments[0].Trim().ToUpperInvariant();
                string portB = request.Arguments[1].Trim().ToUpperInvariant();
                string arguments = $"install PortName={portA},{options} PortName={portB},{options}";
                return Task.FromResult(StartControlJob(request, "virtual.install", async jobToken =>
                {
                    Com0ComCommandResult result = await Com0ComService.RunAsync(setupc, arguments).WaitAsync(jobToken);
                    return result.Succeeded
                        ? JobResult.Success(new { installed = true, portA, portB })
                        : JobResult.Failure("VIRTUAL_OPERATION_FAILED");
                }, timeout: TimeSpan.FromSeconds(30)));
            }));

        asyncCommands.Add(new AsyncCommand("virtual.remove", "virtual remove <pairNumber>", CommandAccess.Write, (request, token) =>
        {
            if (request.Arguments is not [string numberText] ||
                !int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                number is < 0 or > 10_000)
                return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
            string setupc = ResolveVirtualSetupc();
            if (setupc.Length == 0) return Task.FromResult(Reply.Error(request, "VIRTUAL_TOOL_NOT_FOUND"));
            return Task.FromResult(StartControlJob(request, "virtual.remove", async jobToken =>
            {
                Com0ComCommandResult result = await Com0ComService.RunAsync(setupc, $"remove {number}").WaitAsync(jobToken);
                return result.Succeeded
                    ? JobResult.Success(new { removed = true, pairNumber = number })
                    : JobResult.Failure("VIRTUAL_OPERATION_FAILED");
            }, timeout: TimeSpan.FromSeconds(30)));
        }));

        asyncCommands.Add(new AsyncCommand("virtual.configure", "virtual configure <pairNumber> key=value...",
            CommandAccess.Write, (request, token) =>
            {
                if (request.Arguments.Length < 3 ||
                    !int.TryParse(request.Arguments[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                    number is < 0 or > 10_000 ||
                    !TryBuildCom0ComOptions(request.Arguments.Skip(1), out string options))
                    return Task.FromResult(Reply.Error(request, "INVALID_ARGUMENT"));
                string setupc = ResolveVirtualSetupc();
                if (setupc.Length == 0) return Task.FromResult(Reply.Error(request, "VIRTUAL_TOOL_NOT_FOUND"));
                return Task.FromResult(StartControlJob(request, "virtual.configure", async jobToken =>
                {
                    Com0ComCommandResult list = await Com0ComService.RunAsync(setupc, "list").WaitAsync(jobToken);
                    if (!list.Succeeded) return JobResult.Failure("VIRTUAL_TOOL_FAILED");
                    Com0ComPortPair? pair = Com0ComService.PairEntries(Com0ComService.ParseList(list.Output))
                        .FirstOrDefault(item => item.PairNumber == number);
                    if (pair is null) return JobResult.Failure("PAIR_NOT_FOUND");
                    Com0ComCommandResult a = await Com0ComService.RunAsync(setupc, $"change {pair.SideA.Id} {options}").WaitAsync(jobToken);
                    if (!a.Succeeded) return JobResult.Failure("VIRTUAL_OPERATION_FAILED");
                    Com0ComCommandResult b = await Com0ComService.RunAsync(setupc, $"change {pair.SideB.Id} {options}").WaitAsync(jobToken);
                    return b.Succeeded
                        ? JobResult.Success(new { configured = true, pairNumber = number })
                        : JobResult.Failure("VIRTUAL_OPERATION_FAILED");
                }, timeout: TimeSpan.FromSeconds(30)));
            }));
    }

    private static string ResolveVirtualSetupc()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "com0com", "setupc.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "com0com", "setupc.exe"),
        ];
        string? saved = Com0ComPreferencesService.LoadSetupcPath();
        string path = Com0ComParser.ResolveSetupcPath(candidates, saved, File.Exists);
        if (string.IsNullOrEmpty(path) || !File.Exists(path) ||
            !Path.GetFileName(path).Equals("setupc.exe", StringComparison.OrdinalIgnoreCase) ||
            (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)))
            return string.Empty;
        return path;
    }

    private static bool TryBuildCom0ComOptions(IEnumerable<string> pairs, out string options)
    {
        options = string.Empty;
        Dictionary<string, string> values = new(StringComparer.Ordinal)
        {
            ["EmuBR"] = "no",
            ["EmuOverrun"] = "no",
            ["HiddenMode"] = "no",
            ["PlugInMode"] = "no",
            ["ExclusiveMode"] = "no",
        };
        foreach (string tokenText in pairs)
        {
            int separator = tokenText.IndexOf('=');
            if (separator <= 0 || separator == tokenText.Length - 1) return false;
            string key = tokenText[..separator];
            string value = tokenText[(separator + 1)..];
            if (key is "EmuBR" or "EmuOverrun" or "HiddenMode" or "PlugInMode" or "ExclusiveMode")
            {
                if (value is not ("yes" or "no")) return false;
                values[key] = value;
            }
            else if (key == "EmuNoise")
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double noise) ||
                    !double.IsFinite(noise) || noise is < 0 or > 100)
                    return false;
                values[key] = noise.ToString(CultureInfo.InvariantCulture);
            }
            else if (key is "AddRTTO" or "AddRITO")
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long latency) ||
                    latency is < 0 or > 100_000)
                    return false;
                values[key] = latency.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                return false;
            }
        }
        List<string> ordered = [];
        foreach ((string key, string value) in values)
        {
            if ((key is "EmuNoise" && value == "0") || (key is "AddRTTO" or "AddRITO" && value == "0")) continue;
            ordered.Add($"{key}={value}");
        }
        options = string.Join(',', ordered);
        return true;
    }
}
