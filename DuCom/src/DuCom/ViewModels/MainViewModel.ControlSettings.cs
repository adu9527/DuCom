using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using DuCom.Automation;
using DuCom.Core.Parsing;
using DuCom.Core.Persistence;
using DuCom.Core.Sending;
using DuCom.Services;
using Wpf.Ui.Controls;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private sealed record SettingEntry(
        string Key,
        Func<object?> Read,
        Func<string, (object? Value, string? Error)> Write);

    private IEnumerable<CommandSpec> CreateFullSettingsSpecs()
    {
        SettingEntry[] entries = BuildSettingEntries();
        Dictionary<string, SettingEntry> byKey = entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        return
        [
            new("settings.list", "settings list", request =>
            {
                if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
                return Reply.Ok(request, new
                {
                    settings = entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { key = entry.Key, value = entry.Read() }),
                });
            }, CommandAccess.ReadOnly),
            new("settings.get", "settings get <key>", request =>
            {
                if (request.Arguments is not [string key] || !byKey.TryGetValue(key, out SettingEntry? entry))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                return Reply.Ok(request, new { key, value = entry.Read() });
            }, CommandAccess.ReadOnly),
            new("settings.set", "settings set <key> <value>", request =>
            {
                if (request.Arguments is not [string key, string text] || !byKey.TryGetValue(key, out SettingEntry? entry))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                (object? value, string? error) = entry.Write(text);
                if (error is not null) return Reply.Error(request, error);
                if (key is "show-hidden-ports" or "port-sort") RebuildPortItems(SelectedPort);
                MarkSettingsDirty();
                SaveSettingsNow();
                return Reply.Ok(request, new { key, value = entry.Read() });
            }, CommandAccess.Write),
            new("settings.reset", "settings reset <all|general|transport|receive-log|send|appearance>", request =>
            {
                if (request.Arguments is not [string section] || section is not ("all" or "general" or "transport"
                        or "receive-log" or "send" or "appearance"))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                ResetSettingsSection(section);
                MarkSettingsDirty();
                SaveSettingsNow();
                return Reply.Ok(request, new { section, reset = true });
            }, CommandAccess.Write),
            new("settings.baud-add", "settings baud-add <rate>", request =>
            {
                if (request.Arguments is not [string text] || !TryParsePositiveInt(text, out int rate) ||
                    rate is < 1 or > 4_000_000)
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!BaudRates.Contains(rate))
                {
                    IReadOnlyList<int>? updated = BaudRateListPolicy.Add(BaudRates, rate);
                    if (updated is null) return Reply.Error(request, "INVALID_ARGUMENT");
                    ApplyOrderedBaudRates(updated);
                    MarkSettingsDirty();
                    SaveSettingsNow();
                }
                return Reply.Ok(request, new { baudRates = BaudRates.ToArray() });
            }, CommandAccess.Write),
            new("settings.baud-remove", "settings baud-remove <rate>", request =>
            {
                if (request.Arguments is not [string text] || !TryParsePositiveInt(text, out int rate))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                bool inUse = rate == BaudRate || rate == SerialParameters.SerialParameterBaudRate ||
                    Workspace.Sessions.Any(session => session.BaudRate == rate);
                if (inUse) return Reply.Error(request, "BAUD_IN_USE");
                if (BaudRates.Contains(rate))
                {
                    if (BaudRates.Count <= 1) return Reply.Error(request, "INVALID_ARGUMENT");
                    BaudRates.Remove(rate);
                    MarkSettingsDirty();
                    SaveSettingsNow();
                }
                return Reply.Ok(request, new { baudRates = BaudRates.ToArray() });
            }, CommandAccess.Write),
            new("settings.baud-reset", "settings baud-reset", request =>
            {
                if (request.Arguments is not []) return Reply.Error(request, "INVALID_ARGUMENT");
                RestoreDefaultBaudRates();
                MarkSettingsDirty();
                SaveSettingsNow();
                return Reply.Ok(request, new { baudRates = BaudRates.ToArray() });
            }, CommandAccess.Write),
            new("appearance.theme", "appearance theme <system|light|dark>", request =>
            {
                if (request.Arguments is not [string mode]) return Reply.Error(request, "INVALID_ARGUMENT");
                string? normalized = mode.ToLowerInvariant() switch
                {
                    "system" => "System",
                    "light" => "Light",
                    "dark" => "Dark",
                    _ => null,
                };
                if (normalized is null || Application.Current is not App app) return Reply.Error(request, "INVALID_ARGUMENT");
                app.ApplyTheme(normalized);
                SyncAppearanceSelection();
                MarkSettingsDirty();
                SaveSettingsNow();
                return Reply.Ok(request, new { theme = normalized.ToLowerInvariant() });
            }, CommandAccess.Write),
            new("appearance.language", "appearance language <zh-CN|en-US>", request =>
            {
                if (request.Arguments is not [string language] || Application.Current is not App app)
                    return Reply.Error(request, "INVALID_ARGUMENT");
                string? normalized = language.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN"
                    : language.Equals("en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : null;
                if (normalized is null) return Reply.Error(request, "INVALID_ARGUMENT");
                app.ApplyLanguage(normalized);
                SyncAppearanceSelection();
                MarkSettingsDirty();
                SaveSettingsNow();
                return Reply.Ok(request, new { language = normalized });
            }, CommandAccess.Write),
            new("appearance.skin", "appearance skin <mica|acrylic|solid>", request =>
            {
                if (request.Arguments is not [string skin] || skin is not ("mica" or "acrylic" or "solid"))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                WindowBackdropType backdrop = skin switch
                {
                    "mica" => WindowBackdropType.Mica,
                    "acrylic" => WindowBackdropType.Acrylic,
                    _ => WindowBackdropType.None,
                };
                ApplyBackdrop(backdrop);
                return Reply.Ok(request, new { skin });
            }, CommandAccess.Write),
            new("config.export", "config export <path>", request =>
            {
                if (request.Arguments is not [string pathText] || !TryNormalizeLocalFilePath(pathText, out string path))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                try
                {
                    ConfigurationSnapshotIo.Export(path, CaptureConfiguration());
                    return Reply.Ok(request, new { exported = true, path });
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return Reply.Error(request, "FILE_WRITE_FAILED");
                }
            }, CommandAccess.Write),
            new("config.import", "config import <path>", request =>
            {
                if (request.Arguments is not [string pathText] || !TryNormalizeLocalFilePath(pathText, out string path))
                    return Reply.Error(request, "INVALID_ARGUMENT");
                if (!File.Exists(path)) return Reply.Error(request, "FILE_NOT_FOUND");
                try
                {
                    if (!ConfigurationSnapshotIo.TryImport(path, out ConfigurationSnapshot? snapshot, out IReadOnlyList<string> skipped) ||
                        snapshot is null)
                        return Reply.Error(request, "INVALID_CONTENT");
                    ApplyConfiguration(snapshot);
                    MarkSettingsDirty();
                    SaveSettingsNow();
                    return Reply.Ok(request, new { imported = true, skipped = skipped.Count });
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return Reply.Error(request, "FILE_READ_FAILED");
                }
            }, CommandAccess.Write),
        ];
    }

    private SettingEntry[] BuildSettingEntries()
    {
        static (bool Value, string? Error) ParseBool(string text) => text switch
        {
            "on" or "true" or "1" => (true, null),
            "off" or "false" or "0" => (false, null),
            _ => (false, "INVALID_ARGUMENT"),
        };

        SettingEntry Bool(string key, Func<bool> read, Action<bool> write) => new(
            key,
            () => read(),
            text =>
            {
                (bool value, string? error) = ParseBool(text);
                if (error is not null) return (null, error);
                write(value);
                return (read(), null);
            });

        SettingEntry Int(string key, Func<int> read, Action<int> write, int min, int max) => new(
            key,
            () => read(),
            text =>
            {
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
                    value < min || value > max)
                    return (null, "INVALID_ARGUMENT");
                write(value);
                return (read(), null);
            });

        SettingEntry Double(string key, Func<double> read, Action<double> write, double min, double max) => new(
            key,
            () => read(),
            text =>
            {
                if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) ||
                    !double.IsFinite(value) || value < min || value > max)
                    return (null, "INVALID_ARGUMENT");
                write(value);
                return (read(), null);
            });

        SettingEntry String(string key, Func<string> read, Action<string> write, Func<string, bool>? validate = null) => new(
            key,
            () => read(),
            text =>
            {
                if (text.Length > 2048 || text.Any(char.IsControl) || (validate is not null && !validate(text)))
                    return (null, "INVALID_ARGUMENT");
                write(text);
                return (read(), null);
            });

        SettingEntry Option<T>(string key, Func<T> read, Action<T> write, IReadOnlyDictionary<string, T> options) => new(
            key,
            () => FormatOption(read(), options),
            text =>
            {
                if (!options.TryGetValue(text, out T? value)) return (null, "INVALID_ARGUMENT");
                write(value);
                return (FormatOption(read(), options), null);
            });

        SettingEntry Choice(string key, Func<string> read, Action<string> write, IReadOnlyList<string> options) => new( // explicit allowlist
            key,
            () => read(),
            text =>
            {
                string? canonical = options.FirstOrDefault(option => string.Equals(option, text, StringComparison.OrdinalIgnoreCase));
                if (canonical is null) return (null, "INVALID_ARGUMENT");
                write(canonical);
                return (read(), null);
            });

        Dictionary<string, StopBits> stopBits = new(StringComparer.Ordinal)
        {
            ["one"] = StopBits.One,
            ["two"] = StopBits.Two,
            ["one-point-five"] = StopBits.OnePointFive,
        };
        Dictionary<string, Parity> parity = new(StringComparer.Ordinal)
        {
            ["none"] = Parity.None,
            ["odd"] = Parity.Odd,
            ["even"] = Parity.Even,
            ["mark"] = Parity.Mark,
            ["space"] = Parity.Space,
        };
        Dictionary<string, Handshake> handshake = new(StringComparer.Ordinal)
        {
            ["none"] = Handshake.None,
            ["x-on-x-off"] = Handshake.XOnXOff,
            ["request-to-send"] = Handshake.RequestToSend,
            ["request-to-send-x-on-x-off"] = Handshake.RequestToSendXOnXOff,
        };
        Dictionary<string, SendMode> sendModes = new(StringComparer.Ordinal)
        {
            ["str"] = SendMode.Str,
            ["hex"] = SendMode.Hex,
        };
        Dictionary<string, NewlinePolicy> newlines = new(StringComparer.Ordinal)
        {
            ["none"] = NewlinePolicy.None,
            ["cr"] = NewlinePolicy.Cr,
            ["lf"] = NewlinePolicy.Lf,
            ["crlf"] = NewlinePolicy.CrLf,
        };
        Dictionary<string, ReceiveDisplayMode> receiveModes = new(StringComparer.Ordinal)
        {
            ["str"] = ReceiveDisplayMode.Str,
            ["hex"] = ReceiveDisplayMode.Hex,
        };
        Dictionary<string, PortSortMode> portSort = new(StringComparer.Ordinal)
        {
            ["name-asc"] = PortSortMode.NameAscending,
            ["name-desc"] = PortSortMode.NameDescending,
            ["connected-first"] = PortSortMode.ConnectedFirst,
        };
        Dictionary<string, SplitLayoutOrientation> splitOrientations = new(StringComparer.Ordinal)
        {
            ["vertical"] = SplitLayoutOrientation.Vertical,
            ["horizontal"] = SplitLayoutOrientation.Horizontal,
        };

        List<SettingEntry> entries =
        [
            // General
            Bool("close-to-taskbar", () => CloseToTaskbar, value => CloseToTaskbar = value),
            Bool("prevent-sleep", () => PreventSleep, value => PreventSleep = value),
            Bool("auto-backup", () => AutoBackupEnabled, value => AutoBackupEnabled = value),
            Int("backup-days", () => AutoBackupPeriodDays, value => AutoBackupPeriodDays = value, 1, 3650),
            Bool("auto-check-updates", () => AutoCheckUpdates, value => AutoCheckUpdates = value),
            Bool("show-port-type", () => ShowPortType, value => ShowPortType = value),
            Bool("private-memory-monitor", () => PrivateMemoryMonitorEnabled, value => PrivateMemoryMonitorEnabled = value),
            Int("memory-threshold-mib", () => PrivateMemoryThresholdMiB, value => PrivateMemoryThresholdMiB = value, 1, 1_048_576),
            Bool("show-memory-monitor", () => ShowMemoryMonitor, value => ShowMemoryMonitor = value),
            Int("memory-refresh", () => MemoryRefreshInterval, value => MemoryRefreshInterval = value, 1, 60),
            Int("system-memory-refresh", () => SystemMemoryRefreshInterval, value => SystemMemoryRefreshInterval = value, 1, 60),
            Bool("freeze-after-send", () => FreezeAfterSend, value => FreezeAfterSend = value),

            // Display / view
            Bool("word-wrap", () => WordWrap, value => WordWrap = value),
            Bool("line-numbers", () => ShowLineNumbers, value => ShowLineNumbers = value),
            Bool("current-line", () => HighlightCurrentLine, value => HighlightCurrentLine = value),
            Bool("control-characters", () => ShowControlCharacters, value => ShowControlCharacters = value),
            Bool("spaces", () => ShowSpaces, value => ShowSpaces = value),
            Bool("tabs", () => ShowTabs, value => ShowTabs = value),
            Bool("pause-wheel", () => PauseFollowOnMouseWheel, value => PauseFollowOnMouseWheel = value),
            Bool("pause-focus", () => PauseFollowOnFocus, value => PauseFollowOnFocus = value),
            Bool("pause-hint", () => ShowPauseHint, value => ShowPauseHint = value),
            Bool("sidebar", () => IsSidebarVisible, value => IsSidebarVisible = value),
            Bool("bottom-send", () => IsBottomSendVisible, value => IsBottomSendVisible = value),
            Bool("cover-animation", () => CoverPageAnimationEnabled, value => CoverPageAnimationEnabled = value),
            Double("font-size", () => LogFontSize, value => LogFontSize = value, 6, 72),
            Choice("font-family", () => LogFontFamily, value => LogFontFamily = value,
                LogFontFamilies.Count == 0 ? [SettingsCatalog.DefaultLogFontFamily] : [.. LogFontFamilies]),
            Double("search-opacity", () => SearchOpacity, value => SearchOpacity = SettingsCatalog.NormalizeSearchOpacity(value), 0.2, 1),
            Option("split-orientation", () => SplitOrientation, value => SplitOrientation = value, splitOrientations),
            Double("splitter-ratio", () => SplitterRatio, value => SplitterRatio = value, 0.2, 0.8),

            // Transport defaults
            Int("baud-rate", () => BaudRate, value => BaudRate = value, 1, 4_000_000),
            Int("data-bits", () => DataBits, value => DataBits = value, 5, 8),
            Option("stop-bits", () => StopBits, value => StopBits = value, stopBits),
            Option("parity", () => Parity, value => Parity = value, parity),
            Option("handshake", () => Handshake, value => Handshake = value, handshake),
            Choice("encoding", () => EncodingName, value => EncodingName = value, SettingsCatalog.EncodingOptions),
            Int("telnet-port", () => TelnetPort, value => TelnetPort = value, 1, 65535),
            Bool("telnet-allow-remote", () => TelnetAllowRemote, value => TelnetAllowRemote = value),
            Bool("telnet-authentication", () => TelnetAuthenticationEnabled, value => TelnetAuthenticationEnabled = value),
            String("telnet-username", () => TelnetUsername, value => TelnetUsername = value, value => value.Length <= 128),

            // Receive / log
            Option("receive-mode", () => ReceiveMode, value => ReceiveMode = value, receiveModes),
            Bool("timestamp", () => TimestampEnabled, value => TimestampEnabled = value),
            Choice("timestamp-format", () => TimestampFormat, value => TimestampFormat = value, SettingsCatalog.TimestampFormatOptions),
            Bool("logging", () => LoggingEnabled, value => LoggingEnabled = value),
            String("log-directory", () => LogDirectory, value => LogDirectory = value, value => value.Length is > 0 and <= 1024),
            Bool("log-rotation", () => LogRotationEnabled, value => LogRotationEnabled = value),
            Int("log-rotation-mb", () => LogRotationMegabytes, value => LogRotationMegabytes = value, 1, 10240),
            Int("display-budget-mb", () => DisplayBudgetMegabytes, value => DisplayBudgetMegabytes = value, 16, 512),
            String("log-file-name", () => LogFileNameFormat, value => LogFileNameFormat = value, value => value.Length is > 0 and <= 256),
            Bool("send-prefix-enabled", () => SendPrefixEnabled, value => SendPrefixEnabled = value),
            String("send-prefix", () => SendPrefix, value => SendPrefix = value, value => value.Length <= 128),

            // Send defaults
            Option("send-mode", () => DefaultSendMode, value => DefaultSendMode = value, sendModes),
            Option("newline", () => DefaultNewline, value => DefaultNewline = value, newlines),

            // Ports
            Bool("show-hidden-ports", () => ShowHiddenPorts, value => ShowHiddenPorts = value),
            Bool("show-serial-ports", () => ShowSerialPorts, value => ShowSerialPorts = value),
            Bool("show-virtual-ports", () => ShowVirtualPorts, value => ShowVirtualPorts = value),
            Option("port-sort", () => PortSortMode, value => PortSortMode = value, portSort),
        ];

        entries.Add(new SettingEntry(
            "theme",
            () => Application.Current is App app ? app.CurrentThemeMode.ToLowerInvariant() : "system",
            text =>
            {
                string? normalized = text.ToLowerInvariant() switch
                {
                    "system" => "System",
                    "light" => "Light",
                    "dark" => "Dark",
                    _ => null,
                };
                if (normalized is null || Application.Current is not App app) return (null, "INVALID_ARGUMENT");
                app.ApplyTheme(normalized);
                SyncAppearanceSelection();
                return (normalized.ToLowerInvariant(), null);
            }));
        entries.Add(new SettingEntry(
            "language",
            () => Application.Current is App app ? app.CurrentLanguage : "en-US",
            text =>
            {
                string? normalized = text.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN"
                    : text.Equals("en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : null;
                if (normalized is null || Application.Current is not App app) return (null, "INVALID_ARGUMENT");
                app.ApplyLanguage(normalized);
                SyncAppearanceSelection();
                return (normalized, null);
            }));

        return [.. entries];
    }

    private void ResetSettingsSection(string section)
    {
        bool all = section == "all";
        if (all || section == "general")
        {
            CloseToTaskbar = false;
            PreventSleep = false;
            AutoBackupEnabled = true;
            AutoBackupPeriodDays = SettingsCatalog.DefaultAutoBackupPeriodDays;
            AutoCheckUpdates = true;
            ShowPortType = false;
            PrivateMemoryMonitorEnabled = false;
            PrivateMemoryThresholdMiB = SettingsCatalog.DefaultPrivateMemoryThresholdMiB;
            ShowMemoryMonitor = true;
            MemoryRefreshInterval = SettingsCatalog.DefaultMemoryRefreshInterval;
            SystemMemoryRefreshInterval = SettingsCatalog.DefaultSystemMemoryRefreshInterval;
            PauseFollowOnMouseWheel = true;
            PauseFollowOnFocus = false;
            ShowPauseHint = true;
            FreezeAfterSend = false;
        }

        if (all || section == "transport")
        {
            BaudRate = SettingsCatalog.DefaultBaudRate;
            DataBits = SettingsCatalog.DefaultDataBits;
            StopBits = StopBits.One;
            Parity = Parity.None;
            Handshake = Handshake.None;
            EncodingName = Encoding.UTF8.WebName;
            RestoreDefaultBaudRates();
            SerialParameters.RefreshDefault(GetDefaultSerialSettings(), DefaultSendMode, DefaultNewline);
        }

        if (all || section == "receive-log")
        {
            ReceiveMode = ReceiveDisplayMode.Str;
            TimestampEnabled = true;
            TimestampFormat = SettingsCatalog.DefaultTimestampFormat;
            LoggingEnabled = true;
            LogDirectory = SettingsCatalog.DefaultLogDirectory;
            LogRotationMegabytes = SettingsCatalog.DefaultLogRotationMegabytes;
            LogRotationEnabled = true;
            DisplayBudgetMegabytes = SettingsCatalog.DefaultDisplayBudgetMegabytes;
            LogFileNameFormat = SettingsCatalog.DefaultLogFileNameFormat;
            SendPrefixEnabled = true;
            SendPrefix = "TX > ";
        }

        if (all || section == "send")
        {
            DefaultSendMode = SendMode.Str;
            DefaultNewline = NewlinePolicy.None;
        }

        if (all || section == "appearance")
        {
            SearchOpacity = 1d;
            LogFontSize = SettingsCatalog.DefaultLogFontSize;
            LogFontFamily = SettingsCatalog.DefaultLogFontFamily;
            CoverPageAnimationEnabled = true;
            WordWrap = false;
            ShowLineNumbers = true;
            HighlightCurrentLine = true;
            ShowControlCharacters = false;
            ShowSpaces = false;
            ShowTabs = false;
            IsSidebarVisible = true;
            IsBottomSendVisible = true;
            ShowHiddenPorts = false;
            ShowSerialPorts = true;
            ShowVirtualPorts = true;
            PortSortMode = PortSortMode.NameAscending;
            SplitOrientation = SplitLayoutOrientation.Vertical;
            SplitterRatio = 0.5d;
        }

        if (all)
        {
            TelnetPort = SettingsCatalog.DefaultTelnetPort;
            TelnetAllowRemote = false;
            TelnetAuthenticationEnabled = false;
            TelnetUsername = string.Empty;
        }
    }

    private static string? FormatOption<T>(T value, IReadOnlyDictionary<string, T> options)
    {
        if (value is null) return null;
        foreach ((string key, T candidate) in options)
        {
            if (EqualityComparer<T>.Default.Equals(candidate, value)) return key;
        }
        return value.ToString();
    }

    private static bool TryParsePositiveInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool TryNormalizeLocalFilePath(string? text, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1024 || text.Any(char.IsControl) ||
            text.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        try
        {
            string full = Path.GetFullPath(text);
            if (!Path.IsPathFullyQualified(full) || full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            path = full;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
