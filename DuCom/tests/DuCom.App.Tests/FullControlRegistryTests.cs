using System.IO;
using System.IO.Ports;
using System.Text.Json;
using System.Text.RegularExpressions;
using DuCom.Automation;
using DuCom.Core.Parsing;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Services;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class FullControlRegistryTests
{
    private sealed class EmptyPortDiscovery : IPortDiscovery
    {
        public IReadOnlyList<string> GetPortNames() => [];
    }

    private static ConfigurationSnapshot IsolatedSnapshot(string temp) => new(
        BaudRate: 115200,
        DataBits: 8,
        StopBits: StopBits.One,
        Parity: Parity.None,
        Handshake: Handshake.None,
        EncodingName: "utf-8",
        ReceiveMode: ReceiveDisplayMode.Str,
        TimestampEnabled: false,
        LoggingEnabled: false,
        LogDirectory: Path.Combine(temp, "Logs"),
        SendMode: SendMode.Str,
        Newline: NewlinePolicy.None,
        AutoBackupEnabled: false,
        AutoCheckUpdates: false,
        Language: "en-US",
        ThemeMode: "Dark");

    private static readonly string[] ExpectedCommands =
    [
        "commands.list", "view.sidebar", "settings.list", "settings.set", "config.import",
        "serial.open", "serial.close", "serial.configure", "serial.send", "serial.loop",
        "session.close", "session.select", "session.pane", "port.refresh",
        "log.acquire", "log.save", "log.open",
        "group.create", "group.run", "group.send", "shortcut.set", "history.list",
        "telnet.start", "monitor.export", "watchdog.import", "virtual.install",
        "plugin.list", "plugin.invoke", "plugin.apply-restart",
        "ab.inspect", "ab.sim-start", "ab.build", "ab.flash", "ab.config-set",
        "job.list", "job.status", "job.cancel",
    ];

    [Fact]
    public void FullRegistryRegistersUniqueCommandsAndSettingsRoundTrip() => WpfTestDispatcher.Run(() =>
    {
        string temp = Path.Combine(Path.GetTempPath(), "DuCom-FullControl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? previousSmoke = AppSettingsService.SmokeDataDirectory;
        MainViewModel? viewModel = null;
        try
        {
            AppSettingsService.SmokeDataDirectory = temp;
            ConfigurationSnapshotIo.Export(AppSettingsService.SettingsFilePath, IsolatedSnapshot(temp));

            viewModel = new MainViewModel(new EmptyPortDiscovery(),
                _ => throw new NotSupportedException("No session is created in this registry test."));
            viewModel.ConfigureFullControl(writesEnabled: true, serialReadEnabled: true);
            viewModel.EnableLogSharingMenu();
            viewModel.EnableSerialSnapshotQueries(() => new SerialSnapshot([], [], new Dictionary<string, SerialSnapshotLeaseState>()));

            CommandRegistry registry = viewModel.ControlCommands;
            Reply details = registry.Dispatch(Request.Create("commands.list", "--details"));
            Assert.True(details.Success, details.Code);
            JsonElement[] items = [.. details.Data!.Value.EnumerateArray()];
            string[] ids = [.. items.Select(item => item.GetProperty("id").GetString()!)];
            Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
            Assert.All(ids, id => Assert.Matches(new Regex(@"\A[a-z][a-z0-9-]*\.[a-z][a-z0-9-]*\z"), id));
            Assert.True(ids.Length == 130, $"Expected the full catalog (130 commands), found {ids.Length} commands.");
            foreach (string expected in ExpectedCommands) Assert.Contains(expected, ids);
            Assert.DoesNotContain("log.tail", ids);
            Assert.DoesNotContain("log.next", ids);
            Assert.All(items, item =>
            {
                Assert.NotEqual("LocalOnly", item.GetProperty("access").GetString());
                Assert.True(item.TryGetProperty("usage", out JsonElement usage) &&
                            !string.IsNullOrWhiteSpace(usage.GetString()));
            });
            Assert.Contains(items, item => item.GetProperty("id").GetString() == "serial.open" &&
                                           item.GetProperty("access").GetString() == "Write" &&
                                           item.GetProperty("isAsync").GetBoolean());
            Assert.Contains(items, item => item.GetProperty("id").GetString() == "ab.build" &&
                                           item.GetProperty("access").GetString() == "Write" &&
                                           !item.GetProperty("isAsync").GetBoolean());

            Reply baud = registry.Dispatch(Request.Create("settings.get", "baud-rate"));
            Assert.True(baud.Success);
            Assert.Equal(115200, baud.Data!.Value.GetProperty("value").GetInt32());

            Reply wrap = registry.Dispatch(Request.Create("settings.set", "word-wrap", "on"));
            Assert.True(wrap.Success, wrap.Code);
            Assert.True(wrap.Data!.Value.GetProperty("value").GetBoolean());
            Assert.True(viewModel.WordWrap);

            Reply setBaud = registry.Dispatch(Request.Create("settings.set", "baud-rate", "921600"));
            Assert.True(setBaud.Success, setBaud.Code);
            Assert.Equal(921600, viewModel.BaudRate);

            Reply jobs = registry.Dispatch(Request.Create("job.list"));
            Assert.True(jobs.Success);
            Assert.Equal(0, jobs.Data!.Value.GetProperty("jobs").GetArrayLength());

            Reply settings = registry.Dispatch(Request.Create("settings.list"));
            Assert.True(settings.Success);
            JsonElement[] rows = [.. settings.Data!.Value.GetProperty("settings").EnumerateArray()];
            Assert.Contains(rows, row => row.GetProperty("key").GetString() == "theme" &&
                                         row.GetProperty("value").ValueKind == JsonValueKind.String);
            Assert.Contains(rows, row => row.GetProperty("key").GetString() == "baud-rate" &&
                                         row.GetProperty("value").GetInt32() == 921600);

            string exported = Path.Combine(temp, "settings-export.json");
            Reply exportedReply = registry.Dispatch(Request.Create("config.export", exported));
            Assert.True(exportedReply.Success, exportedReply.Code);
            Assert.True(File.Exists(exported));
            Assert.Equal(921600, viewModel.BaudRate);
            Assert.True(registry.Dispatch(Request.Create("settings.set", "baud-rate", "115200")).Success);
            Assert.Equal(115200, viewModel.BaudRate);
            Reply importedReply = registry.Dispatch(Request.Create("config.import", exported));
            Assert.True(importedReply.Success, importedReply.Code);
            Assert.Equal(921600, viewModel.BaudRate);

            Reply create = registry.Dispatch(Request.Create("group.create", "Cli Group"));
            Assert.True(create.Success, create.Code);
            string groupId = create.Data!.Value.GetProperty("id").GetString()!;
            Reply addCommand = registry.Dispatch(Request.Create("group.command-add", groupId, "Ping", "AT", "str", "crlf", "10"));
            Assert.True(addCommand.Success, addCommand.Code);
            string commandId = addCommand.Data!.Value.GetProperty("id").GetString()!;
            Reply group = registry.Dispatch(Request.Create("group.get", groupId));
            Assert.True(group.Success);
            Assert.Equal("Cli Group", group.Data!.Value.GetProperty("name").GetString());
            Assert.Equal(1, group.Data!.Value.GetProperty("commands").GetArrayLength());
            string groupExport = Path.Combine(temp, "group.json");
            Assert.True(registry.Dispatch(Request.Create("group.export", groupId, groupExport)).Success);
            Assert.True(registry.Dispatch(Request.Create("group.command-delete", groupId, commandId)).Success);
            Assert.Equal(0, registry.Dispatch(Request.Create("group.get", groupId)).Data!.Value.GetProperty("commands").GetArrayLength());
            Assert.True(registry.Dispatch(Request.Create("group.rename", groupId, "Cli Renamed")).Success);
            Reply importedGroup = registry.Dispatch(Request.Create("group.import", groupExport));
            Assert.True(importedGroup.Success, importedGroup.Code);

            Assert.Equal("PLUGIN_HOST_UNAVAILABLE", registry.Dispatch(Request.Create("plugin.list")).Code);
            Assert.True(registry.Dispatch(Request.Create("ab.status")).Success);
            Assert.Equal("PORT_NOT_FOUND", registry.Dispatch(Request.Create("log.acquire", "COM9")).Code);
        }
        finally
        {
            if (viewModel is not null)
            {
                viewModel.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            AppSettingsService.SmokeDataDirectory = previousSmoke;
            try { Directory.Delete(temp, recursive: true); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    });

    [Fact]
    public void ControlOnlyRegistryHidesWritesAndDeviceQueries() => WpfTestDispatcher.Run(() =>
    {
        string temp = Path.Combine(Path.GetTempPath(), "DuCom-ControlOnly-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? previousSmoke = AppSettingsService.SmokeDataDirectory;
        MainViewModel? viewModel = null;
        try
        {
            AppSettingsService.SmokeDataDirectory = temp;
            ConfigurationSnapshotIo.Export(AppSettingsService.SettingsFilePath, IsolatedSnapshot(temp));
            viewModel = new MainViewModel(new EmptyPortDiscovery(),
                _ => throw new NotSupportedException("No session is created in this registry test."));
            viewModel.ConfigureFullControl(writesEnabled: false, serialReadEnabled: false);
            viewModel.EnableLogSharingMenu();
            CommandRegistry registry = viewModel.ControlCommands;

            Reply details = registry.Dispatch(Request.Create("commands.list", "--details"));
            Assert.True(details.Success);
            JsonElement[] items = [.. details.Data!.Value.EnumerateArray()];
            Assert.All(items, item => Assert.NotEqual("Write", item.GetProperty("access").GetString()));
            Assert.DoesNotContain(items, item => item.GetProperty("id").GetString() == "settings.set");
            Assert.Equal("PERMISSION_DENIED",
                registry.DispatchRemoteAsync(Request.Create("settings.set", "word-wrap", "on"), default)
                    .GetAwaiter().GetResult().Code);
            Assert.False(viewModel.WordWrap);
            Assert.Equal("UNKNOWN_COMMAND", registry.Dispatch(Request.Create("serial.open", "COM1")).Code);
            Assert.Equal("UNKNOWN_COMMAND", registry.Dispatch(Request.Create("serial.list")).Code);
            Assert.Equal("UNKNOWN_COMMAND", registry.Dispatch(Request.Create("log.acquire", "COM1")).Code);
            Assert.Equal("PERMISSION_DENIED",
                registry.DispatchRemoteAsync(Request.Create("job.cancel", new string('a', 32)), default)
                    .GetAwaiter().GetResult().Code);
        }
        finally
        {
            viewModel?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            AppSettingsService.SmokeDataDirectory = previousSmoke;
            try { Directory.Delete(temp, recursive: true); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    });

    [Fact]
    public void AsyncWriteCommandsAndSimulationWorkThroughFullRegistry() => WpfTestDispatcher.RunAsync(async () =>
    {
        string temp = Path.Combine(Path.GetTempPath(), "DuCom-FullControlAsync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? previousSmoke = AppSettingsService.SmokeDataDirectory;
        MainViewModel? viewModel = null;
        try
        {
            AppSettingsService.SmokeDataDirectory = temp;
            ConfigurationSnapshotIo.Export(AppSettingsService.SettingsFilePath, IsolatedSnapshot(temp));
            viewModel = new MainViewModel(new EmptyPortDiscovery(),
                _ => throw new NotSupportedException("No session is created in this registry test."));
            viewModel.ConfigureFullControl(writesEnabled: true, serialReadEnabled: true);
            viewModel.EnableLogSharingMenu();
            viewModel.EnableSerialSnapshotQueries(() => new SerialSnapshot([], [], new Dictionary<string, SerialSnapshotLeaseState>()));
            CommandRegistry registry = viewModel.ControlCommands;

            Reply refresh = await registry.DispatchRemoteAsync(Request.Create("port.refresh"), default);
            Assert.True(refresh.Success, refresh.Code);
            Assert.True(refresh.Data!.Value.GetProperty("refreshed").GetBoolean());

            string project = Path.Combine(temp, "app.cbp");
            File.WriteAllText(project, "<CodeBlocks_project_file><Project><Option title='app'/><Build><Target title='Debug'><Option compiler='riscv32-v3'/><Option output='bin/app.bin'/></Target></Build></Project></CodeBlocks_project_file>");
            Reply inspect = await registry.DispatchRemoteAsync(Request.Create("ab.inspect", project, "Debug"), default);
            Assert.True(inspect.Success, inspect.Code);
            Assert.True(inspect.Data!.Value.GetProperty("succeeded").GetBoolean());
            Assert.True(inspect.Data!.Value.GetProperty("allowsSimulation").GetBoolean());

            Reply start = await registry.DispatchRemoteAsync(Request.Create("ab.sim-start", project, "Debug", "60"), default);
            Assert.True(start.Success, start.Code);
            Assert.Equal("AwaitingReview", start.Data!.Value.GetProperty("simulation").GetProperty("phase").GetString());
            Reply review = await registry.DispatchRemoteAsync(Request.Create("ab.sim-review", "approve"), default);
            Assert.True(review.Success, review.Code);
            Assert.Equal("Running", review.Data!.Value.GetProperty("simulation").GetProperty("phase").GetString());
            string digest = new('b', 64);
            Reply complete = await registry.DispatchRemoteAsync(Request.Create("ab.sim-complete", "0", digest, "8"), default);
            Assert.True(complete.Success, complete.Code);
            JsonElement result = complete.Data!.Value.GetProperty("simulation").GetProperty("result");
            Assert.True(result.GetProperty("simulationOnly").GetBoolean());
            Assert.False(result.GetProperty("downloadOutcomeInferred").GetBoolean());
            Assert.True(result.GetProperty("canReportBuildSucceededSimulated").GetBoolean());
            Assert.Equal("BUILD_SUCCEEDED_SIMULATED", result.GetProperty("code").GetString());
        }
        finally
        {
            if (viewModel is not null)
            {
                await viewModel.DisposeAsync();
            }
            AppSettingsService.SmokeDataDirectory = previousSmoke;
            try { Directory.Delete(temp, recursive: true); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    });
}
