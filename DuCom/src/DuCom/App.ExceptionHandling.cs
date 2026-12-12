using System.Diagnostics;
using System.Windows.Threading;
using DuCom.Services;

namespace DuCom;

public partial class App
{
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Trace.TraceError(e.Exception.ToString());
        DiagnosticLog?.Error($"Unhandled Dispatcher exception. {UiDiagnosticTrace.LastActionContext}", e.Exception);
        e.Handled = true;
        try
        {
            // Only prompt while the shell is still visible: during teardown the main window is
            // already hidden, and a modal dialog owned by it would block or never show.
            if (MainWindow is { IsVisible: true })
            {
                ThemedMessageDialog.Show(
                    MainWindow,
                    (string)FindResource("Error.UnhandledMessage"),
                    (string)FindResource("Error.UnhandledTitle"),
                    ThemedMessageDialogKind.Error);
            }
        }
        catch (Exception dialogFailure)
        {
            // A failing error dialog must never mask the original exception or block exit.
            DiagnosticLog?.Warning("Failed to present the unhandled-exception dialog.", dialogFailure);
        }
        // Keep the dispatcher pumping while MainWindow asynchronously stops plugins
        // and serial sessions. Synchronous OnExit cleanup can otherwise deadlock on UI work.
        Program.BeginShutdown();
        if (MainWindow is DuCom.MainWindow window)
        {
            window.RequestExit();
        }
        else
        {
            Shutdown(-1);
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Trace.TraceError(e.ExceptionObject?.ToString());
        DiagnosticLog?.Error(
            $"Unhandled AppDomain exception. IsTerminating={e.IsTerminating}; {UiDiagnosticTrace.LastActionContext}",
            e.ExceptionObject as Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Trace.TraceError(e.Exception.ToString());
        DiagnosticLog?.Error($"Unobserved Task exception. {UiDiagnosticTrace.LastActionContext}", e.Exception);
        e.SetObserved();
    }
}
