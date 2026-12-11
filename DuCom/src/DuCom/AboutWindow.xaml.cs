using System.Diagnostics;
using DuCom.ViewModels;
using Wpf.Ui.Controls;

namespace DuCom;

public partial class AboutWindow : FluentWindow, IDisposable
{
    private readonly AboutViewModel _viewModel = new();

    public AboutWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Closed += OnClosed;
    }

    private void Close_Click(object sender, System.Windows.RoutedEventArgs e) => Close();

    private void CheckUpdates_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        DuCom.Services.Updates.UpdateFlow.EnsureDownloadPromptSubscription();
        // The update window must outlive this dialog. An owned window is destroyed together
        // with its owner, so owning it to About meant closing About also killed the update
        // window. Own it to the main window instead and keep it independent of this dialog.
        UpdateWindow.Show(System.Windows.Application.Current?.MainWindow);
    }

    private void GitHub_Click(object sender, System.Windows.RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_viewModel.GitHubUrl) { UseShellExecute = true });

    public void Dispose()
    {
        Closed -= OnClosed;
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnClosed(object? sender, EventArgs e) => Dispose();
}
