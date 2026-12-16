using System.Text.Json;
using DuCom.Automation;

if (args is [] or ["--help"])
{
    Console.WriteLine("DuCom.exe --enable-control\nducomctl --pid <PID> commands list [--details]\nducomctl --pid <PID> view <sidebar|bottom-send|line-numbers|current-line|spaces|tabs> get|on|off (global)\nducomctl --pid <PID> settings <word-wrap|control-characters|font-size|pause-wheel|pause-focus|pause-hint> get\nducomctl --pid <PID> commands list --details (adds access/isAsync to id/usage)\nOptional: DuCom.exe --enable-control --allow-serial-read (same-user processes; exit DuCom to revoke)\nducomctl --pid <PID> serial list\nducomctl --pid <PID> serial status COMn\nducomctl --pid <PID> session list\nducomctl --pid <PID> session status COMn [left|right]\nCached DuCom state only; free means no DuCom lease, not OS availability.\nLog access: --enable-control plus File > CLI log access (10 minutes, RX only).\nducomctl --pid <PID> log tail <handle> <limit>\nducomctl --pid <PID> log next <handle> <cursor> <limit>\nUse - for handle to read it from stdin. Limit: 1-100 segments.\nOutput: JSON");
    return 0;
}

if (args is not ["--pid", var target, var group, var verb, .. var values] || !int.TryParse(target, out int pid) || pid <= 0 || !CommandRegistry.ValidPart(group) || !CommandRegistry.ValidPart(verb))
{
    Console.WriteLine("{\"success\":false,\"code\":\"INVALID_ARGUMENT\"}");
    return 2;
}
if (group == "log" && verb is "tail" or "next" && values is ["-", ..])
    values[0] = Console.ReadLine() ?? string.Empty;
var request = Request.Create($"{group}.{verb}", values);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
Reply result;
try
{
    result = await LocalPipe.SendAsync(pid, request, timeout.Token);
}
catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException or JsonException)
{
    result = Reply.Error(request, ex switch
    {
        TimeoutException => "HOST_UNAVAILABLE",
        OperationCanceledException => "OPERATION_TIMEOUT",
        UnauthorizedAccessException => "PERMISSION_DENIED",
        InvalidDataException or JsonException => "INVALID_FRAME",
        _ => "TRANSPORT_ERROR"
    });
    Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
    return 3;
}
Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
return result.Success ? 0 : 2;
