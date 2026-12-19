using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using DuCom.Automation;
using DuCom.Core.Sending;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddFirmwareAbCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        AddAbProjectCommandSpecs(specs, asyncCommands);
        AddAbInspectionAndSimulationSpecs(specs, asyncCommands);
        AddAbExecutionSpecs(specs);
        AddAbConfigurationSpecs(specs);
    }

    private void AddAbProjectCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("ab.status", "ab status", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            return Reply.Ok(request, AbStatusDto());
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("ab.project-open", "ab project-open <projectPath> [target]", request =>
        {
            if (request.Arguments.Length is < 1 or > 2) return Reply.Error(request, "INVALID_ARGUMENT");
            if (!TryValidateAbProject(request.Arguments[0], request.Arguments.Length == 2 ? request.Arguments[1] : null,
                    allowDefaultTarget: true, out string path, out string target, out string? error))
                return Reply.Error(request, error!);
            if (OpenAbChoiceForControl(path, target) is { } openError) return Reply.Error(request, openError);
            return Reply.Ok(request, AbStatusDto());
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.project-close", "ab project-close", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (_abBusy != 0 || RunAbCommand.IsRunning) return Reply.Error(request, "AB_BUSY");
            AbClose();
            return Reply.Ok(request, new { closed = AbCurrent is null });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.project-select", "ab project-select <target>", request =>
        {
            if (request.Arguments is not [string target] || AbCurrent is not { } current)
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!AbTargets.Contains(target, StringComparer.Ordinal)) return Reply.Error(request, "TARGET_NOT_FOUND");
            if (OpenAbChoiceForControl(current.Path, target) is { } error) return Reply.Error(request, error);
            return Reply.Ok(request, AbStatusDto());
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.project-remark", "ab project-remark <remark|->", request =>
        {
            if (request.Arguments is not [string text] || AbCurrent is not { } current)
                return Reply.Error(request, "INVALID_ARGUMENT");
            string remark = text == "-" ? string.Empty : text.Trim();
            if (remark.Length > 48 || remark.Any(char.IsControl)) return Reply.Error(request, "INVALID_ARGUMENT");
            if (OpenAbChoiceForControl(current.Path, current.Target, remark) is { } error) return Reply.Error(request, error);
            return Reply.Ok(request, AbStatusDto());
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.configure", "ab configure flash=on|off [restore=on|off] [remember=on|off]", request =>
        {
            if (request.Arguments.Length is < 1 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            bool flash = _ab.FlashEnabled, restore = _ab.Restore, remember = _ab.Remember;
            bool any = false;
            foreach (string tokenText in request.Arguments)
            {
                int separator = tokenText.IndexOf('=');
                if (separator <= 0) return Reply.Error(request, "INVALID_ARGUMENT");
                string key = tokenText[..separator];
                string value = tokenText[(separator + 1)..];
                if (value is not ("on" or "off")) return Reply.Error(request, "INVALID_ARGUMENT");
                bool enabled = value == "on";
                switch (key)
                {
                    case "flash": flash = enabled; any = true; break;
                    case "restore": restore = enabled; any = true; break;
                    case "remember": remember = enabled; any = true; break;
                    default: return Reply.Error(request, "INVALID_ARGUMENT");
                }
            }
            if (!any) return Reply.Error(request, "INVALID_ARGUMENT");
            AbProfile next = _ab with { FlashEnabled = flash, Restore = restore, Remember = remember };
            try { next.Save(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Reply.Error(request, "SAVE_FAILED");
            }
            if (flash != _ab.FlashEnabled) _abSteps = _abSteps.WithFlash(flash);
            _ab = next;
            NotifyAbFlashSetting();
            OnPropertyChanged(nameof(AbRecoveryNeeded));
            return Reply.Ok(request, AbStatusDto());
        }, CommandAccess.Write));
    }

    private void AddAbInspectionAndSimulationSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        asyncCommands.Add(new AsyncCommand("ab.inspect", "ab inspect <projectPath> <target>", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not [string pathText, string target] ||
                !TryNormalizeExistingFile(pathText, out string path) ||
                !Path.GetExtension(path).Equals(".cbp", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(target) || target.Length > 128)
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                AbBuildPlan plan = await Task.Run(async () =>
                {
                    await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
                    string xml = await AbBuildPlan.ReadBoundedAsync(stream, token).ConfigureAwait(false);
                    return new AbBuildPlan(xml, target, 1);
                }, token).WaitAsync(token);
                AbProjectInspectionResult info = plan.Inspection;
                return Reply.Ok(request, new
                {
                    code = info.Code,
                    succeeded = info.Succeeded,
                    projectName = info.ProjectName,
                    target = info.TargetName,
                    targetKind = info.TargetKind?.ToString(),
                    compiler = info.TargetCompilerId ?? info.ProjectCompilerId,
                    output = info.OutputRelativePath,
                    allowsSimulation = plan.AllowsSimulation,
                    requiresManualReview = info.RequiresManualReview,
                    staticAnalysisOnly = info.StaticAnalysisOnly,
                    beforeHooks = info.ProjectHooks.BeforeCount + info.TargetHooks.BeforeCount,
                    afterHooks = info.ProjectHooks.AfterCount + info.TargetHooks.AfterCount,
                    findings = info.Findings.ToString(),
                    targetCount = info.TargetCount,
                    inputBytes = info.InputUtf8Bytes,
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or RegexMatchTimeoutException)
            {
                return Reply.Error(request, "AB_INSPECTION_FAILED");
            }
        }));

        asyncCommands.Add(new AsyncCommand("ab.sim-start", "ab sim-start <projectPath> <target> [budgetSeconds]",
            CommandAccess.Write, async (request, token) =>
            {
                if (request.Arguments.Length is < 2 or > 3 ||
                    !TryNormalizeExistingFile(request.Arguments[0], out string path) ||
                    !Path.GetExtension(path).Equals(".cbp", StringComparison.OrdinalIgnoreCase))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                string target = request.Arguments[1];
                int budgetSeconds = 60;
                if (request.Arguments.Length == 3 &&
                    (!int.TryParse(request.Arguments[2], NumberStyles.None, CultureInfo.InvariantCulture, out budgetSeconds) ||
                     budgetSeconds is < 1 or > 3600))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (target.Length is 0 or > 128) return Reply.Error(request, "INVALID_ARGUMENT");
                try
                {
                    string xml = await Task.Run(async () =>
                    {
                        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
                        return await AbBuildPlan.ReadBoundedAsync(stream, token).ConfigureAwait(false);
                    }, token).WaitAsync(token);
                    AbSimulationSnapshot? snapshot = _abSimulation.Schedule(xml, target,
                        new AbArtifactMetadata(false, null, null, null, null), TimeSpan.FromSeconds(budgetSeconds));
                    if (snapshot is null) return Reply.Error(request, "AB_SIMULATION_REJECTED");
                    return Reply.Ok(request, new { simulation = AbSimulationDto(snapshot) });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    return Reply.Error(request, "AB_SIMULATION_REJECTED");
                }
            }));

        specs.Add(new CommandSpec("ab.sim-status", "ab sim-status", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            AbSimulationSnapshot? snapshot = _abSimulation.Read();
            return Reply.Ok(request, new { simulation = snapshot is null ? null : AbSimulationDto(snapshot) });
        }, CommandAccess.ReadOnly));

        specs.Add(new CommandSpec("ab.sim-review", "ab sim-review <approve|reject>", request =>
        {
            if (request.Arguments is not [string decision] || decision is not ("approve" or "reject"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            AbSimulationSnapshot? current = _abSimulation.Read();
            if (current is not { Phase: AbSimulationPhase.AwaitingReview })
                return Reply.Error(request, "AB_SIMULATION_STATE");
            if (!_abSimulation.Review(current.Key, decision == "approve"))
                return Reply.Error(request, "AB_SIMULATION_STATE");
            AbSimulationSnapshot? updated = _abSimulation.Read();
            return Reply.Ok(request, new { simulation = AbSimulationDto(updated!) });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.sim-cancel", "ab sim-cancel", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            AbSimulationSnapshot? current = _abSimulation.Read();
            if (current is null || !_abSimulation.RequestCancellation(current.Key))
                return Reply.Error(request, "AB_SIMULATION_STATE");
            return Reply.Ok(request, new { simulation = AbSimulationDto(_abSimulation.Read()!) });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.sim-confirm-cancel", "ab sim-confirm-cancel", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            AbSimulationSnapshot? current = _abSimulation.Read();
            if (current is null || !_abSimulation.ConfirmCancellation(current.Key))
                return Reply.Error(request, "AB_SIMULATION_STATE");
            return Reply.Ok(request, new { simulation = AbSimulationDto(_abSimulation.Read()!) });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.sim-complete", "ab sim-complete <exitCode|null> [digest] [sizeBytes]", request =>
        {
            if (request.Arguments.Length is < 1 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            int? exitCode = null;
            if (request.Arguments[0] is not ("null" or "-"))
            {
                if (!int.TryParse(request.Arguments[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsed))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                exitCode = parsed;
            }
            if (request.Arguments.Length == 2)
                return Reply.Error(request, "INVALID_ARGUMENT");
            string? digest = null;
            long? size = null;
            if (request.Arguments.Length == 3)
            {
                if (request.Arguments[1].Length != 64 || !request.Arguments[1].All(Uri.IsHexDigit) ||
                    !long.TryParse(request.Arguments[2], NumberStyles.None, CultureInfo.InvariantCulture, out long parsedSize) ||
                    parsedSize <= 0)
                    return Reply.Error(request, "INVALID_ARGUMENT");
                digest = request.Arguments[1];
                size = parsedSize;
            }
            AbSimulationSnapshot? current = _abSimulation.Read();
            if (current is null) return Reply.Error(request, "AB_SIMULATION_STATE");
            AbArtifactMetadata? after = digest is null ? null :
                new AbArtifactMetadata(true, current.Key.Target, size, digest, DateTimeOffset.UtcNow);
            if (!_abSimulation.Complete(current.Key, exitCode, after, digest, size))
                return Reply.Error(request, "AB_SIMULATION_STATE");
            return Reply.Ok(request, new { simulation = AbSimulationDto(_abSimulation.Read()!) });
        }, CommandAccess.Write));
    }

    private void AddAbExecutionSpecs(List<CommandSpec> specs)
    {
        specs.Add(new CommandSpec("ab.build", "ab build <projectPath> <target> <build|rebuild>", request =>
        {
            if (request.Arguments is not [string pathText, string target, string mode] || mode is not ("build" or "rebuild"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!TryValidateAbProject(pathText, target, allowDefaultTarget: false, out string path, out string canonicalTarget, out string? error))
                return Reply.Error(request, error!);
            if (_abBusy != 0 || RunAbCommand.IsRunning) return Reply.Error(request, "AB_BUSY");
            return StartControlJob(request, "ab.build", token =>
                RunAbControlJobAsync(mode, path, canonicalTarget, null, null, false, token),
                timeout: TimeSpan.FromHours(1));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.flash", "ab flash <projectPath> <target> <flash|rebuild-flash|only> COMn", request =>
        {
            if (request.Arguments is not [string pathText, string target, string mode, string portText] ||
                mode is not ("flash" or "rebuild-flash" or "only"))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!TryValidateAbProject(pathText, target, allowDefaultTarget: false, out string path, out string canonicalTarget, out string? error))
                return Reply.Error(request, error!);
            if (!TryValidateAbFlashTarget(portText, out string? portError)) return Reply.Error(request, portError!);
            if (!_ab.FlashEnabled) return Reply.Error(request, "AB_FLASH_DISABLED");
            if (_abBusy != 0 || RunAbCommand.IsRunning) return Reply.Error(request, "AB_BUSY");
            return StartControlJob(request, "ab.flash", token =>
                RunAbControlJobAsync(mode, path, canonicalTarget, portText, null, false, token),
                timeout: TimeSpan.FromHours(1));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.flash-file", "ab flash-file <firmwarePath> COMn [erase:on|off]", request =>
        {
            if (request.Arguments.Length is < 2 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            if (!TryNormalizeExistingFile(request.Arguments[0], out string firmwarePath) || new FileInfo(firmwarePath).Length == 0)
                return Reply.Error(request, "INVALID_ARGUMENT");
            string portText = request.Arguments[1];
            bool erase = false;
            if (request.Arguments.Length == 3)
            {
                if (request.Arguments[2] is "erase:on") erase = true;
                else if (request.Arguments[2] is not "erase:off") return Reply.Error(request, "INVALID_ARGUMENT");
            }
            if (!TryValidateAbFlashTarget(portText, out string? portError)) return Reply.Error(request, portError!);
            if (!_ab.FlashEnabled) return Reply.Error(request, "AB_FLASH_DISABLED");
            if (_abBusy != 0 || RunAbCommand.IsRunning) return Reply.Error(request, "AB_BUSY");
            return StartControlJob(request, "ab.flash-file", token =>
                RunAbControlJobAsync("firmware", null, null, portText, firmwarePath, erase, token),
                timeout: TimeSpan.FromHours(1));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.recover", "ab recover", request =>
        {
            if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
            if (_abBusy != 0 || RunAbCommand.IsRunning || _abExiting) return Reply.Error(request, "AB_BUSY");
            AbProfile tools = _ab;
            return StartControlJob(request, "ab.recover", async token =>
            {
                try
                {
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(AbProfile.Home);
                        using FileStream exclusive = new(Path.Combine(AbProfile.Home, "station.lock"),
                            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        AbStation.RecoverConfig(tools);
                    }, token).WaitAsync(token);
                    await DispatchControlAsync(() =>
                    {
                        AbChanged();
                        OnPropertyChanged(nameof(AbRecoveryNeeded));
                        return Task.CompletedTask;
                    });
                    return JobResult.Success(new { recovered = true });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Cancelled();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return AbFailure(AbTrace.Reason(exception));
                }
            }, timeout: TimeSpan.FromSeconds(30));
        }, CommandAccess.Write));
    }

    private void AddAbConfigurationSpecs(List<CommandSpec> specs)
    {
        specs.Add(new CommandSpec("ab.config-list", "ab config-list <projectPath>", request =>
        {
            if (request.Arguments is not [string pathText] || !TryValidateAbProjectPath(pathText, out string projectPath))
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                AbSettingSelection selection = new(projectPath);
                string[] files = AbSettingSelection.Files(selection.Bin);
                string? selected = selection.Selected(files);
                return Reply.Ok(request, new
                {
                    settings = files.Select(Path.GetFileName).ToArray(),
                    selected = selected is null ? null : Path.GetFileName(selected),
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                return Reply.Error(request, "AB_CONFIG_FAILED");
            }
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.config-get", "ab config-get <projectPath> <settingName> [key]", request =>
        {
            if (request.Arguments.Length is < 2 or > 3 ||
                !TryValidateAbProjectPath(request.Arguments[0], out string projectPath) ||
                !IsSettingFileName(request.Arguments[1]))
                return Reply.Error(request, "INVALID_ARGUMENT");
            string? requestedKey = request.Arguments.Length == 3 ? request.Arguments[2] : null;
            if (requestedKey is not null && (requestedKey.Length is 0 or > 128 || requestedKey.Any(char.IsControl)))
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                AbSettingSelection selection = new(projectPath);
                string[] files = AbSettingSelection.Files(selection.Bin);
                string? file = files.FirstOrDefault(candidate =>
                    string.Equals(Path.GetFileName(candidate), request.Arguments[1], StringComparison.OrdinalIgnoreCase));
                if (file is null) return Reply.Error(request, "SETTING_NOT_FOUND");
                AbSettingDocument document = AbSettingDocument.Load(file);
                IReadOnlyDictionary<string, AbSettingField> schema = AbSettingSchema.Load(Path.Combine(selection.Bin, "xcfg.xm"));
                if (requestedKey is not null)
                {
                    KeyValuePair<string, string>? match = document.Values
                        .Where(pair => string.Equals(pair.Key, requestedKey, StringComparison.OrdinalIgnoreCase))
                        .Select(pair => (KeyValuePair<string, string>?)pair)
                        .FirstOrDefault();
                    if (match is null) return Reply.Error(request, "SETTING_NOT_FOUND");
                    string key = match.Value.Key;
                    schema.TryGetValue(key, out AbSettingField? field);
                    bool secret = IsSecretSetting(key, field);
                    bool editable = !secret && field is not null && field.Kind != "readonly";
                    return Reply.Ok(request, new
                    {
                        setting = request.Arguments[1],
                        key,
                        secret,
                        editable,
                        value = secret ? null : match.Value.Value,
                    });
                }
                List<object> fields = [];
                bool truncated = false;
                foreach ((string key, string _) in document.Values.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (fields.Count >= 512) { truncated = true; break; }
                    schema.TryGetValue(key, out AbSettingField? field);
                    bool secret = IsSecretSetting(key, field);
                    fields.Add(new
                    {
                        key,
                        secret,
                        editable = !secret && field is not null && field.Kind != "readonly",
                    });
                }
                return Reply.Ok(request, new
                {
                    setting = request.Arguments[1],
                    fieldCount = document.Values.Count,
                    truncated,
                    fields = fields.ToArray(),
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                return Reply.Error(request, AbErrorCode(exception, "AB_CONFIG_FAILED"));
            }
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.config-set", "ab config-set <projectPath> <settingName> key=value...", request =>
        {
            if (request.Arguments.Length < 3 || request.Arguments.Length > 35 ||
                !TryValidateAbProjectPath(request.Arguments[0], out string projectPath) ||
                !IsSettingFileName(request.Arguments[1]))
                return Reply.Error(request, "INVALID_ARGUMENT");
            string settingName = request.Arguments[1];
            Dictionary<string, string> changes = new(StringComparer.OrdinalIgnoreCase);
            for (int index = 2; index < request.Arguments.Length; index++)
            {
                string tokenText = request.Arguments[index];
                int separator = tokenText.IndexOf('=');
                if (separator <= 0 || separator == tokenText.Length - 1) return Reply.Error(request, "INVALID_ARGUMENT");
                string key = tokenText[..separator];
                string value = tokenText[(separator + 1)..];
                if (key.Length > 128 || key.Any(char.IsControl) || value.Any(char.IsControl) || !changes.TryAdd(key, value))
                    return Reply.Error(request, "INVALID_ARGUMENT");
            }
            return StartControlJob(request, "ab.config-set", async token =>
            {
                try
                {
                    bool saved = await Task.Run(() =>
                    {
                        AbSettingSelection selection = new(projectPath);
                        string[] files = AbSettingSelection.Files(selection.Bin);
                        string? file = files.FirstOrDefault(candidate =>
                            string.Equals(Path.GetFileName(candidate), settingName, StringComparison.OrdinalIgnoreCase));
                        if (file is null) throw new InvalidDataException("SETTING_NOT_FOUND");
                        AbSettingDocument document = AbSettingDocument.Load(file);
                        IReadOnlyDictionary<string, AbSettingField> schema = AbSettingSchema.Load(Path.Combine(selection.Bin, "xcfg.xm"));
                        Dictionary<string, string> resolved = new(StringComparer.Ordinal);
                        foreach ((string requestedKey, string value) in changes)
                        {
                            KeyValuePair<string, string>? match = document.Values
                                .Where(pair => string.Equals(pair.Key, requestedKey, StringComparison.OrdinalIgnoreCase))
                                .Select(pair => (KeyValuePair<string, string>?)pair)
                                .FirstOrDefault();
                            if (match is null) throw new InvalidDataException("SETTING_NOT_FOUND");
                            string key = match.Value.Key;
                            schema.TryGetValue(key, out AbSettingField? field);
                            if (IsSecretSetting(key, field)) throw new InvalidDataException("SETTING_SECRET_READONLY");
                            if (field is null || field.Kind == "readonly") throw new InvalidDataException("SETTING_READONLY");
                            if (!field.Accepts(value)) throw new InvalidDataException("SETTING_INVALID_VALUE");
                            resolved[key] = value;
                            token.ThrowIfCancellationRequested();
                        }
                        document.Save(resolved);
                        return true;
                    }, token).WaitAsync(token);
                    await DispatchControlAsync(() =>
                    {
                        if (AbCurrent is { } current && string.Equals(current.Path, projectPath, StringComparison.OrdinalIgnoreCase))
                        {
                            ClearAbErase();
                            RefreshAbPlan();
                        }
                        return Task.CompletedTask;
                    });
                    return saved
                        ? JobResult.Success(new { setting = settingName, changed = changes.Count, saved = true })
                        : JobResult.Failure("SETTING_SAVE_FAILED");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return JobResult.Cancelled();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return AbFailure(AbErrorCode(exception, "SETTING_SAVE_FAILED"));
                }
            }, timeout: TimeSpan.FromSeconds(30));
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("ab.config-select", "ab config-select <projectPath> <settingName>", request =>
        {
            if (request.Arguments is not [string pathText, string settingName] ||
                !TryValidateAbProjectPath(pathText, out string projectPath) || !IsSettingFileName(settingName))
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                AbSettingSelection selection = new(projectPath);
                string[] files = AbSettingSelection.Files(selection.Bin);
                string? file = files.FirstOrDefault(candidate =>
                    string.Equals(Path.GetFileName(candidate), settingName, StringComparison.OrdinalIgnoreCase));
                if (file is null) return Reply.Error(request, "SETTING_NOT_FOUND");
                _ = AbSettingDocument.Load(file);
                selection.Select(file);
                if (AbCurrent is { } current && string.Equals(current.Path, projectPath, StringComparison.OrdinalIgnoreCase))
                {
                    ClearAbErase();
                    RefreshAbPlan();
                }
                return Reply.Ok(request, new { setting = settingName, selected = Path.GetFileName(file) });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                return Reply.Error(request, AbErrorCode(exception, "AB_CONFIG_FAILED"));
            }
        }, CommandAccess.Write));
    }

    private async Task<JobResult> RunAbControlJobAsync(string mode, string? projectPath, string? target,
        string? portText, string? firmwarePath, bool erase, CancellationToken token)
    {
        return await DispatchControlAsync(async () =>
        {
            if (_abBusy != 0 || RunAbCommand.IsRunning || _abExiting) return JobResult.Failure("AB_BUSY");
            if (!_ab.AllowsMode(mode)) return JobResult.Failure(mode == "build" || mode == "rebuild" ? "AB_MODE_DISABLED" : "AB_FLASH_DISABLED");
            if (projectPath is not null)
            {
                if (!TryValidateAbProject(projectPath, target, allowDefaultTarget: true, out string path, out string canonicalTarget, out string? validationError))
                    return JobResult.Failure(validationError ?? "AB_PROJECT_INVALID");
                if (OpenAbChoiceForControl(path, canonicalTarget) is { } openError) return JobResult.Failure(openError);
            }
            if (mode != "firmware" && AbCurrent is null) return JobResult.Failure("NO_PROJECT");

            if (portText is not null)
            {
                if (!TryValidateAbFlashTarget(portText, out string? portError)) return JobResult.Failure(portError ?? "INVALID_ARGUMENT");
                if (!SerialSnapshotCommands.TryParsePort(portText, out string port, out _)) return JobResult.Failure("INVALID_ARGUMENT");
                (SessionViewModel? session, string? resolveError) = ResolveControlSession(port, null);
                if (session is null) return JobResult.Failure(resolveError ?? "SESSION_NOT_FOUND");
                if (!session.IsOpen) return JobResult.Failure("SESSION_NOT_OPEN");
                if (session.IsBusy) return JobResult.Failure("SESSION_BUSY");
                Workspace.Activate(session);
                if (!ReferenceEquals(Workspace.ActiveSession, session)) return JobResult.Failure("SESSION_CHANGED");
            }

            if (mode == "firmware")
            {
                if (string.IsNullOrEmpty(firmwarePath)) return JobResult.Failure("INVALID_ARGUMENT");
                _abCliFirmwarePath = firmwarePath;
                if (erase)
                {
                    AbEraseOnce = true;
                    if (!AbEraseOnce) return JobResult.Failure("SESSION_NOT_OPEN");
                }
            }

            bool armedErase = erase;
            _abLastRunResult = null;
            _abLastRunSucceeded = false;
            _abLastRunFlashed = false;
            using CancellationTokenRegistration registration = token.Register(() =>
            {
                try
                {
                    Dispatcher dispatcher = ControlDispatcher;
                    if (dispatcher.CheckAccess()) CancelAbRun();
                    else _ = dispatcher.BeginInvoke(CancelAbRun);
                }
                catch (Exception exception) when (exception is InvalidOperationException or TaskCanceledException)
                {
                }
            });
            try
            {
                await RunAbAsync(mode);
            }
            finally
            {
                _abCliFirmwarePath = null;
                if (armedErase && _abLastRunResult is null) ClearAbErase();
            }

            string resultCode = _abLastRunResult ?? "NOT_STARTED";
            if (_abLastRunSucceeded)
            {
                return JobResult.Success(new
                {
                    mode,
                    result = resultCode,
                    flashed = _abLastRunFlashed,
                    simulationOnly = false,
                });
            }
            if (token.IsCancellationRequested)
            {
                return resultCode is "WAIT_DETACHED" or "EXIT_DETACHED"
                    ? JobResult.Unknown("AB_VENDOR_STILL_RUNNING", resultCode)
                    : JobResult.Cancelled();
            }
            return AbFailure(resultCode);
        });
    }

    private void CancelAbRun()
    {
        _abStop?.Cancel();
        _abProbe?.Withdraw();
    }

    private bool TryValidateAbFlashTarget(string portText, out string? error)
    {
        error = null;
        if (!SerialSnapshotCommands.TryParsePort(portText, out string port, out _)) { error = "INVALID_ARGUMENT"; return false; }
        if (!IsControlPortVisible(port)) { error = "PORT_NOT_FOUND"; return false; }
        (SessionViewModel? session, string? resolveError) = ResolveControlSession(port, null);
        if (session is null) { error = resolveError ?? "SESSION_NOT_FOUND"; return false; }
        if (!session.IsOpen) { error = "SESSION_NOT_OPEN"; return false; }
        if (session.IsBusy) { error = "SESSION_BUSY"; return false; }
        return true;
    }

    private string? OpenAbChoiceForControl(string path, string target, string? remark = null)
    {
        try
        {
            string[] targets = AbProfile.Targets(path);
            if (!targets.Contains(target, StringComparer.Ordinal)) return "TARGET_NOT_FOUND";
            if (AbProfile.IsMissingProject(path)) return "AB_PROJECT_INVALID";
            string? existingRemark = remark ?? _ab.Recent.FirstOrDefault(choice =>
                string.Equals(choice.Path, path, StringComparison.OrdinalIgnoreCase))?.Remark;
            AbChoice choice = new(path, target) { Remark = existingRemark };
            AbProfile next = _ab.WithProject(choice);
            next.Save();
            _ab = next;
            AbTargets = targets;
            AbCurrent = choice;
            AbChanged();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return AbErrorCode(exception, "AB_PROJECT_INVALID");
        }
    }

    private bool TryValidateAbProject(string? pathText, string? targetText, bool allowDefaultTarget,
        out string path, out string target, out string? error)
    {
        path = string.Empty;
        target = string.Empty;
        error = null;
        if (!TryNormalizeExistingFile(pathText, out path) ||
            !Path.GetExtension(path).Equals(".cbp", StringComparison.OrdinalIgnoreCase))
        {
            error = "INVALID_ARGUMENT";
            return false;
        }
        string[] targets;
        try { targets = AbProfile.Targets(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            error = "AB_PROJECT_INVALID";
            return false;
        }
        if (string.IsNullOrEmpty(targetText))
        {
            if (!allowDefaultTarget) { error = "INVALID_ARGUMENT"; return false; }
            target = targets.Contains("Debug", StringComparer.Ordinal) ? "Debug" : targets[0];
        }
        else
        {
            target = targetText;
        }
        if (!targets.Contains(target, StringComparer.Ordinal))
        {
            error = "TARGET_NOT_FOUND";
            return false;
        }
        return true;
    }

    private static bool TryValidateAbProjectPath(string? pathText, out string path)
    {
        if (!TryNormalizeExistingFile(pathText, out path) ||
            !Path.GetExtension(path).Equals(".cbp", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static bool IsSettingFileName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 &&
        value.EndsWith(".setting", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal) &&
        !value.Any(char.IsControl);

    private static bool IsSecretSetting(string key, AbSettingField? field) =>
        key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_key", StringComparison.OrdinalIgnoreCase) ||
        field?.Label.Contains("密钥", StringComparison.Ordinal) == true;

    private static string AbErrorCode(Exception exception, string fallback)
    {
        string reason = AbTrace.Reason(exception);
        return reason.StartsWith("SETTING_", StringComparison.Ordinal) || reason.StartsWith("AB_", StringComparison.Ordinal)
            ? reason
            : fallback;
    }

    private static JobResult AbFailure(string resultCode)
    {
        string suffix = new([.. resultCode.Select(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '-' ? char.ToUpperInvariant(character) : '_')]);
        if (suffix.Length is 0 or > 40) suffix = "FAILED";
        return JobResult.Failure("AB_" + suffix, resultCode);
    }

    private object AbStatusDto() => new
    {
        hasProject = AbCurrent is not null,
        projectName = AbCurrent?.Name,
        target = AbCurrent?.Target,
        targets = AbTargets.ToArray(),
        flashEnabled = _ab.FlashEnabled,
        restorePort = _ab.Restore,
        rememberProjects = _ab.Remember,
        recoveryNeeded = AbRecoveryNeeded,
        hasIde = _ab.Ide.Length > 0 && File.Exists(_ab.Ide),
        hasDownloader = _ab.Downloader.Length > 0 && File.Exists(_ab.Downloader),
        busy = _abBusy != 0 || RunAbCommand.IsRunning,
    };

    private static object AbSimulationDto(AbSimulationSnapshot snapshot) => new
    {
        id = snapshot.Key.Id.ToString("D"),
        generation = snapshot.Key.Generation,
        target = snapshot.Key.Target,
        output = snapshot.Key.Output,
        phase = snapshot.Phase.ToString(),
        cancellationRequested = snapshot.CancellationRequested,
        simulationOnly = true,
        isTerminal = snapshot.IsTerminal,
        result = snapshot.Result is { } result ? new
        {
            code = result.Code,
            state = result.State.ToString(),
            artifactEvidence = result.ArtifactEvidence.ToString(),
            isTerminal = result.IsTerminal,
            appliesToTask = result.AppliesToTask,
            automaticRetryPermitted = result.AutomaticRetryPermitted,
            canReportBuildSucceededSimulated = result.CanReportBuildSucceededSimulated,
            downloadOutcomeInferred = result.DownloadOutcomeInferred,
            requiresManualReview = result.RequiresManualReview,
            taskGeneration = result.TaskGeneration,
            resultGeneration = result.ResultGeneration,
            target = result.TargetName,
            simulationOnly = result.SimulationOnly,
        } : null,
    };
}
