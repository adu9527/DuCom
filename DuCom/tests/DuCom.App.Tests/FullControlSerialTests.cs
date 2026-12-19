using System.IO;
using System.IO.Ports;
using System.Reflection;
using System.Text.Json;
using DuCom.Automation;
using DuCom.Core.Parsing;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Core.Sessions;
using DuCom.Core.Storage;
using DuCom.Services;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class FullControlSerialTests
{
    private sealed class FixedPortDiscovery(string port) : IPortDiscovery
    {
        public IReadOnlyList<string> GetPortNames() => [port];
    }

    public class FakeWorkspaceSession : DispatchProxy
    {
        public static List<string> Unsupported { get; } = [];
        public SerialPortSettings Settings { get; set; } = SerialPortSettings.Default("COM1");
        public bool IsOpen { get; private set; }
        public Guid? Generation { get; private set; }
        public List<(SendMode Mode, string Text, NewlinePolicy Newline)> Sent { get; } = [];

        public static IWorkspaceSession Create(out FakeWorkspaceSession state)
        {
            IWorkspaceSession session = DispatchProxy.Create<IWorkspaceSession, FakeWorkspaceSession>();
            state = (FakeWorkspaceSession)(object)session;
            return session;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_Settings": return Settings;
                case "get_RuntimeId": return "fake-runtime";
                case "get_RuntimeGeneration": return Generation;
                case "get_Status":
                    return new SerialSessionStatusSnapshot(new PortLifecycleSnapshot(Settings.PortName,
                        IsOpen ? PortLifecycleState.Open : PortLifecycleState.Closed, 0, DateTimeOffset.UnixEpoch, null), null!, null);
                case "get_LogDirectory": return Path.GetTempPath();
                case "get_CurrentLogFilePath": return null;
                case "get_DisplayTaps": return null!;
                case "get_RawTaps": return null!;
                case "OpenAsync":
                    IsOpen = true;
                    Generation = Guid.NewGuid();
                    return Task.FromResult(PortCommandResult.Succeeded);
                case "CloseAsync":
                    IsOpen = false;
                    Generation = null;
                    return Task.FromResult(PortCommandResult.Succeeded);
                case "ApplySettingsAsync":
                    Settings = (SerialPortSettings)args![0]!;
                    return Task.CompletedTask;
                case "SendAsync":
                    Sent.Add(((SendMode)args![0]!, (string)args[1]!, (NewlinePolicy)args[2]!));
                    return ValueTask.CompletedTask;
                case "GetDisplaySnapshot":
                case "GetLatestDisplaySnapshot":
                    return new LineStoreSnapshot(null, null, 0, []);
                case "HasPendingDisplayDataOverLimit": return false;
                case "CreateLogSnapshotAsync":
                    return Task.FromResult<IReadOnlyList<DuCom.Core.Logging.SessionLogFileSnapshot>>([]);
                case "ClearDisplay":
                case "SetMemoryPressure":
                case "DisposeAsync": return targetMethod.Name == "DisposeAsync" ? ValueTask.CompletedTask : null;
                case "add_Warning":
                case "remove_Warning": return null;
                default:
                    Unsupported.Add(targetMethod?.Name ?? "<null>");
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }

    private static async Task<Reply> WaitForJobAsync(CommandRegistry registry, string jobId)
    {
        Reply status = await registry.DispatchRemoteAsync(Request.Create("job.status", jobId), default);
        for (int attempt = 0; attempt < 100 && status.Success &&
             !status.Data!.Value.GetProperty("isTerminal").GetBoolean(); attempt++)
        {
            await Task.Delay(25);
            status = await registry.DispatchRemoteAsync(Request.Create("job.status", jobId), default);
        }
        return status;
    }

    [Fact]
    public void SerialSessionLogAcquireAndStreamingFlowWorkThroughRegistry() => WpfTestDispatcher.RunAsync(async () =>
    {
        string temp = Path.Combine(Path.GetTempPath(), "DuCom-FullSerial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? previousSmoke = AppSettingsService.SmokeDataDirectory;
        MainViewModel? viewModel = null;
        try
        {
            AppSettingsService.SmokeDataDirectory = temp;
            ConfigurationSnapshot snapshot = new(
                BaudRate: 115200, DataBits: 8, StopBits: StopBits.One, Parity: Parity.None, Handshake: Handshake.None,
                EncodingName: "utf-8", ReceiveMode: ReceiveDisplayMode.Str, TimestampEnabled: false, LoggingEnabled: false,
                LogDirectory: Path.Combine(temp, "Logs"), SendMode: SendMode.Str, Newline: NewlinePolicy.None,
                AutoBackupEnabled: false, AutoCheckUpdates: false, Language: "en-US", ThemeMode: "Dark");
            ConfigurationSnapshotIo.Export(AppSettingsService.SettingsFilePath, snapshot);

            List<FakeWorkspaceSession> fakeSessions = [];
            viewModel = new MainViewModel(new FixedPortDiscovery("COM2"), options =>
            {
                IWorkspaceSession session = FakeWorkspaceSession.Create(out FakeWorkspaceSession state);
                state.Settings = options.PortSettings;
                fakeSessions.Add(state);
                return session;
            });
            viewModel.ConfigureFullControl(writesEnabled: true, serialReadEnabled: true);
            viewModel.EnableLogSharingMenu();
            viewModel.EnableSerialSnapshotQueries(() => new SerialSnapshot([], [], new Dictionary<string, SerialSnapshotLeaseState>()));
            CommandRegistry registry = viewModel.ControlCommands;

            Reply refresh = await registry.DispatchRemoteAsync(Request.Create("port.refresh"), default);
            Assert.True(refresh.Success, refresh.Code);
            Assert.True(viewModel.Workspace.IsDiscoveredForControl("COM2"), "workspace discovery missing");
            Reply open = await registry.DispatchRemoteAsync(Request.Create("serial.open", "COM2"), default);
            Assert.True(open.Success, $"{open.Code}; unsupported={string.Join(',', FakeWorkspaceSession.Unsupported)}; created={fakeSessions.Count}; opened={fakeSessions.FirstOrDefault()?.IsOpen}");
            Assert.False(open.Data!.Value.GetProperty("alreadyOpen").GetBoolean());
            FakeWorkspaceSession fake = Assert.Single(fakeSessions);
            Assert.True(fake.IsOpen);

            Reply configure = await registry.DispatchRemoteAsync(Request.Create(
                "serial.configure", "COM2", "baud=921600", "dtr=on", "receive-mode=hex", "auto-reconnect=on"), default);
            Assert.True(configure.Success, configure.Code);
            Assert.Equal(921600, configure.Data!.Value.GetProperty("baudRate").GetInt32());
            Assert.True(configure.Data!.Value.GetProperty("dtr").GetBoolean());
            Assert.Equal(921600, fake.Settings.BaudRate);
            Assert.True(fake.Settings.DtrEnable);

            Reply send = await registry.DispatchRemoteAsync(Request.Create("serial.send", "COM2", "str", "hello", "crlf"), default);
            Assert.True(send.Success, send.Code);
            Assert.Equal(7, send.Data!.Value.GetProperty("bytes").GetInt32());
            Assert.Equal((SendMode.Str, "hello", NewlinePolicy.CrLf), Assert.Single(fake.Sent));

            Reply loop = await registry.DispatchRemoteAsync(Request.Create(
                "serial.loop", "COM2", "str", "hi", "crlf", "50", "2"), default);
            Assert.True(loop.Success, loop.Code);
            string jobId = loop.Data!.Value.GetProperty("jobId").GetString()!;
            Reply jobStatus = await WaitForJobAsync(registry, jobId);
            Assert.True(jobStatus.Success, jobStatus.Code);
            Assert.Equal("Succeeded", jobStatus.Data!.Value.GetProperty("state").GetString());
            Assert.Equal(2, jobStatus.Data!.Value.GetProperty("result").GetProperty("sent").GetInt32());
            Assert.Equal(3, fake.Sent.Count);
            Assert.Equal((SendMode.Str, "hi", NewlinePolicy.CrLf), fake.Sent[1]);

            Reply acquire = await registry.DispatchRemoteAsync(Request.Create("log.acquire", "COM2"), default);
            Assert.True(acquire.Success, acquire.Code);
            string handle = acquire.Data!.Value.GetProperty("handle").GetString()!;
            Assert.Equal(48, handle.Length);
            CommandRegistry afterAcquire = viewModel.ControlCommands;
            Reply tail = await afterAcquire.DispatchRemoteAsync(Request.Create("log.tail", handle, "10"), default);
            Assert.True(tail.Success, tail.Code);
            Assert.Equal(0, tail.Data!.Value.GetProperty("count").GetInt32());
            Assert.Equal("PERMISSION_DENIED",
                (await afterAcquire.DispatchRemoteAsync(Request.Create("log.tail", new string('0', 48), "10"), default)).Code);

            Reply clear = await registry.DispatchRemoteAsync(Request.Create("log.clear", "COM2"), default);
            Assert.True(clear.Success, clear.Code);
            Assert.Equal("PERMISSION_DENIED",
                (await afterAcquire.DispatchRemoteAsync(Request.Create("log.tail", handle, "10"), default)).Code);
            CommandRegistry afterClear = viewModel.ControlCommands;
            Assert.DoesNotContain("log.tail",
                afterClear.Dispatch(Request.Create("commands.list")).Data!.Value.GetRawText(), StringComparison.Ordinal);

            Reply close = await afterClear.DispatchRemoteAsync(Request.Create("serial.close", "COM2"), default);
            Assert.True(close.Success, close.Code);
            Assert.False(fake.IsOpen);
            Assert.False(close.Data!.Value.GetProperty("isOpen").GetBoolean());
            Reply sessionClose = await afterClear.DispatchRemoteAsync(Request.Create("session.close", "COM2"), default);
            Assert.True(sessionClose.Success, sessionClose.Code);
            Assert.Empty(viewModel.Workspace.Sessions);
        }
        finally
        {
            if (viewModel is not null) await viewModel.DisposeAsync();
            AppSettingsService.SmokeDataDirectory = previousSmoke;
            try { Directory.Delete(temp, recursive: true); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    });
}
