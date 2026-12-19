using System.Text.Json;
using System.Text.Json.Serialization;

namespace DuCom.Automation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Request(int SchemaVersion, Guid RequestId, string Command, string[] Arguments)
{
    public static Request Create(string command, params string[] arguments) => new(1, Guid.NewGuid(), command, arguments);
}

public sealed record Reply(int SchemaVersion, Guid RequestId, string Command, string Code, JsonElement? Data)
{
    public bool Success => Code == "OK";
    public static Reply Error(Request request, string code) => new(1, request.RequestId, request.Command, code, null);
    public static Reply Ok<T>(Request request, T data) => new(1, request.RequestId, request.Command, "OK", JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web));
}

// Access is assigned by the host, never deserialized from a client request.
// Write commands remain hidden and denied over IPC unless the host explicitly enables writes.
public enum CommandAccess { LocalOnly, ReadOnly, ViewState, Write }

public sealed record CommandSpec(string Id, string Usage, Func<Request, Reply> Execute,
    CommandAccess Access = CommandAccess.LocalOnly);

// Only short, cancellation-aware reads. Long-running jobs use the JobManager lifecycle.
public sealed record AsyncQuery(string Id, string Usage, Func<Request, CancellationToken, Task<Reply>> ExecuteAsync);

// Short cancellation-aware operations (including writes) whose result must be returned directly.
public sealed record AsyncCommand(string Id, string Usage, CommandAccess Access,
    Func<Request, CancellationToken, Task<Reply>> ExecuteAsync);

public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandSpec> _commands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AsyncQuery> _queries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AsyncCommand> _asyncCommands = new(StringComparer.Ordinal);
    private readonly bool _allowWrites;

    public CommandRegistry(
        IEnumerable<CommandSpec> commands,
        IEnumerable<AsyncQuery>? queries = null,
        IEnumerable<AsyncCommand>? asyncCommands = null,
        bool allowWrites = false)
    {
        _allowWrites = allowWrites;
        foreach (var item in commands) Register(item);
        Register(new("commands.list", "commands list [--details]", Describe, CommandAccess.ReadOnly));
        foreach (var query in queries ?? [])
        {
            Register(new(query.Id, query.Usage, r => Reply.Error(r, "ASYNC_REQUIRED"), CommandAccess.ReadOnly));
            _queries.Add(query.Id, query);
        }
        foreach (var command in asyncCommands ?? [])
        {
            Register(new(command.Id, command.Usage, r => Reply.Error(r, "ASYNC_REQUIRED"), command.Access));
            _asyncCommands.Add(command.Id, command);
        }
    }

    private void Register(CommandSpec spec)
    {
        if (spec.Id.Split('.') is not [var group, var verb] || !ValidPart(group) || !ValidPart(verb))
            throw new ArgumentException("Expected lower-case group.action with optional internal hyphens.", nameof(spec));
        _commands.Add(spec.Id, spec);
    }

    public static bool ValidPart(string part) => part.Length is > 0 and <= 48 && char.IsAsciiLetterLower(part[0]) &&
        part[^1] != '-' && !part.Contains("--", StringComparison.Ordinal) &&
        part.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    private Reply Describe(Request request)
    {
        var items = _commands.Values.Where(IsExposed).OrderBy(x => x.Id, StringComparer.Ordinal);
        return request.Arguments switch
        {
            [] => Reply.Ok(request, items.Select(x => new { x.Id, x.Usage })),
            ["--details"] => Reply.Ok(request, items.Select(x => new
            {
                x.Id,
                x.Usage,
                access = x.Access.ToString(),
                isAsync = _queries.ContainsKey(x.Id) || _asyncCommands.ContainsKey(x.Id),
            })),
            _ => Reply.Error(request, "INVALID_ARGUMENT")
        };
    }

    private bool IsExposed(CommandSpec spec) => spec.Access switch
    {
        CommandAccess.ReadOnly or CommandAccess.ViewState => true,
        CommandAccess.Write => _allowWrites,
        _ => false,
    };

    private static string? Invalid(Request request)
    {
        if (request.SchemaVersion != 1) return "VERSION_MISMATCH";
        return request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Command) || request.Arguments is null ||
            Array.Exists(request.Arguments, static x => x is null) ? "INVALID_ARGUMENT" : null;
    }

    // In-process GUI path, never expose this entry directly to IPC.
    public Reply Dispatch(Request request)
    {
        if (Invalid(request) is string code) return Reply.Error(request, code);
        return _commands.TryGetValue(request.Command, out var spec) ? spec.Execute(request) : Reply.Error(request, "UNKNOWN_COMMAND");
    }

    public async Task<Reply> DispatchRemoteAsync(Request request, CancellationToken token)
    {
        if (Invalid(request) is string code) return Reply.Error(request, code);
        if (!_commands.TryGetValue(request.Command, out var spec)) return Reply.Error(request, "UNKNOWN_COMMAND");
        if (!IsExposed(spec)) return Reply.Error(request, "PERMISSION_DENIED");
        if (token.IsCancellationRequested) return Reply.Error(request, "CANCELLED");
        try
        {
            Func<CancellationToken, Task<Reply>>? executeAsync = null;
            if (_asyncCommands.TryGetValue(request.Command, out AsyncCommand? asyncCommand))
            {
                executeAsync = ct => asyncCommand.ExecuteAsync(request, ct);
            }
            else if (_queries.TryGetValue(request.Command, out AsyncQuery? query))
            {
                executeAsync = ct => query.ExecuteAsync(request, ct);
            }

            if (executeAsync is null) return spec.Execute(request);
            Task<Reply> work = executeAsync(token);
            try { return await work.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return Reply.Error(request, "CANCELLED");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return Reply.Error(request, "CANCELLED"); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Reply.Error(request, "COMMAND_FAILED"); }
    }
}

public static class ViewCommands
{
    public static CommandSpec Sidebar(Func<bool> read, Action<bool> write) =>
        Boolean("view.sidebar", "view sidebar get|on|off", read, write);

    public static CommandSpec Boolean(string id, string usage, Func<bool> read, Action<bool> write)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        return new(id, usage, request =>
        {
            switch (request.Arguments)
            {
                case ["get"]: break;
                case ["on"]: if (!read()) write(true); break;
                case ["off"]: if (read()) write(false); break;
                default: return Reply.Error(request, "INVALID_ARGUMENT");
            }
            return Reply.Ok(request, new { visible = read() });
        }, CommandAccess.ViewState);
    }

    public static CommandSpec ReadSetting<T>(string id, Func<T> read) =>
        new(id, id.Replace('.', ' ') + " get", request => request.Arguments is ["get"]
            ? Reply.Ok(request, new { value = read() }) : Reply.Error(request, "INVALID_ARGUMENT"), CommandAccess.ReadOnly);
}
