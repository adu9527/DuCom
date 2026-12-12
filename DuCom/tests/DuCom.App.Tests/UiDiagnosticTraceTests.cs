using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using DuCom.Core.Diagnostics;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class UiDiagnosticTraceTests
{
    [Fact]
    public async Task ObservesButtonsMenusAndWindowLifecycleWithoutChangingActionsOrLoggingContent()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ducom-ui-trace-");
        try
        {
            using DiagnosticFileLog log = new(directory.FullName);
            await using (UiDiagnosticTrace trace = new(log))
            {
                WpfTestDispatcher.Run(() =>
                {
                    trace.Start();
                    Button button = new() { Name = "ProbeButton", Content = "private-caption" };
                    button.SetBinding(ButtonBase.CommandProperty, new Binding("ProbeCommand"));
                    Window window = new() { Name = "ProbeWindow", Title = "private-window-title", Content = button, ShowInTaskbar = false };
                    try
                    {
                        window.Show();
                        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(static () => { }));
                        int clicks = 0;
                        button.Click += (_, args) => { Assert.False(args.Handled); clicks++; };
                        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                        Assert.Equal(1, clicks);
                        Assert.Contains("LastUiCommand=ProbeCommand", UiDiagnosticTrace.LastActionContext, StringComparison.Ordinal);
                        UiDiagnosticTrace.ObservePress(button);
                        Assert.Equal(1, clicks); // A press observation never dispatches the button's action.

                        MenuItem menu = new() { Name = "ProbeMenu", Header = "private-menu-header" };
                        MenuItem parent = new();
                        parent.Items.Add(menu);
                        ContextMenu popup = new() { PlacementTarget = button };
                        popup.Items.Add(parent);
                        RoutedEventArgs handled = new(MenuItem.ClickEvent, menu) { Handled = true };
                        menu.RaiseEvent(handled);
                        Assert.True(handled.Handled);
                        parent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, parent));
                        window.Hide();
                        window.Show();
                    }
                    finally { window.Close(); }
                });
            }

            using FileStream stream = new(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            string content = await reader.ReadToEndAsync();
            string[] lines = content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(4, lines.Count(line => line.Contains("UI action.", StringComparison.Ordinal)));
            Assert.Single(lines, line => line.Contains("Event=Pressed;", StringComparison.Ordinal));
            Assert.Equal(2, lines.Count(line => line.Contains("Event=Shown; Window=Window#", StringComparison.Ordinal)));
            Assert.Contains("Event=Hidden; Window=Window#", content, StringComparison.Ordinal);
            Assert.Contains("Event=Closed; Window=Window#", content, StringComparison.Ordinal);
            Assert.Contains(":ProbeWindow; Control=Button#", content, StringComparison.Ordinal);
            Assert.Contains(":ProbeWindow; Control=MenuItem#", content, StringComparison.Ordinal);
            Assert.Contains(":ProbeButton; Command=ProbeCommand", content, StringComparison.Ordinal);
            Assert.DoesNotContain("private-", content, StringComparison.Ordinal);
            Assert.DoesNotContain("UI diagnostic loss", content, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task NativeDialogReturnsOriginalResultAndRethrowsOriginalError()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ducom-dialog-trace-");
        try
        {
            using DiagnosticFileLog log = new(directory.FullName);
            await using (UiDiagnosticTrace trace = new(log))
            {
                WpfTestDispatcher.Run(() =>
                {
                    trace.Start();
                    int invocations = 0;
                    bool result = UiDiagnosticTrace.TraceNativeDialog("OpenFileDialog", "Probe", () => { invocations++; return false; },
                        static value => value ? "Accepted" : "Cancelled");
                    Assert.False(result);
                    Assert.Equal(1, invocations);
                    InvalidOperationException expected = new("private-exception-message");
                    Assert.Same(expected, Assert.Throws<InvalidOperationException>(() =>
                        UiDiagnosticTrace.TraceNativeDialog<int>("SaveFileDialog", "Probe", () => throw expected, static _ => "Unknown")));
                });
            }

            using FileStream stream = new(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            string content = await reader.ReadToEndAsync();
            Assert.Contains("Event=Opening; Dialog=OpenFileDialog; Caller=Probe", content, StringComparison.Ordinal);
            Assert.Contains("Event=Closed; Dialog=OpenFileDialog; Result=Cancelled", content, StringComparison.Ordinal);
            Assert.Contains("Event=Failed; Dialog=SaveFileDialog; ExceptionType=InvalidOperationException", content, StringComparison.Ordinal);
            Assert.DoesNotContain("private-exception-message", content, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }
}
