using CommunityToolkit.Mvvm.Input;
using DuCom.Services;
using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Windows;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    [RelayCommand]
    private async Task InspectAbProjectAsync()
    {
        var owner = Application.Current.MainWindow;
        string title = GetResourceString("Ab.Inspect");
        var picker = new OpenFileDialog { Title = title, Filter = "Code::Blocks (*.cbp)|*.cbp", CheckFileExists = true };
        if (picker.ShowDialog(owner) != true) return;
        string? target = ThemedInputDialog.Prompt(owner, GetResourceString("Ab.Target"), title, string.Empty);
        if (string.IsNullOrWhiteSpace(target)) return;
        string report;
        try
        {
            string path = picker.FileName;
            if (!path.EndsWith(".cbp", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidDataException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var plan = await Task.Run(async () =>
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
                string xml = await AbBuildPlan.ReadBoundedAsync(stream, timeout.Token).ConfigureAwait(false);
                return new AbBuildPlan(xml, target, 1);
            }, timeout.Token).WaitAsync(timeout.Token);
            var info = plan.Inspection;
            report = !info.Succeeded ? GetResourceString("Ab.Failed") + " " + info.Code :
                string.Format(CultureInfo.CurrentCulture, GetResourceString("Ab.Report"), info.TargetName,
                    info.TargetCompilerId ?? info.ProjectCompilerId ?? "—", info.OutputRelativePath ?? "—",
                    info.ProjectHooks.BeforeCount + info.TargetHooks.BeforeCount,
                    info.ProjectHooks.AfterCount + info.TargetHooks.AfterCount,
                    plan.AllowsSimulation ? GetResourceString("Ab.Simulation") : GetResourceString("Ab.Review"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or TimeoutException or OperationCanceledException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            report = GetResourceString("Ab.Failed");
        }
        if (owner.IsLoaded) ThemedMessageDialog.ShowInfo(owner, report, title);
    }
}
