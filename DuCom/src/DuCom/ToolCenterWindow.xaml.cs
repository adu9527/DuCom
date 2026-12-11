using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DuCom.Services;
using DuCom.Services.Shortcuts;
using DuCom.ViewModels;
using Wpf.Ui.Controls;

namespace DuCom;

public partial class ToolCenterWindow : FluentWindow, IAsyncDisposable
{
    private readonly ToolCenterViewModel _viewModel;

    public ToolCenterWindow(
        string page,
        ShortcutManager? shortcutManager = null,
        MainViewModel? mainViewModel = null,
        TelnetBridgeService? telnetBridge = null)
    {
        InitializeComponent();
        _viewModel = new ToolCenterViewModel(shortcutManager, mainViewModel, telnetBridge);
        _viewModel.SelectedTabIndex = ToolCenterPages.IndexOf(page);
        DataContext = _viewModel;
        Closed += OnClosed;
    }

    private void SendHistory_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Controls.ListBox list && list.SelectedItem is string entry)
        {
            _viewModel.UseSendHistoryEntryCommand.Execute(entry);
        }
    }

    private void UseSendHistory_Click(object sender, RoutedEventArgs e)
    {
        if (((System.Windows.Controls.MenuItem)sender).Parent is ContextMenu menu &&
            menu.PlacementTarget is System.Windows.Controls.ListBox list &&
            list.SelectedItem is string entry)
        {
            _viewModel.UseSendHistoryEntryCommand.Execute(entry);
        }
    }

    private void TelnetPassword_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.PasswordBox passwordBox)
        {
            _viewModel.TelnetPassword = passwordBox.Password;
        }
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        try
        {
            await DisposeAsync();
        }
        catch (Exception exception)
        {
            // An async void Closed handler rethrows on the dispatcher, which the host turns
            // into a whole-application shutdown. Closing this window must never do that.
            Program.DiagnosticLog?.Warning("Tool center window cleanup failed while closing.", exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _viewModel.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    internal Task SmokeTelnetAsync() => _viewModel.SmokeTelnetAsync();
}
