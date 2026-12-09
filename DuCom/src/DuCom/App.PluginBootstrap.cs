using System.IO;

namespace DuCom;

public partial class App
{
    private void InitializePluginSystem()
    {
        if (_compositionRoot is null)
        {
            return;
        }

        try
        {
            ViewModels.MainViewModel mainViewModel = _compositionRoot.MainViewModel;
            Services.Plugins.PluginSystemHost pluginSystem = new(
                () => mainViewModel.Workspace.Sessions
                    .Concat(mainViewModel.Workspace.RightSessions)
                    .DistinctBy(session => session.WorkspaceSession.RuntimeId),
                () => mainViewModel.AvailablePorts,
                _compositionRoot.SerialLeases,
                logDirectoryProvider: () => mainViewModel.LogDirectory);
            mainViewModel.AttachPluginSystem(pluginSystem);
            _pluginSystemHost = pluginSystem;
            string legacySettings = ReadSettingsText();
            string? legacyPreferences = ReadFileIfExists(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DuCom",
                "log-package-preferences.json"));
            // Startup verification walks the embedded plugin runtime (tens of megabytes) and
            // runs synchronously before its first await. Keep it off the UI thread so the shell
            // paints and the serial-port list appears immediately; every plugin event that
            // reaches the UI already marshals through the dispatcher, and the shell tolerates
            // a plugin system that becomes ready a moment later.
            _ = Task.Run(() => InitializePluginSystemAsync(pluginSystem, legacySettings, legacyPreferences));
        }
        catch (Exception exception)
        {
            DiagnosticLog?.Error("Plugin system startup failed; the core continues without plugins.", exception);
        }
    }

    private static async Task InitializePluginSystemAsync(
        Services.Plugins.PluginSystemHost pluginSystem,
        string legacySettings,
        string? legacyPreferences)
    {
        try
        {
            await pluginSystem.InitializeAsync(legacySettings, legacyPreferences);
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Error(
                "Plugin system startup failed; details are available in the plugin manager and diagnostic log.",
                exception);
        }
    }

    private static string ReadSettingsText()
    {
        try
        {
            string path = Services.AppSettingsService.SettingsFilePath;
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning(
                "Application settings could not be read; legacy plugin preference migration is skipped for this launch.",
                exception);
            return string.Empty;
        }
    }

    private static string? ReadFileIfExists(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning(
                "Legacy log-package preferences file could not be read.", exception);
            return null;
        }
    }
}
