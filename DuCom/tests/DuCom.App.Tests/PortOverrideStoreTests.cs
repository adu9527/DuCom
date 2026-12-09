using System.IO.Ports;
using System.Text;
using DuCom.Core.Parsing;
using DuCom.Core.Ports;
using DuCom.Core.Sending;
using DuCom.Services;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class PortOverrideStoreTests
{
    [Fact]
    public void ReplyLinePreferenceSurvivesSnapshotAndRemainsPerPort()
    {
        PortOverrideStore store = new();
        store.Remember("COM7", SerialPortSettings.Default("COM7") with { ReplyOnNewLine = true }, null, CreateDefaults());
        string json = System.Text.Json.JsonSerializer.Serialize(store.Capture([], CreateDefaults()));
        PortOverrideStore restored = new();
        restored.Replace(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, PortSettingSnapshot>>(json)!);
        Assert.True(restored.ApplyTransport("COM7", SerialPortSettings.Default("COM7"), CreateDefaults()).ReplyOnNewLine);
        Assert.False(restored.ApplyTransport("COM8", SerialPortSettings.Default("COM8"), CreateDefaults()).ReplyOnNewLine);
    }

    [Fact]
    public void ApplyTransportUsesOverrideAndPreservesUnsetDeviceFlags()
    {
        PortOverrideStore store = new();
        store.Replace(new Dictionary<string, PortSettingSnapshot>(StringComparer.OrdinalIgnoreCase)
        {
            ["com7"] = new(921600, 7, StopBits.Two, Parity.Even, Handshake.RequestToSend,
                Encoding.ASCII.WebName, DtrEnable: true),
        });
        SerialPortSettings defaults = SerialPortSettings.Default("COM7") with
        {
            RtsEnable = true,
            DiscardNull = true,
        };

        SerialPortSettings result = store.ApplyTransport("COM7", defaults, CreateDefaults());

        Assert.Equal(921600, result.BaudRate);
        Assert.Equal(7, result.DataBits);
        Assert.Equal(StopBits.Two, result.StopBits);
        Assert.Equal(Parity.Even, result.Parity);
        Assert.True(result.DtrEnable);
        Assert.True(result.RtsEnable);
        Assert.True(result.DiscardNull);
    }

    [Fact]
    public void RememberRetainsExistingSessionPreferencesWhenOnlyTransportChanges()
    {
        PortOverrideStore store = new();
        Guid projectId = Guid.NewGuid();
        store.Replace(new Dictionary<string, PortSettingSnapshot>
        {
            ["COM9"] = new(115200, 8, StopBits.One, Parity.None, Handshake.None, Encoding.UTF8.WebName,
                SendMode: SendMode.Hex, Newline: NewlinePolicy.CrLf, ReceiveMode: ReceiveDisplayMode.Hex,
                AutoReconnect: true, HighlightRuleProjectId: projectId),
        });
        SerialPortSettings changed = SerialPortSettings.Default("COM9") with { BaudRate = 460800 };

        store.Remember("COM9", changed, null, CreateDefaults());
        Dictionary<string, PortSettingSnapshot> captured = store.Capture([], CreateDefaults());

        PortSettingSnapshot result = captured["COM9"];
        Assert.Equal(460800, result.BaudRate);
        Assert.Equal(SendMode.Hex, result.SendMode);
        Assert.Equal(NewlinePolicy.CrLf, result.Newline);
        Assert.Equal(ReceiveDisplayMode.Hex, result.ReceiveMode);
        Assert.True(result.AutoReconnect);
        Assert.Equal(projectId, result.HighlightRuleProjectId);
    }

    [Fact]
    public void SendDraftCommandGroupAndSendPanelSwitchSurviveSnapshotAndStayPerPort()
    {
        PortOverrideStore store = new();
        Guid groupId = Guid.NewGuid();
        store.Replace(new Dictionary<string, PortSettingSnapshot>
        {
            ["COM5"] = new(115200, 8, StopBits.One, Parity.None, Handshake.None, Encoding.UTF8.WebName,
                CommandGroupId: groupId, BottomSendVisible: false, SendTextDraft: "55 AA 01 04"),
        });

        string json = System.Text.Json.JsonSerializer.Serialize(store.Capture([], CreateDefaults()));
        PortOverrideStore restored = new();
        restored.Replace(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, PortSettingSnapshot>>(json)!);

        Assert.True(restored.TryGet("COM5", out PortSettingSnapshot? values));
        Assert.Equal(groupId, values!.CommandGroupId);
        Assert.False(values.BottomSendVisible);
        Assert.Equal("55 AA 01 04", values.SendTextDraft);
        Assert.False(restored.TryGet("COM6", out _));
    }

    [Fact]
    public void RememberKeepsSendDraftWhenOnlyTransportChanges()
    {
        PortOverrideStore store = new();
        store.Replace(new Dictionary<string, PortSettingSnapshot>
        {
            ["COM9"] = new(115200, 8, StopBits.One, Parity.None, Handshake.None, Encoding.UTF8.WebName,
                SendTextDraft: "read 1"),
        });

        store.Remember("COM9", SerialPortSettings.Default("COM9") with { BaudRate = 460800 }, null, CreateDefaults());

        Dictionary<string, PortSettingSnapshot> captured = store.Capture([], CreateDefaults());
        Assert.Equal(460800, captured["COM9"].BaudRate);
        Assert.Equal("read 1", captured["COM9"].SendTextDraft);
    }

    private static ApplicationSessionDefaults CreateDefaults() => new(
        115200, 8, StopBits.One, Parity.None, Handshake.None, Encoding.UTF8.WebName,
        ReceiveDisplayMode.Str, true, true, "Logs", 64, true, 64,
        "{Port}", true, "TX > ", "HH:mm:ss.fff", SendMode.Str, NewlinePolicy.None, false);
}
