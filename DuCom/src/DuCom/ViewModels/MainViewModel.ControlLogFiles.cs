using System.Diagnostics;
using System.IO;
using System.Text;
using DuCom.Automation;
using DuCom.Core.Sending;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddLogFileCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        specs.Add(new CommandSpec("log.clear", "log clear COMn [left|right]", request =>
        {
            if (!TryParseTarget(request.Arguments, out string portText, out string? paneText, out int consumed) ||
                consumed != request.Arguments.Length ||
                !SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, ParsePane(paneText));
            if (session is null) return Reply.Error(request, error!);
            session.ClearDisplay();
            if (_grant is not null) DropGrant();
            return Reply.Ok(request, new { port, pane = PaneName(session), cleared = true });
        }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("log.save", "log save COMn [left|right] <text|hex|binary> <path>",
            CommandAccess.Write, async (request, token) =>
            {
                if (request.Arguments.Length is < 3 or > 4) return Reply.Error(request, "INVALID_ARGUMENT");
                int index = 0;
                if (!SerialSnapshotCommands.TryParsePort(request.Arguments[index++], out string port, out _))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                SerialSnapshotPane? pane = null;
                if (index < request.Arguments.Length && request.Arguments[index] is "left" or "right")
                    pane = ParsePane(request.Arguments[index++]);
                if (request.Arguments.Length - index != 2) return Reply.Error(request, "INVALID_ARGUMENT");
                string format = request.Arguments[index++];
                if (format is not ("text" or "hex" or "binary")) return Reply.Error(request, "INVALID_ARGUMENT");
                string pathText = request.Arguments[index];
                if (!TryNormalizeLocalFilePath(pathText, out string path))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
                (SessionViewModel? session, string? error) = ResolveControlSession(port, pane);
                if (session is null) return Reply.Error(request, error!);
                string paneName = PaneName(session);
                string[] lines = [.. session.VisibleLines.Select(line => line.Text)];
                Encoding encoding = LogFilePolicy.GetEncoding(session);

                return StartControlJob(request, "log.save", async jobToken =>
                {
                    try
                    {
                        await WriteVisibleLogAsync(path, format, lines, encoding, jobToken);
                        return JobResult.Success(new
                        {
                            port,
                            pane = paneName,
                            format,
                            lines = lines.Length,
                            path,
                        });
                    }
                    catch (OperationCanceledException) when (jobToken.IsCancellationRequested)
                    {
                        return JobResult.Cancelled();
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        return JobResult.Failure("FILE_WRITE_FAILED");
                    }
                });
            }));

        specs.Add(new CommandSpec("log.acquire", "log acquire COMn [left|right]", request =>
        {
            if (!TryParseTarget(request.Arguments, out string portText, out string? paneText, out int consumed) ||
                consumed != request.Arguments.Length ||
                !SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (_grant is not null)
            {
                if (_grant.IsEnabled) return Reply.Error(request, "GRANT_ALREADY_ACTIVE");
                DropGrant();
            }
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? target, string? error) = ResolveControlSession(port, ParsePane(paneText));
            if (target is null) return Reply.Error(request, error!);
            if (!target.IsOpen) return Reply.Error(request, "SESSION_NOT_OPEN");
            if (target.WorkspaceSession.RuntimeGeneration is not Guid generation)
                return Reply.Error(request, "INVALID_CONTENT");
            bool right = target.IsInRightPane;
            long epoch = target.DisplayEpoch;
            bool Current() => target.IsOpen && target.DisplayEpoch == epoch && target.IsInRightPane == right &&
                target.WorkspaceSession.RuntimeGeneration == generation && Workspace.Sessions.Contains(target) &&
                _livePortNames.Contains(port, StringComparer.OrdinalIgnoreCase) && !_hiddenPorts.Contains(port) &&
                AvailablePorts.Any(item => !item.IsHidden &&
                    string.Equals(item.PortName, port, StringComparison.OrdinalIgnoreCase));
            if (!Current()) return Reply.Error(request, "SESSION_NOT_OPEN");
            SessionLogGrant grant = new(Current, () => target.WorkspaceSession.GetLatestDisplaySnapshot(
                LogPageBudget.MaximumSnapshotSegments, LogPageBudget.MaximumSnapshotCharacters));
            _grant = grant;
            RebuildControlRegistry();
            return Reply.Ok(request, new
            {
                handle = grant.Handle,
                port,
                pane = PaneName(target),
                expiresInSeconds = 600,
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("log.open", "log open <path>", request =>
        {
            if (request.Arguments is not [string pathText] || !TryNormalizeExistingFile(pathText, out string path))
                return Reply.Error(request, "INVALID_ARGUMENT");
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return Reply.Ok(request, new { opened = true });
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return Reply.Error(request, "OPEN_FAILED");
            }
        }, CommandAccess.Write));
    }

    private static async Task WriteVisibleLogAsync(string path, string format, string[] lines, Encoding encoding,
        CancellationToken token)
    {
        await using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        byte[] newline = format == "binary" ? "\n"u8.ToArray() : "\r\n"u8.ToArray();
        for (int index = 0; index < lines.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            byte[] payload = format switch
            {
                "text" => new UTF8Encoding(false).GetBytes(lines[index]),
                "hex" => new UTF8Encoding(false).GetBytes(HexRepresentation.ToHexText(encoding.GetBytes(lines[index]))),
                _ => encoding.GetBytes(lines[index]),
            };
            await stream.WriteAsync(payload, token).ConfigureAwait(false);
            await stream.WriteAsync(newline, token).ConfigureAwait(false);
        }
    }
}
