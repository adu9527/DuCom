using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.Core.Diagnostics;
using DuCom.Core.Sending;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    [RelayCommand(CanExecute = nameof(CanOpen))] private Task OpenAsync() => Workspace.OpenPortAsync(SelectedPort!);
    private bool CanOpen() => SelectedPort is { } port &&
        _discoveredPortNames.Contains(port, StringComparer.OrdinalIgnoreCase);

    [RelayCommand] private void ClearDisplay() => Workspace.ClearActiveDisplay();

    [RelayCommand] private void FormatJson() => Workspace.FormatJson();
    [RelayCommand] private void JoinLines() => Workspace.JoinLines();

    [RelayCommand]
    private Task LoadSendFileAsync(SessionViewModel? session) =>
        Workspace.LoadSendFileAsync(session ?? SerialParameters.TargetSession as SessionViewModel);

    [RelayCommand]
    private static void OpenApplicationFolder() =>
        Process.Start(new ProcessStartInfo(AppContext.BaseDirectory) { UseShellExecute = true });

    [RelayCommand]
    private static void ExitApplication()
    {
        if (Application.Current.MainWindow is MainWindow window)
        {
            window.RequestExit();
        }
    }

    [RelayCommand]
    private static void OpenDiagnosticFolder() => SystemLogAccess.OpenCurrent();

    [RelayCommand]
    private static void OpenDocumentation()
    {
        string language = ((App)Application.Current).CurrentLanguage;
        string url = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase)
            ? EnglishUserManualUrl
            : ChineseUserManualUrl;
        OpenUrl(url);
    }

    [RelayCommand]
    private static void ShowAbout()
    {
        AboutWindow window = new() { Owner = Application.Current.MainWindow };
        window.ShowDialog();
    }

    [RelayCommand]
    private static void CheckForUpdates()
    {
        Services.Updates.UpdateFlow.EnsureDownloadPromptSubscription();
        UpdateWindow.Show(Application.Current.MainWindow);
    }

    [RelayCommand]
    private static void OpenFeedback()
    {
        FeedbackWindow.ShowOrActivate();
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private global::DuCom.Automation.CommandRegistry? _controlCommands;
    internal global::DuCom.Automation.CommandRegistry ControlCommands
    {
        get
        {
            if (_grant is { IsEnabled: false }) DropGrant();
            if (_controlFullEnabled)
            {
                return _fullControlRegistry ??= CreateFullControlRegistry();
            }
            return _controlCommands ??= CreateControlRegistry(this);
        }
    }

    private Func<SerialSnapshot>? _serialCapture;
    internal void EnableSerialSnapshotQueries(Func<SerialSnapshot> capture)
    {
        _serialCapture = capture;
        RebuildControlRegistry();
    }

    internal static global::DuCom.Automation.CommandRegistry CreateControlRegistry(
        ApplicationSettingsViewModel settings, Func<SerialSnapshot>? capture = null, ILogPageSource? logs = null) => new([
        global::DuCom.Automation.ViewCommands.Sidebar(() => settings.IsSidebarVisible, value => settings.IsSidebarVisible = value),
        BottomSendViewCommand.Create(() => settings.IsBottomSendVisible, value => settings.IsBottomSendVisible = value),
        .. DisplaySettingCommands.Create(settings),
        .. capture is null ? Array.Empty<global::DuCom.Automation.CommandSpec>() : SerialSnapshotCommands.Create(capture),
        .. logs is null ? Array.Empty<global::DuCom.Automation.CommandSpec>() : LogPageCommands.Create(logs, new())
    ]);

    [RelayCommand]
    private void ToggleSidebar() => ControlCommands.Dispatch(global::DuCom.Automation.Request.Create("view.sidebar", IsSidebarVisible ? "off" : "on"));

    [RelayCommand]
    private void ToggleBottomSend() => ControlCommands.Dispatch(global::DuCom.Automation.Request.Create(
        BottomSendViewCommand.Id, IsBottomSendVisible ? "off" : "on"));

    [RelayCommand]
    private void ToggleFollowEnd()
    {
        Workspace.ToggleActiveFollowEnd();
    }

    [RelayCommand]
    private void ToggleDefaultReceiveMode()
    {
        Workspace.ToggleActiveReceiveMode();
    }

    [RelayCommand]
    private void ToggleDefaultTimestamp()
    {
        Workspace.ToggleActiveTimestamp();
    }

    [RelayCommand]
    private void ToggleSelectedSendMode()
    {
        Workspace.ToggleActiveSendMode();
    }

    private void NotifyCommandStates()
    {
        OpenCommand.NotifyCanExecuteChanged();
        Workspace.NotifyCommandStatesFromMain();
    }
    private void NotifyOpenCommandState() => OpenCommand.NotifyCanExecuteChanged();
}
