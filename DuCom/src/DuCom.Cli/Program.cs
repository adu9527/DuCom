using System.Globalization;
using System.IO;
using System.Text.Json;
using DuCom.Automation;

if (args is [] or ["--help"])
{
    Console.WriteLine("""
        DuCom.exe --enable-control [--allow-serial-read] [--enable-write]
          --enable-control        expose same-user local named-pipe control
          --allow-serial-read     allow cached serial/session/log-file queries
          --enable-write          additionally allow write commands and background jobs
        ducomctl --pid <PID> <group> <verb> [arguments...]
        Output is JSON. Exit codes: 0 success, 2 rejected/invalid, 3 transport failure.

        Discovery and jobs:
          commands list [--details]
          job list | job status <id> | job cancel <id>
        Global view and settings (control only):
          view <sidebar|bottom-send|line-numbers|current-line|spaces|tabs> get|on|off
          settings <word-wrap|control-characters|font-size|pause-wheel|pause-focus|pause-hint> get
          settings list | settings get <key> | settings set <key> <value>
          settings reset <all|general|transport|receive-log|send|appearance>
          settings baud-add <rate> | settings baud-remove <rate> | settings baud-reset
          appearance theme <system|light|dark> | appearance language <zh-CN|en-US> | appearance skin <mica|acrylic|solid>
          config export <path> | config import <path>
        Ports and serial/sessions (requires --allow-serial-read or --enable-write):
          serial list | serial status COMn | session list | session status COMn [left|right]
          port hide|show COMn | port visibility <visible|all> | port restore-hidden
          port sort <name-asc|name-desc|connected-first> | port filter <serial|virtual> on|off | port refresh
          --enable-write only:
          serial open|close|configure COMn [left|right] ...
          serial send COMn [left|right] <str|hex> <payload> [newline]
          serial loop COMn [left|right] <str|hex> <payload> [newline] [intervalMs] [count]
          session close|select COMn [left|right] | session pane COMn <left|right>
          log clear COMn [left|right] | log save COMn [left|right] <text|hex|binary> <path> | log open <path>
        Log access (needs File > CLI log access in GUI, or --enable-write log acquire):
          log acquire COMn [left|right]              (only with --enable-write; returns a 10-minute RX handle)
          log tail <handle> <limit> | log next <handle> <cursor> <limit>
          log follow <handle> <limit> [intervalMs]   (client-side streaming NDJSON; Ctrl+C exits)
          Use - for handle to read one line from stdin. Limit: 1-100 segments.
        Command groups, shortcuts, history, tools:
          group list|get|status|create|rename|delete|import|export|targets|run|stop|send|select|command-add|command-delete
          shortcut list|set|enable|reset|reset-all
          history list|use|delete|clear
          telnet status|start|stop|bind|unbind
          monitor rules-list|clear|reload|rules-reset|export
          watchdog list|export|import|reset
          virtual status|list|install|remove|configure
          plugin list|menus|pending|open|enable|disable|restart|retry|uninstall|install|enable-all|disable-all|restore-embedded|apply-restart|invoke
        Blue-tooth (AB) toolchain and controlled firmware jobs (requires --enable-write):
          ab status|inspect|project-open|project-close|project-select|project-remark|configure
          ab build|flash|flash-file|recover|config-list|config-get|config-set|config-select
          ab sim-start|sim-status|sim-review|sim-cancel|sim-confirm-cancel|sim-complete
        BES exposure uses the plugin commands and plugin invoke (controlled background job).
        See commands list --details for the authoritative command/access catalog.
        """);
    return 0;
}

if (args is not ["--pid", var target, var group, var verb, .. var values] ||
    !int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0 ||
    !CommandRegistry.ValidPart(group) || !CommandRegistry.ValidPart(verb))
{
    Console.WriteLine("{\"success\":false,\"code\":\"INVALID_ARGUMENT\"}");
    return 2;
}

if (group == "log" && verb is "tail" or "next" && values is ["-", ..])
    values[0] = Console.ReadLine() ?? string.Empty;
if (group == "telnet" && verb == "start" && values is ["-"])
    values[0] = Console.ReadLine() ?? string.Empty;
ResolveCliPathArguments(group, verb, values);

if (group == "log" && verb == "follow")
    return await FollowLogAsync(pid, values);

var request = Request.Create($"{group}.{verb}", values);
(Reply result, int? exitCode) = await SendWithTimeoutAsync(pid, request, CancellationToken.None);
Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
return exitCode ?? (result.Success ? 0 : 2);

static async Task<(Reply Reply, int? ExitCode)> SendWithTimeoutAsync(int pid, Request request, CancellationToken global)
{
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(global);
    timeout.CancelAfter(TimeSpan.FromSeconds(5));
    try
    {
        return (await LocalPipe.SendAsync(pid, request, timeout.Token), null);
    }
    catch (OperationCanceledException) when (global.IsCancellationRequested)
    {
        return (Reply.Error(request, "CANCELLED"), 0);
    }
    catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException or JsonException)
    {
        Reply error = Reply.Error(request, ex switch
        {
            TimeoutException => "HOST_UNAVAILABLE",
            OperationCanceledException => "OPERATION_TIMEOUT",
            UnauthorizedAccessException => "PERMISSION_DENIED",
            InvalidDataException or JsonException => "INVALID_FRAME",
            _ => "TRANSPORT_ERROR",
        });
        return (error, 3);
    }
}

static async Task<int> FollowLogAsync(int pid, string[] values)
{
    if (values.Length is < 2 or > 3)
    {
        Console.WriteLine("{\"success\":false,\"code\":\"INVALID_ARGUMENT\"}");
        return 2;
    }
    string handle = values[0] == "-" ? Console.ReadLine() ?? string.Empty : values[0];
    string limit = values[1];
    int intervalMs = 500;
    if (values.Length == 3 &&
        (!int.TryParse(values[2], NumberStyles.None, CultureInfo.InvariantCulture, out intervalMs) ||
         intervalMs is < 100 or > 60_000))
    {
        Console.WriteLine("{\"success\":false,\"code\":\"INVALID_ARGUMENT\"}");
        return 2;
    }

    using CancellationTokenSource stop = new();
    ConsoleCancelEventHandler cancel = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        stop.Cancel();
    };
    Console.CancelKeyPress += cancel;
    try
    {
        Request firstRequest = Request.Create("log.tail", handle, limit);
        (Reply first, int? firstExit) = await SendWithTimeoutAsync(pid, firstRequest, stop.Token);
        if (firstExit is not null)
        {
            if (stop.IsCancellationRequested) return 0;
            Console.WriteLine(JsonSerializer.Serialize(first, JsonSerializerOptions.Web));
            return firstExit.Value;
        }
        Console.WriteLine(JsonSerializer.Serialize(first, JsonSerializerOptions.Web));
        Console.Out.Flush();
        if (!first.Success) return 2;
        string? cursor = first.Data is { ValueKind: JsonValueKind.Object } data &&
                         data.TryGetProperty("nextCursor", out JsonElement cursorElement) &&
                         cursorElement.ValueKind == JsonValueKind.String
            ? cursorElement.GetString()
            : null;

        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(intervalMs, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
            Request request = cursor is null
                ? Request.Create("log.tail", handle, limit)
                : Request.Create("log.next", handle, cursor, limit);
            (Reply reply, int? exit) = await SendWithTimeoutAsync(pid, request, stop.Token);
            if (exit is not null)
            {
                if (stop.IsCancellationRequested) return 0;
                Console.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
                Console.Out.Flush();
                return exit.Value;
            }
            if (!reply.Success)
            {
                Console.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
                Console.Out.Flush();
                return 2;
            }
            int count = reply.Data is { ValueKind: JsonValueKind.Object } page &&
                        page.TryGetProperty("count", out JsonElement countElement) &&
                        countElement.TryGetInt32(out int parsedCount)
                ? parsedCount
                : 0;
            string? nextCursor = reply.Data is { ValueKind: JsonValueKind.Object } updated &&
                                 updated.TryGetProperty("nextCursor", out JsonElement nextElement) &&
                                 nextElement.ValueKind == JsonValueKind.String
                ? nextElement.GetString()
                : null;
            if (count > 0 || !string.Equals(cursor, nextCursor, StringComparison.Ordinal))
            {
                Console.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
                Console.Out.Flush();
            }
            cursor = nextCursor;
        }
        return 0;
    }
    finally
    {
        Console.CancelKeyPress -= cancel;
    }
}

static void ResolveCliPathArguments(string group, string verb, string[] values)
{
    int index = (group, verb) switch
    {
        ("config", "export" or "import") => 0,
        ("log", "open") => 0,
        ("log", "save") => values.Length >= 3 ? values.Length - 1 : -1,
        ("group", "export") => 1,
        ("group", "import") => 0,
        ("plugin", "install") => 0,
        ("monitor", "export") => 1,
        ("watchdog", "export" or "import") => 0,
        ("ab", "project-open" or "inspect" or "build" or "flash" or "flash-file" or "sim-start"
            or "config-list" or "config-get" or "config-set" or "config-select") => 0,
        _ => -1,
    };
    if (index < 0 || index >= values.Length) return;
    string value = values[index];
    if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-')) return;
    try
    {
        if (!Path.IsPathFullyQualified(value))
            values[index] = Path.GetFullPath(value);
    }
    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
    {
    }
}
