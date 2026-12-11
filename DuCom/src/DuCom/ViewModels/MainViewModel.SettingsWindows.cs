using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    [RelayCommand]
    private async Task ToggleSettingsAsync()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }

        if (_serialParametersWindow is { IsLoaded: true })
        {
            if (!await SerialParameters.FlushAsync())
            {
                _serialParametersWindow.Activate();
                return;
            }

            _allowSerialParametersWindowClose = true;
            _serialParametersWindow.Close();
        }

        SerialParameters.BeginDefault(GetDefaultSerialSettings(), DefaultSendMode, DefaultNewline);
        _settingsWindow = new SettingsWindow()
        {
            Owner = Application.Current.MainWindow,
            DataContext = this,
        };
        _settingsWindow.Closed += (_, _) =>
        {
            ShortcutsSettings.CancelPendingEdit();
            _settingsWindow = null;
        };
        _settingsWindow.Show();
    }

    [RelayCommand]
    private void OpenSerialParameters(SessionViewModel? session)
    {
        session ??= Workspace.SelectedSession;
        if (session is null)
        {
            return;
        }

        if (_serialParametersWindow is { IsLoaded: true })
        {
            _serialParametersWindow.SelectCategory(1);
            _serialParametersWindow.SetWindowTitle(GetResourceString("Settings.SerialParameters"));
            _serialParametersWindow.Activate();
            return;
        }

        SerialParameters.BeginSession(session);
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Close();
        }

        _serialParametersWindow = new SettingsWindow(selectedCategory: 1, transportOnly: true)
        {
            Owner = Application.Current.MainWindow,
            DataContext = this,
            Title = GetResourceString("Settings.SerialParameters"),
        };
        _allowSerialParametersWindowClose = false;
        _serialParametersWindow.Closing += OnSerialParametersWindowClosing;
        _serialParametersWindow.Closed += (_, _) =>
        {
            if (_serialParametersWindow is not null)
            {
                _serialParametersWindow.Closing -= OnSerialParametersWindowClosing;
            }

            _serialParametersWindow = null;
            SerialParameters.End();
            _allowSerialParametersWindowClose = false;
        };
        _serialParametersWindow.Show();
    }

    private async void OnSerialParametersWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowSerialParametersWindowClose)
        {
            return;
        }

        e.Cancel = true;
        bool flushed;
        try
        {
            flushed = await SerialParameters.FlushAsync();
        }
        catch (Exception exception)
        {
            // Keep the window open instead of letting the exception escape an async void
            // Closing handler: that would shut down the entire host right after a close.
            Program.DiagnosticLog?.Warning("Serial parameters flush failed while closing the settings window.", exception);
            return;
        }

        if (!flushed)
        {
            return;
        }

        _allowSerialParametersWindowClose = true;
        if (sender is SettingsWindow window)
        {
            // Closing is still in progress after the awaited settings flush. Queue the
            // final request so WPF receives it only after this notification has returned.
            _ = window.Dispatcher.BeginInvoke(
                window.Close,
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private async Task<bool> PrepareSessionCloseAsync(SessionViewModel session)
    {
        if (!ReferenceEquals(SerialParameters.TargetSession, session)) return true;
        if (!await SerialParameters.FlushAsync()) return false;

        SerialParameters.End();
        if (_serialParametersWindow is { IsLoaded: true } window)
        {
            _allowSerialParametersWindowClose = true;
            window.Close();
        }
        return true;
    }

    [RelayCommand]
    private void OpenSendOptions(SessionViewModel? session)
    {
        OpenSerialParameters(session);
        if (_serialParametersWindow is not { IsLoaded: true })
        {
            return;
        }

        _serialParametersWindow.SelectCategory(5);
        _serialParametersWindow.SetWindowTitle(GetResourceString("Send.Options"));
        _serialParametersWindow.Activate();
    }

    [RelayCommand]
    private static void OpenBackupFolder()
    {
        Directory.CreateDirectory(UserDataBackupService.BackupDirectory);
        Process.Start(new ProcessStartInfo(UserDataBackupService.BackupDirectory) { UseShellExecute = true });
    }

    private void ApplySystemBehaviorSettings()
    {
        SystemPowerService.SetPreventSleep(PreventSleep);
        if (!AutoBackupEnabled)
        {
            return;
        }

        DateTimeOffset? latest = UserDataBackupService.GetLatestBackupTime();
        if (latest.HasValue && DateTimeOffset.UtcNow - latest.Value < TimeSpan.FromDays(Math.Max(1, AutoBackupPeriodDays)))
        {
            return;
        }

        try
        {
            string path = UserDataBackupService.CreateBackup();
            Program.DiagnosticLog?.Information($"Automatic user-data backup created. Path={path}");
        }
        catch (Exception exception)
        {
            Program.DiagnosticLog?.Warning("Automatic user-data backup failed.", exception);
        }
    }
}
