using System.IO;
using System.Runtime.InteropServices;
using DuCom.Core.Diagnostics;
using DuCom.Services;
using DuCom.Services.Plugins;
using Velopack;

namespace DuCom;

public static class Program
{
    private const string SingleInstanceMutexName = @"Local\DuCom.Application.SingleInstance";

    private static DiagnosticFileLog? _log;
    private static Mutex? _singleInstanceMutex;
    private static readonly ShutdownWatchdog ShutdownGuard = new(TimeSpan.FromSeconds(15), () =>
    {
        _log?.Error("Application shutdown exceeded 15 seconds; terminating the host and its plugin workers to release the single-instance lock.");
        using System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
        try { process.Kill(entireProcessTree: true); }
        finally { Environment.Exit(-1); }
    });

    internal static void BeginShutdown() => ShutdownGuard.Start();

    internal static DiagnosticFileLog? DiagnosticLog => _log;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--plugin-worker", StringComparer.OrdinalIgnoreCase))
        {
            return PluginWorker.PluginWorkerMain.Run();
        }

        if (TryParseWaitParent(args, out int parentPid))
        {
            WaitForParentExit(parentPid, TimeSpan.FromSeconds(30));
        }

        VelopackApp.Build().Run();
        RefreshInstalledUninstallWizard();
        if (!TryAcquireSingleInstanceLock())
        {
            return 0;
        }

        string logDirectory = SystemLogAccess.DirectoryPath;
        DiagnosticFileLog.PruneDirectory(logDirectory);
        string logFileName = $"ducom-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log";
        _log = new DiagnosticFileLog(logDirectory, logFileName);
        SystemLogAccess.EnforceQuota(_log.FilePath);

        try
        {
            _log.Information($"Process starting. ApplicationVersion={PluginHostVersion.ApplicationVersion}; PluginCompatibilityVersion={PluginHostVersion.CompatibilityVersion}; Runtime={RuntimeInformation.FrameworkDescription}; OS={RuntimeInformation.OSDescription}; BaseDirectory={AppContext.BaseDirectory}");
            App app = new();
            app.InitializeComponent();
            app.DiagnosticLog = _log;
            int exitCode = app.Run();
            _log.Information($"Process exited normally. ExitCode={exitCode}");
            return exitCode;
        }
        catch (Exception exception)
        {
            _log.Error($"Fatal exception in the application entry point. {UiDiagnosticTrace.LastActionContext}", exception);
            ShowStartupFailure(_log.FilePath);
            return -1;
        }
        finally
        {
            BeginShutdown();
            try
            {
                _log.Dispose();
                _log = null;
            }
            finally
            {
                ReleaseSingleInstanceLock();
                ShutdownGuard.Complete();
            }
        }
    }

    // Velopack writes its own uninstall entry during updates. Reapply the branded entry
    // on normal installed launches, after the update engine has finished its registry work.
    private static void RefreshInstalledUninstallWizard()
    {
        if (Services.Updates.BuildDistribution.Current != Services.Updates.DistributionKind.Installed) return;
        try
        {
            string current = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string wizard = Path.Combine(current, "DuCom.Uninstall.exe");
            if (!string.Equals(Path.GetFileName(current), "current", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(wizard) || Path.GetDirectoryName(current) is not { } root
                || !File.Exists(Path.Combine(root, "Update.exe")) || File.Exists(Path.Combine(root, ".portable"))) return;
            using Microsoft.Win32.RegistryKey? entry = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DuCom", writable: true);
            if (entry?.GetValue("InstallLocation") is not string registered
                || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)), root, StringComparison.OrdinalIgnoreCase)) return;
            string expected = $"\"{wizard}\" --uninstall";
            if (!string.Equals(entry.GetValue("UninstallString") as string, expected, StringComparison.OrdinalIgnoreCase))
                entry.SetValue("UninstallString", expected);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The default Velopack entry remains valid; this must never affect application startup.
        }
    }

    /// <summary>
    /// A second instance cannot coexist with the first: the portable self-update swap
    /// would fail while another process still has the executable loaded. Fail-open when
    /// the mutex itself misbehaves so the mutex can never brick startup.
    /// </summary>
    private static bool TryAcquireSingleInstanceLock()
    {
        if (TryAcquireSingleInstanceLock(SingleInstanceMutexName, out _singleInstanceMutex))
        {
            return true;
        }

        System.Windows.MessageBox.Show(
            "DuCom 已在运行。\nDuCom is already running.",
            "DuCom",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Information);
        return false;
    }

    internal static bool TryAcquireSingleInstanceLock(string mutexName, out Mutex? ownedMutex)
    {
        ownedMutex = null;
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, mutexName);
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    return false;
                }
            }
            catch (AbandonedMutexException)
            {
                // The previous owner exited without releasing the mutex; we now own it.
            }

            ownedMutex = mutex;
            return true;
        }
        catch
        {
            mutex?.Dispose();
            return true;
        }
    }

    private static void ReleaseSingleInstanceLock()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }

    private static bool TryParseWaitParent(string[] args, out int parentPid)
    {
        parentPid = 0;
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], "--wait-parent", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[index + 1], out int pid))
            {
                parentPid = pid;
                return true;
            }
        }

        return false;
    }

    private static void WaitForParentExit(int parentPid, TimeSpan timeout)
    {
        try
        {
            using System.Diagnostics.Process parent = System.Diagnostics.Process.GetProcessById(parentPid);
            parent.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (Exception)
        {
        }
    }

    private static void ShowStartupFailure(string logPath)
    {
        try
        {
            System.Windows.MessageBox.Show(
                $"DuCom 启动失败。\nDuCom failed to start.\n\n诊断日志 / Diagnostic log:\n{logPath}",
                "DuCom 启动错误 / Startup error",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
        catch
        {
        }
    }
}
