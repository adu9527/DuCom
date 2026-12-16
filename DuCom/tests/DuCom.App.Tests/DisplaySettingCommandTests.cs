using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class DisplaySettingCommandTests
{
    private static readonly BooleanViewCase[] BooleanViews =
    [
        new("view.line-numbers", nameof(ApplicationSettingsViewModel.ShowLineNumbers),
            settings => settings.ShowLineNumbers, (settings, value) => settings.ShowLineNumbers = value),
        new("view.current-line", nameof(ApplicationSettingsViewModel.HighlightCurrentLine),
            settings => settings.HighlightCurrentLine, (settings, value) => settings.HighlightCurrentLine = value),
        new("view.spaces", nameof(ApplicationSettingsViewModel.ShowSpaces),
            settings => settings.ShowSpaces, (settings, value) => settings.ShowSpaces = value),
        new("view.tabs", nameof(ApplicationSettingsViewModel.ShowTabs),
            settings => settings.ShowTabs, (settings, value) => settings.ShowTabs = value),
    ];

    private static readonly BooleanReadCase[] BooleanReadSettings =
    [
        new("settings.word-wrap", nameof(ApplicationSettingsViewModel.WordWrap),
            settings => settings.WordWrap, (settings, value) => settings.WordWrap = value),
        new("settings.control-characters", nameof(ApplicationSettingsViewModel.ShowControlCharacters),
            settings => settings.ShowControlCharacters, (settings, value) => settings.ShowControlCharacters = value),
        new("settings.pause-wheel", nameof(ApplicationSettingsViewModel.PauseFollowOnMouseWheel),
            settings => settings.PauseFollowOnMouseWheel, (settings, value) => settings.PauseFollowOnMouseWheel = value),
        new("settings.pause-focus", nameof(ApplicationSettingsViewModel.PauseFollowOnFocus),
            settings => settings.PauseFollowOnFocus, (settings, value) => settings.PauseFollowOnFocus = value),
        new("settings.pause-hint", nameof(ApplicationSettingsViewModel.ShowPauseHint),
            settings => settings.ShowPauseHint, (settings, value) => settings.ShowPauseHint = value),
    ];

    private static readonly string[][] InvalidViewArguments =
    [
        [],
        ["on", "off"],
        ["get", "extra"],
        [""],
        [" "],
        ["ON"],
        ["toggle"],
        ["set"],
    ];

    private static readonly string[][] InvalidReadArguments =
    [
        [],
        ["on"],
        ["off"],
        ["set"],
        ["toggle"],
        ["true"],
        ["false"],
        ["get", "extra"],
        [""],
        [" "],
        ["GET"],
    ];

    private static readonly string[] DisplayPropertyNames =
    [
        .. BooleanViews.Select(item => item.PropertyName),
        .. BooleanReadSettings.Select(item => item.PropertyName),
        nameof(ApplicationSettingsViewModel.LogFontSize),
    ];

    [Fact]
    public Task LineNumbersMapsToShowLineNumbers() =>
        AssertBooleanViewAsync("view.line-numbers", nameof(ApplicationSettingsViewModel.ShowLineNumbers),
            settings => settings.ShowLineNumbers, (settings, value) => settings.ShowLineNumbers = value, true);

    [Fact]
    public Task CurrentLineMapsToHighlightCurrentLine() =>
        AssertBooleanViewAsync("view.current-line", nameof(ApplicationSettingsViewModel.HighlightCurrentLine),
            settings => settings.HighlightCurrentLine, (settings, value) => settings.HighlightCurrentLine = value, true);

    [Fact]
    public Task SpacesMapsToShowSpaces() =>
        AssertBooleanViewAsync("view.spaces", nameof(ApplicationSettingsViewModel.ShowSpaces),
            settings => settings.ShowSpaces, (settings, value) => settings.ShowSpaces = value, false);

    [Fact]
    public Task TabsMapsToShowTabs() =>
        AssertBooleanViewAsync("view.tabs", nameof(ApplicationSettingsViewModel.ShowTabs),
            settings => settings.ShowTabs, (settings, value) => settings.ShowTabs = value, false);

    [Fact]
    public Task WordWrapMapsToWordWrap() =>
        AssertBooleanReadAsync("settings.word-wrap", nameof(ApplicationSettingsViewModel.WordWrap),
            settings => settings.WordWrap, (settings, value) => settings.WordWrap = value, false);

    [Fact]
    public Task ControlCharactersMapsToShowControlCharacters() =>
        AssertBooleanReadAsync("settings.control-characters", nameof(ApplicationSettingsViewModel.ShowControlCharacters),
            settings => settings.ShowControlCharacters, (settings, value) => settings.ShowControlCharacters = value, false);

    [Fact]
    public Task PauseWheelMapsToPauseFollowOnMouseWheel() =>
        AssertBooleanReadAsync("settings.pause-wheel", nameof(ApplicationSettingsViewModel.PauseFollowOnMouseWheel),
            settings => settings.PauseFollowOnMouseWheel, (settings, value) => settings.PauseFollowOnMouseWheel = value, true);

    [Fact]
    public Task PauseFocusMapsToPauseFollowOnFocus() =>
        AssertBooleanReadAsync("settings.pause-focus", nameof(ApplicationSettingsViewModel.PauseFollowOnFocus),
            settings => settings.PauseFollowOnFocus, (settings, value) => settings.PauseFollowOnFocus = value, false);

    [Fact]
    public Task PauseHintMapsToShowPauseHint() =>
        AssertBooleanReadAsync("settings.pause-hint", nameof(ApplicationSettingsViewModel.ShowPauseHint),
            settings => settings.ShowPauseHint, (settings, value) => settings.ShowPauseHint = value, true);

    [Fact]
    public async Task FontSizeMapsToLogFontSizeAsDouble()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        double initial = settings.LogFontSize;
        var (propertyChanges, settingChanges) = Subscribe(settings, nameof(ApplicationSettingsViewModel.LogFontSize));
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        Reply get = await registry.DispatchRemoteAsync(Request.Create("settings.font-size", "get"), default);

        Assert.True(get.Success);
        Assert.Equal(JsonValueKind.Number, Value(get).ValueKind);
        Assert.Equal(initial, Value(get).GetDouble());
        Assert.Equal(0, propertyChanges.Count);
        Assert.Equal(0, settingChanges.Count);

        settings.LogFontSize = 17.5;
        Reply reread = await registry.DispatchRemoteAsync(Request.Create("settings.font-size", "get"), default);

        Assert.True(reread.Success);
        Assert.Equal(17.5, Value(reread).GetDouble());
        Assert.Equal(1, propertyChanges.Count);
        Assert.Equal(1, settingChanges.Count);

        foreach (string[] arguments in InvalidReadArguments)
        {
            Request request = new(1, Guid.NewGuid(), "settings.font-size", arguments);
            Reply reply = await registry.DispatchRemoteAsync(request, default);

            AssertError(reply, request, "INVALID_ARGUMENT");
            Assert.Equal(17.5, settings.LogFontSize);
            Assert.Equal(1, propertyChanges.Count);
            Assert.Equal(1, settingChanges.Count);
        }
    }

    [Fact]
    public async Task BooleanViewsRejectInvalidArgumentsWithoutWriting()
    {
        foreach (BooleanViewCase item in BooleanViews)
        {
            ApplicationSettingsViewModel settings = CreateSettings();
            var (propertyChanges, settingChanges) = Subscribe(settings, item.PropertyName);
            var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));
            bool initial = item.Read(settings);

            foreach (string[] arguments in InvalidViewArguments)
            {
                Request request = new(1, Guid.NewGuid(), item.Id, arguments);
                Reply reply = await registry.DispatchRemoteAsync(request, default);

                AssertError(reply, request, "INVALID_ARGUMENT");
                Assert.Equal(initial, item.Read(settings));
                Assert.Equal(0, propertyChanges.Count);
                Assert.Equal(0, settingChanges.Count);
            }
        }
    }

    [Fact]
    public async Task BooleanViewStatesAreIndependentAndDoNotAffectOtherSettings()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        settings.ShowLineNumbers = true;
        settings.HighlightCurrentLine = false;
        settings.ShowSpaces = true;
        settings.ShowTabs = false;
        settings.WordWrap = true;
        settings.ShowControlCharacters = true;
        settings.LogFontSize = 17.5;
        settings.PauseFollowOnMouseWheel = false;
        settings.PauseFollowOnFocus = true;
        settings.ShowPauseHint = false;
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        Reply lineNumbersOff = await registry.DispatchRemoteAsync(Request.Create("view.line-numbers", "off"), default);

        Assert.True(lineNumbersOff.Success);
        Assert.False(settings.ShowLineNumbers);
        Assert.False(settings.HighlightCurrentLine);
        Assert.True(settings.ShowSpaces);
        Assert.False(settings.ShowTabs);
        Assert.True(settings.WordWrap);
        Assert.True(settings.ShowControlCharacters);
        Assert.Equal(17.5, settings.LogFontSize);
        Assert.False(settings.PauseFollowOnMouseWheel);
        Assert.True(settings.PauseFollowOnFocus);
        Assert.False(settings.ShowPauseHint);

        Reply spacesOff = await registry.DispatchRemoteAsync(Request.Create("view.spaces", "off"), default);

        Assert.True(spacesOff.Success);
        Assert.False(settings.ShowLineNumbers);
        Assert.False(settings.HighlightCurrentLine);
        Assert.False(settings.ShowSpaces);
        Assert.False(settings.ShowTabs);
        Assert.True(settings.WordWrap);
        Assert.Equal(17.5, settings.LogFontSize);
    }

    [Fact]
    public async Task CommandListAndDetailsExposeAllTenCommandsWithoutDuplicatesOrLocalOnlyItems()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        Reply list = await registry.DispatchRemoteAsync(Request.Create("commands.list"), default);

        Assert.True(list.Success);
        JsonElement items = list.Data!.Value;
        Assert.Equal(11, items.GetArrayLength());
        string[] ids = items.EnumerateArray().Select(item => item.GetProperty("id").GetString()!).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ids.OrderBy(id => id, StringComparer.Ordinal), ids);
        Assert.Contains("commands.list", ids);
        Assert.All(items.EnumerateArray(), item =>
            Assert.Collection(
                item.EnumerateObject(),
                property => Assert.Equal("id", property.Name),
                property => Assert.Equal("usage", property.Name)));
        foreach (BooleanViewCase item in BooleanViews)
        {
            Assert.Contains(item.Id, ids);
            Assert.Equal(
                item.Id.Replace('.', ' ') + " get|on|off (global)",
                items.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == item.Id)
                    .GetProperty("usage").GetString());
        }

        foreach (BooleanReadCase item in BooleanReadSettings)
        {
            Assert.Contains(item.Id, ids);
            Assert.Equal(
                item.Id.Replace('.', ' ') + " get",
                items.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == item.Id)
                    .GetProperty("usage").GetString());
        }

        Assert.Contains("settings.font-size", ids);
        Assert.Equal(
            "settings font-size get",
            items.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == "settings.font-size")
                .GetProperty("usage").GetString());

        Reply details = await registry.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);

        Assert.True(details.Success);
        JsonElement detailItems = details.Data!.Value;
        Assert.Equal(11, detailItems.GetArrayLength());
        Dictionary<string, JsonElement> byId = detailItems.EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal(11, byId.Count);
        Assert.All(detailItems.EnumerateArray(), item =>
        {
            Assert.Equal(4, item.EnumerateObject().Count());
            Assert.True(item.TryGetProperty("id", out _));
            Assert.True(item.TryGetProperty("usage", out _));
            Assert.True(item.TryGetProperty("access", out _));
            Assert.True(item.TryGetProperty("isAsync", out _));
            Assert.False(item.GetProperty("isAsync").GetBoolean());
            Assert.NotEqual("LocalOnly", item.GetProperty("access").GetString());
        });
        foreach (BooleanViewCase item in BooleanViews)
        {
            Assert.Equal("ViewState", byId[item.Id].GetProperty("access").GetString());
        }

        foreach (BooleanReadCase item in BooleanReadSettings)
        {
            Assert.Equal("ReadOnly", byId[item.Id].GetProperty("access").GetString());
        }

        Assert.Equal("ReadOnly", byId["settings.font-size"].GetProperty("access").GetString());
        Assert.Equal("ReadOnly", byId["commands.list"].GetProperty("access").GetString());
    }

    [Fact]
    public async Task ExistingSidebarAndBottomSendRemainCompatible()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        bool sidebarVisible = true;
        bool bottomSendVisible = true;
        var registry = new CommandRegistry([
            .. DisplaySettingCommands.Create(settings),
            ViewCommands.Sidebar(() => sidebarVisible, value => sidebarVisible = value),
            BottomSendViewCommand.Create(() => bottomSendVisible, value => bottomSendVisible = value),
        ]);

        Reply sidebarOff = await registry.DispatchRemoteAsync(Request.Create("view.sidebar", "off"), default);
        Reply bottomOff = await registry.DispatchRemoteAsync(Request.Create("view.bottom-send", "off"), default);

        Assert.True(sidebarOff.Success);
        Assert.True(bottomOff.Success);
        Assert.False(sidebarVisible);
        Assert.False(bottomSendVisible);
        Assert.True(settings.ShowLineNumbers);

        Reply list = await registry.DispatchRemoteAsync(Request.Create("commands.list", "--details"), default);
        Dictionary<string, JsonElement> items = list.Data!.Value.EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, StringComparer.Ordinal);
        string[] ids = items.Keys.ToArray();

        Assert.Equal(13, ids.Length);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("view.sidebar", ids);
        Assert.Contains("view.bottom-send", ids);
        Assert.Equal("ViewState", items["view.sidebar"].GetProperty("access").GetString());
        Assert.Equal("ViewState", items["view.bottom-send"].GetProperty("access").GetString());
        Assert.False(items["view.sidebar"].GetProperty("isAsync").GetBoolean());
        Assert.False(items["view.bottom-send"].GetProperty("isAsync").GetBoolean());
    }

    [Fact]
    public async Task AllTenCommandsReadBackCurrentValuesAndRemainIndependent()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        ConfigureDisplaySettings(settings);
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        foreach (BooleanViewCase item in BooleanViews)
        {
            Reply reply = await registry.DispatchRemoteAsync(Request.Create(item.Id, "get"), default);

            Assert.True(reply.Success);
            Assert.Equal(item.Read(settings), Visible(reply));
        }

        foreach (BooleanReadCase item in BooleanReadSettings)
        {
            Reply reply = await registry.DispatchRemoteAsync(Request.Create(item.Id, "get"), default);

            Assert.True(reply.Success);
            Assert.Equal(item.Read(settings), Value(reply).GetBoolean());
        }

        Reply fontSize = await registry.DispatchRemoteAsync(Request.Create("settings.font-size", "get"), default);

        Assert.True(fontSize.Success);
        Assert.Equal(settings.LogFontSize, Value(fontSize).GetDouble());

        Dictionary<string, bool> readOnlyBefore = BooleanReadSettings.ToDictionary(
            item => item.Id, item => item.Read(settings), StringComparer.Ordinal);
        double fontSizeBefore = settings.LogFontSize;
        foreach (BooleanViewCase target in BooleanViews)
        {
            Dictionary<string, bool> before = BooleanViews.ToDictionary(
                item => item.Id, item => item.Read(settings), StringComparer.Ordinal);
            bool expected = !target.Read(settings);
            Reply reply = await registry.DispatchRemoteAsync(
                Request.Create(target.Id, expected ? "on" : "off"), default);

            Assert.True(reply.Success);
            Assert.Equal(expected, target.Read(settings));
            Assert.Equal(expected, Visible(reply));
            foreach (BooleanViewCase other in BooleanViews.Where(item => item.Id != target.Id))
            {
                Assert.Equal(before[other.Id], other.Read(settings));
            }

            Assert.Equal(fontSizeBefore, settings.LogFontSize);
            foreach (BooleanReadCase item in BooleanReadSettings)
            {
                Assert.Equal(readOnlyBefore[item.Id], item.Read(settings));
            }
        }
    }

    [Fact]
    public async Task InvalidRequestsLeaveAllDisplaySettingsAndNotificationsUntouched()
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        ConfigureDisplaySettings(settings);
        Dictionary<string, Counter> propertyChanges = DisplayPropertyNames.ToDictionary(
            name => name, _ => new Counter(), StringComparer.Ordinal);
        int settingChanges = 0;
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is string name && propertyChanges.TryGetValue(name, out Counter? counter))
            {
                counter.Increment();
            }
        };
        settings.SettingChanged += (_, _) => settingChanges++;
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));
        object?[] before = Snapshot(settings);

        foreach (BooleanViewCase item in BooleanViews)
        {
            foreach (string[] arguments in InvalidViewArguments)
            {
                Request request = new(1, Guid.NewGuid(), item.Id, arguments);
                Reply reply = await registry.DispatchRemoteAsync(request, default);

                AssertError(reply, request, "INVALID_ARGUMENT");
            }
        }

        foreach (BooleanReadCase item in BooleanReadSettings)
        {
            foreach (string[] arguments in InvalidReadArguments)
            {
                Request request = new(1, Guid.NewGuid(), item.Id, arguments);
                Reply reply = await registry.DispatchRemoteAsync(request, default);

                AssertError(reply, request, "INVALID_ARGUMENT");
            }
        }

        foreach (string[] arguments in InvalidReadArguments)
        {
            Request request = new(1, Guid.NewGuid(), "settings.font-size", arguments);
            Reply reply = await registry.DispatchRemoteAsync(request, default);

            AssertError(reply, request, "INVALID_ARGUMENT");
        }

        object?[] after = Snapshot(settings);
        for (int index = 0; index < before.Length; index++)
        {
            Assert.Equal(before[index], after[index]);
        }

        Assert.All(propertyChanges.Values, counter => Assert.Equal(0, counter.Count));
        Assert.Equal(0, settingChanges);
    }

    private static void ConfigureDisplaySettings(ApplicationSettingsViewModel settings)
    {
        settings.ShowLineNumbers = false;
        settings.HighlightCurrentLine = true;
        settings.ShowSpaces = true;
        settings.ShowTabs = false;
        settings.WordWrap = true;
        settings.ShowControlCharacters = false;
        settings.LogFontSize = 17.5;
        settings.PauseFollowOnMouseWheel = false;
        settings.PauseFollowOnFocus = true;
        settings.ShowPauseHint = false;
    }

    private static object?[] Snapshot(ApplicationSettingsViewModel settings) =>
    [
        settings.ShowLineNumbers,
        settings.HighlightCurrentLine,
        settings.ShowSpaces,
        settings.ShowTabs,
        settings.WordWrap,
        settings.ShowControlCharacters,
        settings.LogFontSize,
        settings.PauseFollowOnMouseWheel,
        settings.PauseFollowOnFocus,
        settings.ShowPauseHint,
    ];

    private static async Task AssertBooleanViewAsync(
        string id,
        string propertyName,
        Func<ApplicationSettingsViewModel, bool> read,
        Action<ApplicationSettingsViewModel, bool> write,
        bool initial)
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        write(settings, initial);
        var (propertyChanges, settingChanges) = Subscribe(settings, propertyName);
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        Reply get = await registry.DispatchRemoteAsync(Request.Create(id, "get"), default);

        Assert.True(get.Success);
        Assert.Equal(initial, Visible(get));
        Assert.Equal(initial, read(settings));
        Assert.Equal(0, propertyChanges.Count);
        Assert.Equal(0, settingChanges.Count);

        Reply on = await registry.DispatchRemoteAsync(Request.Create(id, "on"), default);

        Assert.True(on.Success);
        Assert.True(Visible(on));
        Assert.True(read(settings));
        int afterOn = initial ? 0 : 1;
        Assert.Equal(afterOn, propertyChanges.Count);
        Assert.Equal(afterOn, settingChanges.Count);

        Reply onAgain = await registry.DispatchRemoteAsync(Request.Create(id, "on"), default);

        Assert.True(onAgain.Success);
        Assert.True(Visible(onAgain));
        Assert.Equal(afterOn, propertyChanges.Count);
        Assert.Equal(afterOn, settingChanges.Count);

        Reply off = await registry.DispatchRemoteAsync(Request.Create(id, "off"), default);

        Assert.True(off.Success);
        Assert.False(Visible(off));
        Assert.False(read(settings));
        int afterOff = afterOn + 1;
        Assert.Equal(afterOff, propertyChanges.Count);
        Assert.Equal(afterOff, settingChanges.Count);

        Reply offAgain = await registry.DispatchRemoteAsync(Request.Create(id, "off"), default);

        Assert.True(offAgain.Success);
        Assert.False(Visible(offAgain));
        Assert.Equal(afterOff, propertyChanges.Count);
        Assert.Equal(afterOff, settingChanges.Count);

        write(settings, true);
        Reply reread = await registry.DispatchRemoteAsync(Request.Create(id, "get"), default);

        Assert.True(reread.Success);
        Assert.True(Visible(reread));
    }

    private static async Task AssertBooleanReadAsync(
        string id,
        string propertyName,
        Func<ApplicationSettingsViewModel, bool> read,
        Action<ApplicationSettingsViewModel, bool> write,
        bool initial)
    {
        ApplicationSettingsViewModel settings = CreateSettings();
        write(settings, initial);
        var (propertyChanges, settingChanges) = Subscribe(settings, propertyName);
        var registry = new CommandRegistry(DisplaySettingCommands.Create(settings));

        Reply get = await registry.DispatchRemoteAsync(Request.Create(id, "get"), default);

        Assert.True(get.Success);
        Assert.Equal(initial, Value(get).GetBoolean());
        Assert.Equal(initial ? JsonValueKind.True : JsonValueKind.False, Value(get).ValueKind);
        Assert.Equal(0, propertyChanges.Count);
        Assert.Equal(0, settingChanges.Count);

        bool changed = !initial;
        write(settings, changed);
        Reply reread = await registry.DispatchRemoteAsync(Request.Create(id, "get"), default);

        Assert.True(reread.Success);
        Assert.Equal(changed, Value(reread).GetBoolean());
        Assert.Equal(1, propertyChanges.Count);
        Assert.Equal(1, settingChanges.Count);

        foreach (string[] arguments in InvalidReadArguments)
        {
            Request request = new(1, Guid.NewGuid(), id, arguments);
            Reply reply = await registry.DispatchRemoteAsync(request, default);

            AssertError(reply, request, "INVALID_ARGUMENT");
            Assert.Equal(changed, read(settings));
            Assert.Equal(1, propertyChanges.Count);
            Assert.Equal(1, settingChanges.Count);
        }
    }

    private static ApplicationSettingsViewModel CreateSettings() => new(["Consolas"]);

    private static (Counter PropertyChanges, Counter SettingChanges) Subscribe(
        ApplicationSettingsViewModel settings,
        string propertyName)
    {
        var propertyChanges = new Counter();
        var settingChanges = new Counter();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == propertyName) propertyChanges.Increment();
        };
        settings.SettingChanged += (_, e) =>
        {
            if (e.PropertyName == propertyName) settingChanges.Increment();
        };
        return (propertyChanges, settingChanges);
    }

    private static bool Visible(Reply reply) => reply.Data!.Value.GetProperty("visible").GetBoolean();

    private static JsonElement Value(Reply reply) => reply.Data!.Value.GetProperty("value");

    private static void AssertError(Reply reply, Request request, string code)
    {
        Assert.Equal(code, reply.Code);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(request.Command, reply.Command);
        Assert.False(reply.Success);
        Assert.Null(reply.Data);
    }

    private sealed class Counter
    {
        public int Count { get; private set; }

        public void Increment() => Count++;
    }

    private sealed record BooleanViewCase(
        string Id,
        string PropertyName,
        Func<ApplicationSettingsViewModel, bool> Read,
        Action<ApplicationSettingsViewModel, bool> Write);

    private sealed record BooleanReadCase(
        string Id,
        string PropertyName,
        Func<ApplicationSettingsViewModel, bool> Read,
        Action<ApplicationSettingsViewModel, bool> Write);
}
