using System.IO;
using System.IO.Pipes;
using System.Text;
using DuCom.Plugin;

namespace DuCom.PluginWorker;

/// <summary>
/// Worker-mode entry for the self-hosted plugin runner. Runs inside the sandboxed child
/// process (the same executable as the host, spawned with --plugin-worker). Reads the
/// one-time startup configuration from stdin (never from the command line), connects to
/// the host's named pipe, and hands control to the SDK runner which loads the plugin
/// assembly in its own AssemblyLoadContext.
/// </summary>
internal static class PluginWorkerMain
{
    public static int Run()
    {
        try
        {
            Trace("Entered worker mode.");
            string json = ReadStdinToEnd();
            PluginWorkerStartup startup = PluginWorkerStartup.ParseJson(json);
            Trace("Parsed worker startup configuration.");
            using NamedPipeClientStream pipe = new(
                ".",
                startup.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            pipe.Connect((int)TimeSpan.FromSeconds(15).TotalMilliseconds);
            Trace("Connected to the host.");
            int exit = PluginWorkerRunner.RunAsync(pipe, startup).GetAwaiter().GetResult();
            Trace($"Worker exited. ExitCode={exit}.");
            return exit;
        }
        catch (Exception exception)
        {
            Trace($"Worker startup failed. Type={exception.GetType().Name}; HResult=0x{exception.HResult:X8}.");
            return -1;
        }
    }

    private static void Trace(string message)
    {
        try
        {
            string tracePath = Path.Combine(Path.GetTempPath(), $"ducom-worker-trace-{Environment.ProcessId}.log");
            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Diagnostics are optional. AppContainer may not be allowed to write here.
        }
    }

    private static string ReadStdinToEnd()
    {
        using Stream stdin = Console.OpenStandardInput();
        using MemoryStream buffer = new();
        stdin.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
