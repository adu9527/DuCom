using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace DuCom.Automation;

public static class LocalPipe
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    private static string Name(int pid) => $"DuCom.Control.v1.{pid}";
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int Limit = 65536;

    private static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
        if (body.Length > Limit) throw new InvalidDataException();
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token) where T : class
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > Limit) throw new InvalidDataException();
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web) ?? throw new InvalidDataException();
    }

    public static async Task<Reply> SendAsync(int pid, Request request, CancellationToken token)
    {
        using NamedPipeClientStream pipe = new(".", Name(pid), PipeDirection.InOut, Options, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(1500, token).ConfigureAwait(false);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint actual) || actual != pid)
            throw new UnauthorizedAccessException("Unexpected pipe server.");
        await WriteAsync(pipe, request, token).ConfigureAwait(false);
        Reply reply = await ReadAsync<Reply>(pipe, token).ConfigureAwait(false);
        if (reply.RequestId != request.RequestId || reply.Command != request.Command || reply.SchemaVersion != 1)
            throw new InvalidDataException();
        return reply;
    }

    public static async Task ServeAsync(Func<Request, CancellationToken, Task<Reply>> execute, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using NamedPipeServerStream pipe = new(Name(Environment.ProcessId), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var request = await ReadAsync<Request>(pipe, timeout.Token).ConfigureAwait(false);
                    Reply reply;
                    using (var budget = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
                    {
                        budget.CancelAfter(TimeSpan.FromSeconds(2));
                        try { reply = await execute(request, budget.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (budget.IsCancellationRequested)
                        {
                            reply = Reply.Error(request, "OPERATION_TIMEOUT");
                        }
                        if (budget.IsCancellationRequested) reply = Reply.Error(request, "OPERATION_TIMEOUT");
                    }
                    await WriteAsync(pipe, reply, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or OperationCanceledException)
                {
                    // Drop malformed, disconnected or stalled clients without stopping the listener.
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
