using DuCom.Automation;

namespace DuCom.ViewModels;

internal static class DisplaySettingCommands
{
    public static CommandSpec[] Create(ApplicationSettingsViewModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return
        [
            ViewCommands.Boolean(
                "view.line-numbers",
                "view line-numbers get|on|off (global)",
                () => settings.ShowLineNumbers,
                value => settings.ShowLineNumbers = value),
            ViewCommands.Boolean(
                "view.current-line",
                "view current-line get|on|off (global)",
                () => settings.HighlightCurrentLine,
                value => settings.HighlightCurrentLine = value),
            ViewCommands.Boolean(
                "view.spaces",
                "view spaces get|on|off (global)",
                () => settings.ShowSpaces,
                value => settings.ShowSpaces = value),
            ViewCommands.Boolean(
                "view.tabs",
                "view tabs get|on|off (global)",
                () => settings.ShowTabs,
                value => settings.ShowTabs = value),
            ViewCommands.ReadSetting("settings.word-wrap", () => settings.WordWrap),
            ViewCommands.ReadSetting("settings.control-characters", () => settings.ShowControlCharacters),
            ViewCommands.ReadSetting("settings.font-size", () => settings.LogFontSize),
            ViewCommands.ReadSetting("settings.pause-wheel", () => settings.PauseFollowOnMouseWheel),
            ViewCommands.ReadSetting("settings.pause-focus", () => settings.PauseFollowOnFocus),
            ViewCommands.ReadSetting("settings.pause-hint", () => settings.ShowPauseHint),
        ];
    }
}
