using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using DuCom.Automation;
using DuCom.Core.Parsing;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private void AddSerialSessionCommandSpecs(List<CommandSpec> specs, List<AsyncCommand> asyncCommands)
    {
        asyncCommands.Add(new AsyncCommand("serial.open", "serial open COMn", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments is not [string text] || !SerialSnapshotCommands.TryParsePort(text, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? existing, string? resolveError) = ResolveControlSession(port, null);
            if (resolveError == "AMBIGUOUS_SESSION") return Reply.Error(request, resolveError);
            if (existing is { IsOpen: true })
                return Reply.Ok(request, new { port, pane = PaneName(existing), isOpen = true, alreadyOpen = true });
            SessionViewModel? opened = await Workspace.OpenPortForControlAsync(port, token);
            if (opened is not { IsOpen: true })
            {
                if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
                if (AbLeases?.SnapshotHeldPorts([port])[0] == true) return Reply.Error(request, "PORT_LEASED");
                return Reply.Error(request, "OPEN_FAILED");
            }
            return Reply.Ok(request, new { port, pane = PaneName(opened), isOpen = true, alreadyOpen = false });
        }));

        asyncCommands.Add(new AsyncCommand("serial.close", "serial close COMn [left|right]", CommandAccess.Write, async (request, token) =>
        {
            if (!TryParseTarget(request.Arguments, out string portText, out string? paneText, out int consumed) || consumed != request.Arguments.Length)
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, ParsePane(paneText));
            if (session is null) return Reply.Error(request, error!);
            if (!session.IsOpen)
                return Reply.Ok(request, new { port, pane = PaneName(session), isOpen = false, alreadyClosed = true });
            if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");
            try
            {
                await session.CloseAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (InvalidOperationException) { return Reply.Error(request, "SESSION_NOT_OPEN"); }
            return session.IsOpen
                ? Reply.Error(request, "CLOSE_FAILED")
                : Reply.Ok(request, new { port, pane = PaneName(session), isOpen = false, alreadyClosed = false });
        }));

        asyncCommands.Add(new AsyncCommand("serial.configure", "serial configure COMn [left|right] key=value...", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments.Length < 2) return Reply.Error(request, "INVALID_ARGUMENT");
            if (!SerialSnapshotCommands.TryParsePort(request.Arguments[0], out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            int index = 1;
            SerialSnapshotPane? pane = null;
            if (request.Arguments[index] is "left" or "right")
            {
                pane = ParsePane(request.Arguments[index]);
                index++;
            }
            if (index >= request.Arguments.Length) return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, pane);
            if (session is null) return Reply.Error(request, error!);
            if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");

            Dictionary<string, string> values = new(StringComparer.Ordinal);
            for (; index < request.Arguments.Length; index++)
            {
                string tokenText = request.Arguments[index];
                int separator = tokenText.IndexOf('=');
                if (separator <= 0 || separator == tokenText.Length - 1) return Reply.Error(request, "INVALID_ARGUMENT");
                string key = tokenText[..separator];
                string value = tokenText[(separator + 1)..];
                if (!char.IsAsciiLetterLower(key[0]) || key.Any(character => !char.IsAsciiLetterLower(character) && character != '-'))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!values.TryAdd(key, value)) return Reply.Error(request, "INVALID_ARGUMENT");
            }
            if (!TryBuildSessionUpdate(session, values, out SerialPortSettings updated, out bool transportChanged,
                    out List<Action<SessionViewModel>> preferenceUpdates, out string? parseError))
                return Reply.Error(request, parseError ?? "INVALID_ARGUMENT");

            try
            {
                if (transportChanged)
                {
                    await session.ApplySettingsAsync(updated, token);
                }
                foreach (Action<SessionViewModel> apply in preferenceUpdates) apply(session);
                if (transportChanged) Workspace.RememberPortOverride(session.PortName, updated);
                else Workspace.RememberPortOverride(session.PortName);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                return Reply.Error(request, "CONFIGURE_FAILED");
            }

            return Reply.Ok(request, ControlSessionSummary(session));
        }));

        asyncCommands.Add(new AsyncCommand("serial.send", "serial send COMn [left|right] <str|hex> <payload> [newline]", CommandAccess.Write, async (request, token) =>
        {
            if (request.Arguments.Length is < 3 or > 6) return Reply.Error(request, "INVALID_ARGUMENT");
            int index = 0;
            if (!SerialSnapshotCommands.TryParsePort(request.Arguments[index++], out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            SerialSnapshotPane? pane = null;
            if (index < request.Arguments.Length && request.Arguments[index] is "left" or "right")
                pane = ParsePane(request.Arguments[index++]);
            if (request.Arguments.Length - index is < 2 or > 3) return Reply.Error(request, "INVALID_ARGUMENT");
            string modeText = request.Arguments[index++];
            string payload = request.Arguments[index++];
            string? newlineText = index < request.Arguments.Length ? request.Arguments[index] : null;
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? resolveError) = ResolveControlSession(port, pane);
            if (session is null) return Reply.Error(request, resolveError!);
            if (!session.IsOpen) return Reply.Error(request, "SESSION_NOT_OPEN");
            if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");
            if (!TryValidateSend(session, modeText, payload, newlineText, out SendMode mode, out NewlinePolicy newline,
                    out int bytes, out string? sendError))
                return Reply.Error(request, sendError!);
            try
            {
                await session.WorkspaceSession.SendAsync(mode, payload, newline, token);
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
                mode = mode == SendMode.Hex ? "hex" : "str",
                bytes,
            });
        }));

        specs.Add(new CommandSpec("serial.loop", "serial loop COMn [left|right] <str|hex> <payload> [newline] [intervalMs] [count]",
            request =>
            {
                if (!TryParseLoopArguments(request.Arguments, out string port, out SerialSnapshotPane? pane,
                        out string modeText, out string payload, out string? newlineText, out int intervalMs,
                        out int count))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
                (SessionViewModel? session, string? resolveError) = ResolveControlSession(port, pane);
                if (session is null) return Reply.Error(request, resolveError!);
                if (!session.IsOpen) return Reply.Error(request, "SESSION_NOT_OPEN");
                if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");
                if (!TryValidateSend(session, modeText, payload, newlineText, out SendMode mode, out NewlinePolicy newline,
                        out _, out string? sendError))
                    return Reply.Error(request, sendError!);

                return StartControlJob(request, "serial.loop", async token =>
                {
                    int sent = 0;
                    try
                    {
                        while (count == 0 || sent < count)
                        {
                            token.ThrowIfCancellationRequested();
                            await DispatchControlAsync(async () =>
                            {
                                if (!Workspace.Sessions.Contains(session) || !session.IsOpen)
                                    throw new InvalidOperationException("SESSION_NOT_OPEN");
                                await session.WorkspaceSession.SendAsync(mode, payload, newline, token);
                                return true;
                            });
                            sent++;
                            if (count == 0 || sent < count)
                                await Task.Delay(intervalMs, token);
                        }
                        return JobResult.Success(new
                        {
                            port,
                            pane = PaneName(session),
                            mode = mode == SendMode.Hex ? "hex" : "str",
                            sent,
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return JobResult.Cancelled();
                    }
                    catch (InvalidOperationException)
                    {
                        return sent > 0 ? JobResult.Unknown("PARTIAL_SEND") : JobResult.Failure("SESSION_NOT_OPEN");
                    }
                    catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
                    {
                        return sent > 0 ? JobResult.Unknown("PARTIAL_SEND") : JobResult.Failure("SEND_FAILED");
                    }
                });
            }, CommandAccess.Write));

        asyncCommands.Add(new AsyncCommand("session.close", "session close COMn [left|right]", CommandAccess.Write, async (request, token) =>
        {
            if (!TryParseTarget(request.Arguments, out string portText, out string? paneText, out int consumed) || consumed != request.Arguments.Length)
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, ParsePane(paneText));
            if (session is null) return Reply.Error(request, error!);
            if (session.IsBusy) return Reply.Error(request, "SESSION_BUSY");
            string pane = PaneName(session);
            bool closed = await Workspace.CloseSessionForControlAsync(session, token);
            if (!closed) return Reply.Error(request, "CLOSE_FAILED");
            if (_grant is not null) DropGrant();
            return Reply.Ok(request, new { port, pane, closed = true });
        }));

        specs.Add(new CommandSpec("session.select", "session select COMn [left|right]", request =>
        {
            if (!TryParseTarget(request.Arguments, out string portText, out string? paneText, out int consumed) || consumed != request.Arguments.Length)
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, ParsePane(paneText));
            if (session is null) return Reply.Error(request, error!);
            Workspace.Activate(session);
            return Reply.Ok(request, new
            {
                port,
                pane = PaneName(session),
                isOpen = session.IsOpen,
                active = true,
            });
        }, CommandAccess.Write));

        specs.Add(new CommandSpec("session.pane", "session pane COMn <left|right>", request =>
        {
            if (request.Arguments is not [string portText, string side] || side is not ("left" or "right") ||
                !SerialSnapshotCommands.TryParsePort(portText, out string port, out _))
                return Reply.Error(request, "INVALID_ARGUMENT");
            if (!IsControlPortVisible(port)) return Reply.Error(request, "PORT_NOT_FOUND");
            (SessionViewModel? session, string? error) = ResolveControlSession(port, null);
            if (session is null) return Reply.Error(request, error!);
            if (!Workspace.MoveSessionToPaneForControl(session, side == "right", out string moveError))
                return Reply.Error(request, moveError);
            return Reply.Ok(request, new
            {
                port,
                pane = side,
                moved = true,
            });
        }, CommandAccess.Write));
    }

    private bool IsControlPortVisible(string port)
    {
        if (!_livePortNames.Contains(port, StringComparer.OrdinalIgnoreCase)) return false;
        if (_hiddenPorts.Contains(port)) return false;
        return AvailablePorts.Any(item => string.Equals(item.PortName, port, StringComparison.OrdinalIgnoreCase) &&
            !item.IsHidden);
    }

    private (SessionViewModel? Session, string? Error) ResolveControlSession(string port, SerialSnapshotPane? pane)
    {
        SessionViewModel[] matches = [.. Workspace.Sessions.Where(session =>
            string.Equals(session.PortName, port, StringComparison.OrdinalIgnoreCase))];
        if (pane is { } requested)
        {
            matches = [.. matches.Where(session => (session.IsInRightPane ? SerialSnapshotPane.Right : SerialSnapshotPane.Left) == requested)];
        }
        if (matches.Length == 0) return (null, "SESSION_NOT_FOUND");
        if (matches.Length > 1) return (null, "AMBIGUOUS_SESSION");
        return (matches[0], null);
    }

    private static SerialSnapshotPane? ParsePane(string? text) => text switch
    {
        "left" => SerialSnapshotPane.Left,
        "right" => SerialSnapshotPane.Right,
        _ => null,
    };

    private static string PaneName(SessionViewModel session) => session.IsInRightPane ? "right" : "left";

    private static bool TryParseTarget(string[] arguments, out string portText, out string? paneText,
        out int consumed)
    {
        portText = string.Empty;
        paneText = null;
        consumed = 0;
        if (arguments.Length is < 1 or > 2) return false;
        portText = arguments[0];
        consumed = 1;
        if (arguments.Length == 2)
        {
            paneText = arguments[1];
            consumed = 2;
            if (paneText is not ("left" or "right")) return false;
        }
        return true;
    }

    private static bool TryValidateSend(SessionViewModel session, string modeText, string payload,
        string? newlineText, out SendMode mode, out NewlinePolicy newline, out int bytes, out string? error)
    {
        mode = SendMode.Str;
        newline = NewlinePolicy.None;
        bytes = 0;
        error = null;
        switch (modeText)
        {
            case "str": mode = SendMode.Str; break;
            case "hex": mode = SendMode.Hex; break;
            default: error = SerialActionCodes.InvalidMode; return false;
        }
        if (newlineText is not null && !TryParseNewline(newlineText, out newline))
        {
            error = SerialActionCodes.InvalidNewline;
            return false;
        }
        if (payload.Length is 0)
        {
            error = SerialActionCodes.PayloadEmpty;
            return false;
        }
        if (payload.Length > SerialActionPolicy.MaxInputUtf16Units)
        {
            error = SerialActionCodes.InputTooLong;
            return false;
        }
        try
        {
            byte[] encoded = mode == SendMode.Hex
                ? SendPayloadEncoder.EncodeHex(payload, newline)
                : SendPayloadEncoder.EncodeString(payload, StrictControlEncoding(session.WorkspaceSession.Settings.EncodingName), newline);
            if (encoded.Length == 0)
            {
                error = SerialActionCodes.PayloadEmpty;
                return false;
            }
            if (encoded.Length > SerialActionPolicy.MaxPayloadBytes)
            {
                error = SerialActionCodes.PayloadTooLarge;
                return false;
            }
            bytes = encoded.Length;
            return true;
        }
        catch (FormatException)
        {
            error = SerialActionCodes.InvalidHex;
            return false;
        }
        catch (EncoderFallbackException)
        {
            error = SerialActionCodes.InvalidText;
            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            error = SerialActionCodes.InvalidText;
            return false;
        }
    }

    private static Encoding StrictControlEncoding(string encodingName)
    {
        Encoding encoding = string.Equals(encodingName, "utf-8", StringComparison.OrdinalIgnoreCase)
            ? new UTF8Encoding(false, true)
            : Encoding.GetEncoding(encodingName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        return encoding;
    }

    private static bool TryParseNewline(string text, out NewlinePolicy newline)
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

    private static bool TryParseLoopArguments(string[] arguments, out string port, out SerialSnapshotPane? pane,
        out string modeText, out string payload, out string? newlineText, out int intervalMs, out int count)
    {
        port = string.Empty;
        pane = null;
        modeText = string.Empty;
        payload = string.Empty;
        newlineText = null;
        intervalMs = 1000;
        count = 0;

        int index = 0;
        if (arguments.Length < 3 || !SerialSnapshotCommands.TryParsePort(arguments[index++], out port, out _))
            return false;
        if (index < arguments.Length && arguments[index] is "left" or "right")
        {
            pane = ParsePane(arguments[index++]);
        }
        if (arguments.Length - index < 2) return false;
        modeText = arguments[index++];
        payload = arguments[index++];
        string[] rest = arguments[index..];
        if (rest.Length > 3) return false;
        int position = 0;
        if (position < rest.Length && rest[position] is "none" or "cr" or "lf" or "crlf")
        {
            newlineText = rest[position++];
        }
        if (position < rest.Length)
        {
            if (!int.TryParse(rest[position], NumberStyles.None, CultureInfo.InvariantCulture, out intervalMs) ||
                intervalMs is < 50 or > 3_600_000)
                return false;
            position++;
        }
        if (position < rest.Length)
        {
            if (!int.TryParse(rest[position], NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count is < 0 or > 1_000_000)
                return false;
            position++;
        }
        return position == rest.Length;
    }

    private static bool TryBuildSessionUpdate(SessionViewModel session, IReadOnlyDictionary<string, string> values,
        out SerialPortSettings updated, out bool transportChanged, out List<Action<SessionViewModel>> preferenceUpdates,
        out string? error)
    {
        updated = session.WorkspaceSession.Settings;
        transportChanged = false;
        preferenceUpdates = [];
        error = null;
        foreach ((string key, string value) in values)
        {
            switch (key)
            {
                case "baud":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int baud) || baud is < 1 or > 4_000_000)
                        { error = "INVALID_BAUD_RATE"; return false; }
                    updated = updated with { BaudRate = baud };
                    transportChanged = true;
                    break;
                case "data-bits":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int dataBits) || dataBits is < 5 or > 8)
                        { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { DataBits = dataBits };
                    transportChanged = true;
                    break;
                case "stop-bits":
                    StopBits stopBits = value switch
                    {
                        "one" => StopBits.One,
                        "two" => StopBits.Two,
                        "one-point-five" => StopBits.OnePointFive,
                        _ => (StopBits)(-1),
                    };
                    if ((int)stopBits < 0) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { StopBits = stopBits };
                    transportChanged = true;
                    break;
                case "parity":
                    Parity? parity = value switch
                    {
                        "none" => Parity.None,
                        "odd" => Parity.Odd,
                        "even" => Parity.Even,
                        "mark" => Parity.Mark,
                        "space" => Parity.Space,
                        _ => null,
                    };
                    if (parity is null) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { Parity = parity.Value };
                    transportChanged = true;
                    break;
                case "handshake":
                    Handshake? handshake = value switch
                    {
                        "none" => Handshake.None,
                        "x-on-x-off" => Handshake.XOnXOff,
                        "request-to-send" => Handshake.RequestToSend,
                        "request-to-send-x-on-x-off" => Handshake.RequestToSendXOnXOff,
                        _ => null,
                    };
                    if (handshake is null) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { Handshake = handshake.Value };
                    transportChanged = true;
                    break;
                case "encoding":
                    string? canonical = SettingsCatalog.EncodingOptions.FirstOrDefault(option =>
                        string.Equals(option, value, StringComparison.OrdinalIgnoreCase));
                    if (canonical is null) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { EncodingName = canonical };
                    transportChanged = true;
                    break;
                case "dtr":
                    if (!TryParseToggle(value, out bool dtr)) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { DtrEnable = dtr };
                    transportChanged = true;
                    break;
                case "rts":
                    if (!TryParseToggle(value, out bool rts)) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { RtsEnable = rts };
                    transportChanged = true;
                    break;
                case "discard-null":
                    if (!TryParseToggle(value, out bool discard)) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { DiscardNull = discard };
                    transportChanged = true;
                    break;
                case "reply-on-new-line":
                    if (!TryParseToggle(value, out bool replyOnNewLine)) { error = "INVALID_ARGUMENT"; return false; }
                    updated = updated with { ReplyOnNewLine = replyOnNewLine };
                    transportChanged = true;
                    break;
                case "auto-reconnect":
                    if (!TryParseToggle(value, out bool reconnect)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.AutoReconnect = reconnect);
                    break;
                case "receive-mode":
                    ReceiveDisplayMode? receive = value switch
                    {
                        "str" => ReceiveDisplayMode.Str,
                        "hex" => ReceiveDisplayMode.Hex,
                        _ => null,
                    };
                    if (receive is null) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.ReceiveMode = receive.Value);
                    break;
                case "timestamp":
                    if (!TryParseToggle(value, out bool timestamp)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.TimestampEnabled = timestamp);
                    break;
                case "logging":
                    if (!TryParseToggle(value, out bool logging)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.LoggingEnabled = logging);
                    break;
                case "follow-end":
                    if (!TryParseToggle(value, out bool follow)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.FollowEnd = follow);
                    break;
                case "filter":
                    if (!TryParseToggle(value, out bool filter)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.FilterEnabled = filter);
                    break;
                case "send-mode":
                    SendMode? sendMode = value switch
                    {
                        "str" => SendMode.Str,
                        "hex" => SendMode.Hex,
                        _ => null,
                    };
                    if (sendMode is null) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.SendMode = sendMode.Value);
                    break;
                case "newline":
                    if (!TryParseNewline(value, out NewlinePolicy newline)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.Newline = newline);
                    break;
                case "bottom-send":
                    if (!TryParseToggle(value, out bool bottomSend)) { error = "INVALID_ARGUMENT"; return false; }
                    preferenceUpdates.Add(target => target.IsBottomSendVisible = bottomSend);
                    break;
                default:
                    error = "INVALID_ARGUMENT";
                    return false;
            }
        }
        return true;
    }

    private static bool TryParseToggle(string value, out bool result)
    {
        result = value is "on" or "true" or "1";
        return value is "on" or "off" or "true" or "false" or "1" or "0";
    }

    private static object ControlSessionSummary(SessionViewModel session)
    {
        SerialPortSettings settings = session.WorkspaceSession.Settings;
        return new
        {
            port = settings.PortName,
            pane = PaneName(session),
            isOpen = session.IsOpen,
            isBusy = session.IsBusy,
            baudRate = settings.BaudRate,
            dataBits = settings.DataBits,
            stopBits = settings.StopBits.ToString(),
            parity = settings.Parity.ToString(),
            handshake = settings.Handshake.ToString(),
            encoding = settings.EncodingName,
            dtr = settings.DtrEnable,
            rts = settings.RtsEnable,
            discardNull = settings.DiscardNull,
            replyOnNewLine = settings.ReplyOnNewLine,
            autoReconnect = session.AutoReconnect,
            receiveMode = session.ReceiveMode.ToString(),
            timestamp = session.TimestampEnabled,
            logging = session.LoggingEnabled,
            followEnd = session.FollowEnd,
            filter = session.FilterEnabled,
            sendMode = session.SendMode.ToString(),
            newline = session.Newline.ToString(),
            bottomSend = session.IsBottomSendVisible,
        };
    }
}
