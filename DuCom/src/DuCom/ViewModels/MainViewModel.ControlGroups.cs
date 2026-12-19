using System.Globalization;
using System.IO;
using System.Text;
using DuCom.Automation;
using DuCom.Core.Sending;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddGroupCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("group.list", "group list", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            CommandGroup[] groups = [.. CommandScriptStore.Load().OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)];
            return Reply.Ok(request, new
            {
                groups = groups.Select(group => new
                {
                    id = group.Id.ToString("D"),
                    name = group.Name,
                    commandCount = group.Commands.Count,
                }).ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("group.get", "group get <groupId>", request =>
        {
            if (request.Arguments is not [string idText] || !TryParseGroupId(idText, out Guid id))
                return Reply.Error(request, "INVALID_ARGUMENT");
            CommandGroup? group = CommandScriptStore.Load().FirstOrDefault(item => item.Id == id);
            return group is null ? Reply.Error(request, "GROUP_NOT_FOUND") : Reply.Ok(request, GroupDto(group));
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("group.status", "group status", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, new
            {
                running = CommandRunner.IsRunning,
                runningGroupId = CommandRunner.RunningGroup?.Id.ToString("D"),
                targets = CommandTargetPortNames.ToArray(),
            });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("group.create", "group create <name>", request =>
        {
            if (request.Arguments is not [string rawName]) return Reply.Error(request, "INVALID_ARGUMENT");
            List<CommandGroup> groups = [.. CommandScriptStore.Load()];
            if (ValidateGroupName(groups, rawName, null) is string nameError) return Reply.Error(request, nameError);
            CommandGroup group = CommandGroup.Create(rawName.Trim());
            groups.Add(group);
            if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
            RefreshCommandGroupsInUi();
            return Reply.Ok(request, new { id = group.Id.ToString("D"), name = group.Name });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.rename", "group rename <groupId> <name>", request =>
        {
            if (request.Arguments is not [string idText, string rawName] || !TryParseGroupId(idText, out Guid id))
                return Reply.Error(request, "INVALID_ARGUMENT");
            List<CommandGroup> groups = [.. CommandScriptStore.Load()];
            int index = groups.FindIndex(group => group.Id == id);
            if (index < 0) return Reply.Error(request, "GROUP_NOT_FOUND");
            if (ValidateGroupName(groups, rawName, id) is string nameError) return Reply.Error(request, nameError);
            groups[index] = groups[index] with { Name = rawName.Trim() };
            if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
            RefreshCommandGroupsInUi();
            return Reply.Ok(request, new { id = groups[index].Id.ToString("D"), name = groups[index].Name });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("group.delete", "group delete <groupId>", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not [string idText] || !TryParseGroupId(idText, out Guid id))
                return Reply.Error(request, "INVALID_ARGUMENT");
            List<CommandGroup> groups = [.. CommandScriptStore.Load()];
            if (groups.RemoveAll(group => group.Id == id) == 0) return Reply.Error(request, "GROUP_NOT_FOUND");
            if (CommandRunner.RunningGroup?.Id == id)
            {
                await CommandRunner.StopAsync().WaitAsync(token);
            }
            if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
            RefreshCommandGroupsInUi();
            return Reply.Ok(request, new { deleted = true, id = id.ToString("D") });
        }));

        specs.Add(new CommandSpec("group.command-add",
            "group command-add <groupId> <name> <payload> [str|hex] [newline] [delayMs] [expectedResult] [timeoutMs]",
            request =>
            {
                if (request.Arguments.Length is < 3 or > 8) return Reply.Error(request, "INVALID_ARGUMENT");
                string idText = request.Arguments[0];
                if (!TryParseGroupId(idText, out Guid id)) return Reply.Error(request, "INVALID_ARGUMENT");
                string name = request.Arguments[1].Trim();
                string payload = request.Arguments[2];
                string mode = request.Arguments.Length > 3 ? request.Arguments[3] : "str";
                string newlineText = request.Arguments.Length > 4 ? request.Arguments[4] : "none";
                string delayText = request.Arguments.Length > 5 ? request.Arguments[5] : "200";
                string expectedText = request.Arguments.Length > 6 ? request.Arguments[6] : "-";
                string timeoutText = request.Arguments.Length > 7 ? request.Arguments[7] : "5000";
                if (name.Length is 0 or > 128 || name.Any(char.IsControl) || payload.Length > 16384 ||
                    mode is not ("str" or "hex") || !TryParseGroupNewline(newlineText, out NewlinePolicy newline) ||
                    !int.TryParse(delayText, NumberStyles.None, CultureInfo.InvariantCulture, out int delay) ||
                    delay is < 0 or > 3_600_000 ||
                    !int.TryParse(timeoutText, NumberStyles.None, CultureInfo.InvariantCulture, out int timeout) ||
                    timeout is < 1 or > 3_600_000)
                    return Reply.Error(request, "INVALID_ARGUMENT");
                string expected = expectedText == "-" ? string.Empty : expectedText;
                if (expected.Length > 1024) return Reply.Error(request, "INVALID_ARGUMENT");
                if (mode == "hex" && payload.Length > 0)
                {
                    try { _ = SendPayloadEncoder.EncodeHex(payload, NewlinePolicy.None); }
                    catch (FormatException) { return Reply.Error(request, SerialActionCodes.InvalidHex); }
                }
                List<CommandGroup> groups = [.. CommandScriptStore.Load()];
                int index = groups.FindIndex(group => group.Id == id);
                if (index < 0) return Reply.Error(request, "GROUP_NOT_FOUND");
                CommandGroup group = groups[index];
                int order = group.Commands.Count == 0 ? 0 : group.Commands.Max(command => command.Order) + 1;
                ScriptCommand created = ScriptCommand.Create(name, payload, order) with
                {
                    IsHex = mode == "hex",
                    Newline = newline,
                    DelayMilliseconds = delay,
                    IsResultCheck = expected.Length > 0,
                    ExpectedResult = expected,
                    ResultTimeoutMilliseconds = timeout,
                };
                groups[index] = group with { Commands = [.. group.Commands, created] };
                if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
                RefreshCommandGroupsInUi();
                return Reply.Ok(request, CommandDto(created));
            }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.command-delete", "group command-delete <groupId> <commandId>", request =>
        {
            if (request.Arguments is not [string groupText, string commandText] ||
                !TryParseGroupId(groupText, out Guid groupId) || !TryParseGroupId(commandText, out Guid commandId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            List<CommandGroup> groups = [.. CommandScriptStore.Load()];
            int index = groups.FindIndex(group => group.Id == groupId);
            if (index < 0) return Reply.Error(request, "GROUP_NOT_FOUND");
            CommandGroup group = groups[index];
            if (!group.Commands.Any(command => command.Id == commandId))
                return Reply.Error(request, "COMMAND_NOT_FOUND");
            groups[index] = group with { Commands = [.. group.Commands.Where(command => command.Id != commandId)] };
            if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
            RefreshCommandGroupsInUi();
            return Reply.Ok(request, new { deleted = true, groupId = groupId.ToString("D"), commandId = commandId.ToString("D") });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.export", "group export <groupId> <path>", request =>
        {
            if (request.Arguments is not [string idText, string pathText] || !TryParseGroupId(idText, out Guid id) ||
                !TryNormalizeLocalFilePath(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            CommandGroup? group = CommandScriptStore.Load().FirstOrDefault(item => item.Id == id);
            if (group is null) return Reply.Error(request, "GROUP_NOT_FOUND");
            try
            {
                File.WriteAllText(path, CommandScriptSerializer.Serialize([group]), new UTF8Encoding(false));
                return Reply.Ok(request, new { exported = true, path, groupId = id.ToString("D") });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Reply.Error(request, "FILE_WRITE_FAILED");
            }
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.import", "group import <path>", request =>
        {
            if (request.Arguments is not [string pathText] || !TryNormalizeExistingFile(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                string json = File.ReadAllText(path);
                IReadOnlyList<CommandGroup> incoming = CommandScriptSerializer.Deserialize(json, out IReadOnlyList<string> warnings);
                if (incoming.Count == 0)
                    return warnings.Count == 0 ? Reply.Error(request, "INVALID_CONTENT") : Reply.Error(request, "INVALID_CONTENT");
                List<CommandGroup> groups = [.. CommandScriptStore.Load()];
                List<string> names = [];
                foreach (CommandGroup source in incoming)
                {
                    string unique = UniqueGroupName(groups, source.Name);
                    CommandGroup imported = source with
                    {
                        Id = groups.Any(group => group.Id == source.Id) ? Guid.NewGuid() : source.Id,
                        Name = unique,
                        Commands = [.. source.Commands.Select(command => command with
                        {
                            Id = groups.Any(group => group.Commands.Any(existing => existing.Id == command.Id)) ||
                                   source.Commands.Count(other => other.Id == command.Id) > 1
                                ? Guid.NewGuid()
                                : command.Id,
                        })],
                    };
                    groups.Add(imported);
                    names.Add(imported.Name);
                }
                if (!SaveGroups(groups)) return Reply.Error(request, "SAVE_FAILED");
                RefreshCommandGroupsInUi();
                return Reply.Ok(request, new { imported = names.ToArray(), warnings = warnings.Count });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Reply.Error(request, "FILE_READ_FAILED");
            }
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.targets", "group targets clear | group targets set COMn...", request =>
        {
            if (request.Arguments is ["clear"])
            {
                SetCommandTargetPortNames([]);
                SaveSettingsNow();
                return Reply.Ok(request, new { targets = Array.Empty<string>() });
            }
            if (request.Arguments.Length < 2 || request.Arguments[0] != "set")
                return Reply.Error(request, "INVALID_ARGUMENT");
            List<string> ports = [];
            foreach (string text in request.Arguments.Skip(1))
            {
                if (!SerialSnapshotCommands.TryParsePort(text, out string port, out _))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!IsKnownControlPort(port) && !Workspace.Sessions.Any(session =>
                        string.Equals(session.PortName, port, StringComparison.OrdinalIgnoreCase)))
                    return Reply.Error(request, "PORT_NOT_FOUND");
                if (!ports.Contains(port, StringComparer.OrdinalIgnoreCase)) ports.Add(port);
            }
            if (ports.Count > 64) return Reply.Error(request, "INVALID_ARGUMENT");
            SetCommandTargetPortNames(ports);
            SaveSettingsNow();
            return Reply.Ok(request, new { targets = CommandTargetPortNames.ToArray() });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("group.run", "group run <groupId>", request =>
        {
            if (request.Arguments is not [string idText] || !TryParseGroupId(idText, out Guid id))
                return Reply.Error(request, "INVALID_ARGUMENT");
            CommandGroup? group = CommandScriptStore.Load().FirstOrDefault(item => item.Id == id);
            if (group is null) return Reply.Error(request, "GROUP_NOT_FOUND");
            if (group.Commands.Count == 0) return Reply.Error(request, "GROUP_EMPTY");
            if (CommandRunner.IsRunning) return Reply.Error(request, "GROUP_RUNNING");
            string[] targets = [.. CommandTargetPortNames];
            if (targets.Length == 0) return Reply.Error(request, "NO_TARGETS");
            if (!Workspace.Sessions.Any(session => session.IsOpen &&
                    targets.Contains(session.PortName, StringComparer.OrdinalIgnoreCase)))
                return Reply.Error(request, "NO_OPEN_TARGET");

            return StartControlJob(request, "group.run", async token =>
            {
                TaskCompletionSource<bool> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler handler = (_, _) =>
                {
                    if (!CommandRunner.IsRunning) stopped.TrySetResult(true);
                };
                CommandRunner.StateChanged += handler;
                try
                {
                    bool started = DispatchControl(() =>
                    {
                        if (token.IsCancellationRequested) return false;
                        return CommandRunner.Start(group);
                    });
                    if (!started) return JobResult.Failure("GROUP_RUN_FAILED");
                    using CancellationTokenRegistration registration = token.Register(() =>
                    {
                        _ = DispatchControlAsync(() => CommandRunner.StopAsync());
                    });
                    await stopped.Task;
                    return token.IsCancellationRequested
                        ? JobResult.Cancelled()
                        : JobResult.Success(new { groupId = group.Id.ToString("D"), stopped = true });
                }
                finally
                {
                    CommandRunner.StateChanged -= handler;
                }
            });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("group.stop", "group stop", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (CommandRunner.IsRunning) await CommandRunner.StopAsync().WaitAsync(token);
            return Reply.Ok(request, new { running = false });
        }));

        asyncCommands.Add(new AsyncCommand("group.send", "group send COMn [left|right] <groupId> <commandId>",
            CommandAccess.Write, async (request, token) =>
            {
                if (request.Arguments.Length is < 3 or > 4) return Reply.Error(request, "INVALID_ARGUMENT");
                int index = 0;
                if (!SerialSnapshotCommands.TryParsePort(request.Arguments[index++], out string port, out _))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                SerialSnapshotPane? pane = null;
                if (index < request.Arguments.Length - 2 && request.Arguments[index] is "left" or "right")
                    pane = ParsePane(request.Arguments[index++]);
                if (request.Arguments.Length - index != 2) return Reply.Error(request, "INVALID_ARGUMENT");
                if (!TryParseGroupId(request.Arguments[index++], out Guid groupId) ||
                    !TryParseGroupId(request.Arguments[index], out Guid commandId))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
                (SessionViewModel? session, string? error) = ResolveControlSession(port, pane);
                if (session is null) return Reply.Error(request, error!);
                if (!session.IsOpen) return Reply.Error(request, "SESSION_NOT_OPEN");
                if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");
                CommandGroup? group = CommandScriptStore.Load().FirstOrDefault(item => item.Id == groupId);
                if (group is null) return Reply.Error(request, "GROUP_NOT_FOUND");
                ScriptCommand? command = group.Commands.FirstOrDefault(item => item.Id == commandId);
                if (command is null) return Reply.Error(request, "COMMAND_NOT_FOUND");
                string modeText = command.IsHex ? "hex" : "str";
                if (!TryValidateSend(session, modeText, command.Payload, command.Newline.ToString().ToLowerInvariant(),
                        out SendMode mode, out NewlinePolicy newline, out int bytes, out string? sendError))
                    return Reply.Error(request, sendError!);
                try
                {
                    await session.WorkspaceSession.SendAsync(mode, command.Payload, newline, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (InvalidOperationException)
                {
                    return Reply.Error(request, session.WorkspaceSession.Status.State.State == Core.Ports.PortLifecycleState.Open
                        ? "PORT_LEASED" : "SESSION_NOT_OPEN");
                }
                catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
                {
                    return Reply.Error(request, "SEND_FAILED");
                }
                return Reply.Ok(request, new
                {
                    port,
                    pane = PaneName(session),
                    groupId = groupId.ToString("D"),
                    commandId = commandId.ToString("D"),
                    bytes,
                });
            }));

        specs.Add(new CommandSpec("group.select", "group select COMn [left|right] <groupId>", request =>
        {
            if (request.Arguments.Length is < 2 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            int index = 0;
            if (!SerialSnapshotCommands.TryParsePort(request.Arguments[index++], out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            SerialSnapshotPane? pane = null;
            if (index < request.Arguments.Length - 1 && request.Arguments[index] is "left" or "right")
                pane = ParsePane(request.Arguments[index++]);
            if (request.Arguments.Length - index != 1 || !TryParseGroupId(request.Arguments[index], out Guid groupId))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, pane);
            if (session is null) return Reply.Error(request, error!);
            CommandGroup? group = CommandScriptStore.Load().FirstOrDefault(item => item.Id == groupId);
            if (group is null) return Reply.Error(request, "GROUP_NOT_FOUND");
            session.RefreshCommandGroups();
            session.SelectPreferredCommandGroup(groupId);
            if (session.SelectedCommandGroup?.Id != groupId) return Reply.Error(request, "SELECT_FAILED");
            Workspace.RememberPortOverride(session.PortName);
            return Reply.Ok(request, new { port, pane = PaneName(session), groupId = groupId.ToString("D"), name = group.Name });
        }, CommandAccess.Write));
    }

    private static bool TryParseGroupId(string? text, out Guid id)
    {
        id = Guid.Empty;
        return Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    }

    private static bool TryParseGroupNewline(string text, out NewlinePolicy newline)
    {
        newline = text switch
        {
            "none" => NewlinePolicy.None,
            "cr" => NewlinePolicy.Cr,
            "lf" => NewlinePolicy.Lf,
            "crlf" => NewlinePolicy.CrLf,
            _ => (NewlinePolicy)(-1),
        };
        return (int)newline >= 0;
    }

    private static string? ValidateGroupName(IReadOnlyList<CommandGroup> groups, string rawName, Guid? exceptId)
    {
        string name = rawName.Trim();
        if (name.Length is 0 or > 128 || name.Any(char.IsControl)) return "INVALID_ARGUMENT";
        if (groups.Any(group => group.Id != exceptId && string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)))
            return "GROUP_NAME_EXISTS";
        return null;
    }

    private static string UniqueGroupName(IReadOnlyList<CommandGroup> groups, string baseName)
    {
        string clean = string.IsNullOrWhiteSpace(baseName) ? "Imported" : baseName.Trim();
        string candidate = clean;
        for (int suffix = 2; groups.Any(group => string.Equals(group.Name, candidate, StringComparison.OrdinalIgnoreCase)); suffix++)
            candidate = $"{clean} ({suffix})";
        return candidate;
    }

    private static bool SaveGroups(List<CommandGroup> groups)
    {
        List<CommandGroup> ordered = [.. groups.OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)];
        return CommandScriptStore.Save(ordered);
    }

    private void RefreshCommandGroupsInUi()
    {
        foreach (SessionViewModel session in Workspace.Sessions) session.RefreshCommandGroups();
    }

    private static object GroupDto(CommandGroup group) => new
    {
        id = group.Id.ToString("D"),
        name = group.Name,
        commands = group.OrderedCommands().Select(CommandDto).ToArray(),
    };

    private static object CommandDto(ScriptCommand command) => new
    {
        id = command.Id.ToString("D"),
        name = command.Name,
        order = command.Order,
        payload = command.Payload,
        hex = command.IsHex,
        delayMs = command.DelayMilliseconds,
        checkResult = command.IsResultCheck,
        expectedResult = command.ExpectedResult,
        timeoutMs = command.ResultTimeoutMilliseconds,
        newline = command.Newline.ToString().ToLowerInvariant(),
    };
}
