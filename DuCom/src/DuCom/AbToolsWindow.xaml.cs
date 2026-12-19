using System.Windows;
using DuCom.Services;
using Microsoft.Win32;

namespace DuCom;

internal partial class AbToolsWindow : Window
{
    internal AbProfile Profile { get; private set; }
    internal AbToolsWindow(AbProfile profile)
    {
        InitializeComponent();
        Profile = profile;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        Ide.Text = profile.Ide; Tool.Text = profile.Downloader;
        EnableFlash.IsChecked = profile.FlashEnabled;
        RestorePort.IsChecked = profile.Restore; Remember.IsChecked = profile.Remember;
    }
    private void BrowseIde(object sender, RoutedEventArgs e) => Browse(Ide, "codeblocks.exe");
    private void BrowseTool(object sender, RoutedEventArgs e) => Browse(Tool, "Downloader.exe");
    private void Browse(System.Windows.Controls.TextBox field, string name)
    {
        var picker = new OpenFileDialog { Filter = $"{name}|{name}", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) field.Text = picker.FileName;
    }
    private async void Save(object sender, RoutedEventArgs e)
    {
        var next = Profile with
        {
            FlashEnabled = EnableFlash.IsChecked == true, Quiet = true, AutoStart = true,
            Ide = Ide.Text.Trim().Trim('"'), Downloader = Tool.Text.Trim().Trim('"'),
            Restore = RestorePort.IsChecked == true, Remember = Remember.IsChecked == true
        };
        Fields.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            await Task.Run(next.CheckTools);
            if (!IsLoaded) return;
            next.Save(); Profile = next;
            Program.DiagnosticLog?.Information($"[AB] tools.saved auto={next.AutoStart} restore={next.Restore} remember={next.Remember}");
            DialogResult = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = AbTrace.Reason(ex);
            Program.DiagnosticLog?.Warning("[AB] tools.rejected " + reason);
            if (IsLoaded) ThemedMessageDialog.ShowInfo(this, FindResource("Ab.Scope") + "\n" + reason, Title);
        }
        finally { Fields.IsEnabled = SaveButton.IsEnabled = true; }
    }
}
