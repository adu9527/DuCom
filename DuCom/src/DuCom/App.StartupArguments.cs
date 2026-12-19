using System.Globalization;
using System.IO;
using System.Text.Json;

namespace DuCom;

internal sealed record ControlStartupOptions(bool Enabled, bool SerialRead, bool EnableWrite);

internal static class StartupOptions
{
    internal static (bool Enabled, bool SerialRead) ResolveControlAccess(IReadOnlyDictionary<string, string> args)
    {
        ControlStartupOptions options = ResolveControlOptions(args);
        return (options.Enabled, options.SerialRead);
    }

    internal static ControlStartupOptions ResolveControlOptions(IReadOnlyDictionary<string, string> args)
    {
        bool Enabled(string key) => args.TryGetValue(key, out string? value) && bool.TryParse(value, out bool flag) && flag;
        bool control = Enabled("enable-control");
        bool write = control && Enabled("enable-write");
        return new(control, control && Enabled("allow-serial-read"), write);
    }

    internal static Dictionary<string, string> ParseArguments(string[] values)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < values.Length; index++)
        {
            if (values[index].StartsWith("--", StringComparison.Ordinal))
            {
                string key = values[index][2..];
                if (index + 1 < values.Length && !values[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    result[key] = values[++index];
                }
                else
                {
                    result[key] = "true";
                }
            }
        }

        return result;
    }

    internal static string NormalizeThemeMode(string? mode) =>
        mode?.Equals("Light", StringComparison.OrdinalIgnoreCase) == true ? "Light"
        : mode?.Equals("Dark", StringComparison.OrdinalIgnoreCase) == true ? "Dark"
        : "System";
}

public partial class App
{
    private static string ResolveLanguage(Dictionary<string, string> arguments)
    {
        string requested = arguments.TryGetValue("language", out string? language)
            ? language
            : CultureInfo.CurrentUICulture.Name;
        return string.Equals(requested, "zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
    }

    private static string ResolveThemeMode(Dictionary<string, string> arguments, string persistedThemeMode)
    {
        string requested = arguments.TryGetValue("theme", out string? theme) ? theme : persistedThemeMode;
        return StartupOptions.NormalizeThemeMode(requested);
    }

    private static string LoadPersistedThemeMode()
    {
        try
        {
            string path = Services.AppSettingsService.SettingsFilePath;
            if (!File.Exists(path))
            {
                return "System";
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("ThemeMode", out JsonElement value)
                ? StartupOptions.NormalizeThemeMode(value.GetString())
                : "System";
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning("Failed to read startup theme from settings.", exception);
            return "System";
        }
    }
}
