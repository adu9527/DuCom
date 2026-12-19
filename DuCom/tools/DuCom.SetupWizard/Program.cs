using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DuCom.SetupWizard;

internal static class Program
{
    private const string EngineResource = "DuCom.SetupWizard.VelopackSetup.exe";
    private const string WizardFileName = "DuCom.Uninstall.exe";
    internal static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
    private static readonly long InstallPayloadBytes = ReadInstallPayloadBytes();
    private static long ReadInstallPayloadBytes()
    {
        string? raw = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "DuComInstallBytes")?.Value;
        return long.TryParse(raw, out long value) && value > 0 ? value : 0;
    }
    private static string PackId => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "DuComPackId").Value!;
    private static string RegistryPath => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackId;
    internal static string DefaultInstallDirectory => GetUninstallRoot()
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", PackId);

    internal static bool CanInstallTo(string path)
    {
        if (File.Exists(path) || string.Equals(Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!), StringComparison.OrdinalIgnoreCase)) return false;
        string? existing = path;
        while (existing is not null)
        {
            if (Directory.Exists(existing) && File.GetAttributes(existing).HasFlag(FileAttributes.ReparsePoint)) return false;
            existing = Path.GetDirectoryName(existing);
        }
        if (!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any()) return true;
        return string.Equals(Path.TrimEndingDirectorySeparator(path), GetUninstallRoot(), StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(path, "Update.exe")) && File.Exists(Path.Combine(path, "current", "DuCom.exe"));
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--verify-package", StringComparer.OrdinalIgnoreCase))
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EngineResource);
            return stream is { Length: > 0 } ? 0 : 1;
        }
        // A separate package ID lets the build exercise the real engines. The production
        // installer never accepts these switches and never installs without its UI.
        if (PackId == "DuCom.InstallerTest" && args.Length == 2 && args[0] is "--isolated-install-test" or "--isolated-remove-test")
        {
            try
            {
                string testRoot = args[1];
                if (!IsTestRoot(testRoot)) return 1;
                if (args[0] == "--isolated-remove-test")
                {
                    RemoveAsync(testRoot).GetAwaiter().GetResult();
                    return 0;
                }
                if (Directory.Exists(testRoot) || GetUninstallRoot() is not null) return 1;
                return InstallAsync(testRoot, CancellationToken.None).GetAwaiter().GetResult() == 0
                    && RegisterUninstallWizard(testRoot) ? 0 : 1;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        PurgeStaleWorkDirectories();
        string? preview = args is ["--preview", var page, var folder] && Directory.Exists(folder) ? page : null;
        bool uninstall = args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(Application.ExecutablePath), WizardFileName, StringComparison.OrdinalIgnoreCase)
            || preview?.StartsWith("remove-", StringComparison.Ordinal) == true;
        string? installRoot = uninstall && preview is null ? GetUninstallRoot() : null;
        if (uninstall && preview is null)
        {
            if (installRoot is null)
            {
                MessageBox.Show("找不到与此卸载向导匹配的 DuCom 安装。", "DuCom 卸载", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            if (!args.Contains("--uninstall-copy", StringComparer.OrdinalIgnoreCase))
                return RunUninstallCopy(installRoot);
            if (args is not ["--uninstall-copy", var expectedRoot]
                || !string.Equals(installRoot, expectedRoot, StringComparison.OrdinalIgnoreCase)
                || !IsInstalledWizard(installRoot)) return 1;
            ScheduleWorkDirectoryCleanup();
        }
        using SetupForm form = new(uninstall, installRoot);
        if (preview == "delete-test")
        {
            // Exercises the retry/delete path on a throwaway folder; never touches DuCom data.
            string fixture = Path.Combine(Path.GetTempPath(), "ducom-delete-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(fixture, "nested"));
            File.WriteAllBytes(Path.Combine(fixture, "nested", "payload.bin"), new byte[4096]);
            bool ok = TryDelete(fixture) && !Directory.Exists(fixture);
            File.WriteAllText(Path.Combine(args[2], "delete-result.txt"), ok ? "PASS" : "FAIL");
            return ok ? 0 : 1;
        }
        if (preview == "navigation-test")
        {
            try
            {
                form.VerifyFlowAndLayout();
                File.WriteAllText(Path.Combine(args[2], "navigation-result.txt"), "PASS");
                return 0;
            }
            catch (Exception exception)
            {
                File.WriteAllText(Path.Combine(args[2], "navigation-result.txt"), exception.ToString());
                return 1;
            }
        }
        if (preview is not null)
        {
            form.CapturePreview(preview, args[2]);
            return 0;
        }
        Application.Run(form);
        return form.ExitCode;
    }

    /// <summary>
    /// A locked file during a previous run can leave the extracted engine (tens of MB) behind in
    /// %TEMP%\DuCom-Setup. Older leftovers are removed the next time the wizard starts.
    /// </summary>
    private static void PurgeStaleWorkDirectories()
    {
        try
        {
            string root = Path.Combine(Path.GetTempPath(), "DuCom-Setup");
            if (!Directory.Exists(root)) return;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) < TimeSpan.FromHours(2)) continue;
                    Directory.Delete(directory, true);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    private static bool IsTestRoot(string path) => Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))), "DuCom.InstallerTest", StringComparison.OrdinalIgnoreCase);

    private static string? GetUninstallRoot()
    {
        using RegistryKey? entry = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return entry?.GetValue("InstallLocation") is string path && Path.IsPathFullyQualified(path)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : null;
    }

    private static bool IsInstalledWizard(string root) => File.Exists(Path.Combine(root, "Update.exe"))
        && File.Exists(Path.Combine(root, "current", "DuCom.exe"))
        && File.Exists(Path.Combine(root, "current", WizardFileName));

    private static int RunUninstallCopy(string root)
    {
        string installedWizard = Path.Combine(root, "current", WizardFileName);
        if (!IsInstalledWizard(root) || !string.Equals(installedWizard, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            return 1;

        string work = Path.Combine(Path.GetTempPath(), "DuCom-Setup", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(work);
            string copy = Path.Combine(work, WizardFileName);
            File.Copy(installedWizard, copy);
            ProcessStartInfo start = new(copy) { UseShellExecute = false, WorkingDirectory = work };
            start.ArgumentList.Add("--uninstall-copy");
            start.ArgumentList.Add(root);
            using Process child = Process.Start(start) ?? throw new InvalidOperationException("无法启动卸载向导。");
            return 0;
        }
        catch (Exception exception)
        {
            MessageBox.Show("无法启动卸载向导。\r\n\r\n" + exception.Message, "DuCom 卸载", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>
    /// The uninstall wizard runs from a temporary copy so Velopack can remove the installed
    /// directory. Windows cannot delete the running executable, so schedule a small detached
    /// cleanup command to remove this work directory after the process exits.
    /// </summary>
    private static void ScheduleWorkDirectoryCleanup()
    {
        try
        {
            string? work = Path.GetDirectoryName(Application.ExecutablePath);
            if (string.IsNullOrEmpty(work)) return;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "DuCom-Setup")));
            string fullWork = Path.TrimEndingDirectorySeparator(Path.GetFullPath(work));
            string? parent = Path.GetDirectoryName(fullWork);
            if (parent is null
                || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)), root, StringComparison.OrdinalIgnoreCase)
                || !fullWork.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
            string script = Path.Combine(Path.GetTempPath(), "DuCom-Setup-cleanup-" + Guid.NewGuid().ToString("N") + ".cmd");
            File.WriteAllText(script, """
                @echo off
                setlocal
                set "WORK=%DUCOM_SETUP_WORK%"
                set "ROOT=%DUCOM_SETUP_ROOT%"
                set "WAITPID=%DUCOM_SETUP_PID%"
                set /a WAITS=0
                :wait_loop
                if %WAITS% GEQ 60 goto cleanup
                tasklist /FI "PID eq %WAITPID%" 2>nul | find " %WAITPID% " >nul
                if errorlevel 1 goto cleanup
                set /a WAITS+=1
                timeout /t 1 /nobreak >nul
                goto wait_loop
                :cleanup
                if exist "%WORK%" rd /s /q "%WORK%" >nul 2>&1
                if exist "%ROOT%" rd "%ROOT%" >nul 2>&1
                endlocal
                (goto) 2>nul & del "%~f0"
                """, System.Text.Encoding.ASCII);
            ProcessStartInfo start = new("cmd.exe", $"/c \"{script}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            start.EnvironmentVariables["DUCOM_SETUP_WORK"] = fullWork;
            start.EnvironmentVariables["DUCOM_SETUP_ROOT"] = root;
            start.EnvironmentVariables["DUCOM_SETUP_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Process.Start(start);
        }
        catch (Exception) { }
    }

    internal static bool RegisterUninstallWizard(string installDirectory)
    {
        if (!IsInstalledWizard(installDirectory)) return false;
        using RegistryKey? entry = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true);
        if (entry?.GetValue("InstallLocation") is not string registered
            || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory)), StringComparison.OrdinalIgnoreCase)) return false;
        entry.SetValue("UninstallString", $"\"{Path.Combine(installDirectory, "current", WizardFileName)}\" --uninstall");
        return true;
    }

    internal static async Task RemoveAsync(string root)
    {
        if (!IsInstalledWizard(root) || !string.Equals(root, GetUninstallRoot(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前安装已变更，请从 Windows 设置重新打开卸载向导。");
        ProcessStartInfo start = new(Path.Combine(root, "Update.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
        };
        start.ArgumentList.Add("--uninstall");
        start.ArgumentList.Add("--silent");
        using Process engine = Process.Start(start) ?? throw new InvalidOperationException("无法启动卸载引擎。");
        await engine.WaitForExitAsync();
        if (engine.ExitCode != 0 || GetUninstallRoot() is not null || File.Exists(Path.Combine(root, "current", "DuCom.exe")))
            throw new InvalidOperationException($"卸载未完成（退出代码 {engine.ExitCode}）。请关闭 DuCom 后重试。");
    }

    /// <summary>
    /// Removes only folders this product owns: DuCom data under Local/Roaming AppData. The
    /// installer's temp work directory contains the running uninstall executable, so it cleans
    /// itself asynchronously after exit instead of being reported as a locked user-data folder.
    /// Every candidate is resolved, checked against those roots and rejected if it is a drive
    /// root, a reparse point, or a folder with any other name.
    /// </summary>
    internal static (List<string> Removed, List<string> Failed, long Bytes) RemoveUserData()
    {
        string[] roots =
        [
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))),
        ];
        string[] candidates =
        [
            Path.Combine(roots[0], "DuCom"),
            Path.Combine(roots[1], "DuCom"),
        ];
        List<string> removed = [], failed = [];
        long bytes = 0;
        foreach (string candidate in candidates)
        {
            if (!Directory.Exists(candidate)) continue;
            if (!IsSafeDuComPath(candidate, roots)) { failed.Add(candidate); continue; }
            long size = DirectorySize(candidate);
            if (TryDelete(candidate)) { removed.Add(candidate); bytes += size; }
            else failed.Add(candidate);
        }
        return (removed, failed, bytes);
    }

    internal static bool IsSafeDuComPath(string candidate, string[] roots)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)); }
        catch (Exception) { return false; }
        string name = Path.GetFileName(full);
        if (name is not ("DuCom" or "DuCom-Setup")) return false;
        if (string.IsNullOrEmpty(name) || full.Length <= name.Length + 3) return false;
        bool insideRoot = roots.Any(root => full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (!insideRoot) return false;
        // Refuse anything that is, or lives under, a junction: the target may resolve elsewhere.
        string? walk = full;
        while (!string.IsNullOrEmpty(walk))
        {
            if (Directory.Exists(walk) && File.GetAttributes(walk).HasFlag(FileAttributes.ReparsePoint)) return false;
            walk = Path.GetDirectoryName(walk);
        }
        return true;
    }

    private static long DirectorySize(string path)
    {
        long total = 0;
        try
        {
            foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
                total += file.Length;
        }
        catch (Exception) { }
        return total;
    }

    internal static bool TryDelete(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(path, true);
                return !Directory.Exists(path);
            }
            catch (Exception) when (attempt < 2)
            {
                Thread.Sleep(250);
            }
            catch (Exception) { return false; }
        }
        return !Directory.Exists(path);
    }

    internal static async Task<int> InstallAsync(string installDirectory, CancellationToken cancellationToken, Action<int>? progress = null)
    {
        string workDirectory = Path.Combine(Path.GetTempPath(), "DuCom-Setup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);
        string enginePath = Path.Combine(workDirectory, "DuCom-Velopack-Setup.exe");
        int reportedPercent = -1;
        void Report(int percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            if (percent <= reportedPercent) return;
            reportedPercent = percent;
            progress?.Invoke(percent);
        }
        try
        {
            Report(0);
            await using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(EngineResource)
                ?? throw new InvalidOperationException("安装包缺少内部安装引擎。"))
            await using (FileStream destination = new(enginePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                long totalBytes = source.CanSeek ? source.Length : 0;
                byte[] buffer = new byte[2 * 1024 * 1024];
                long copiedBytes = 0;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    copiedBytes += read;
                    if (totalBytes > 0) Report((int)(8L * copiedBytes / totalBytes));
                }
            }

            if (!CanInstallTo(installDirectory)) throw new InvalidOperationException("安装目录已变更，请重新选择位置。");
            Report(8);
            ProcessStartInfo startInfo = new(enginePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workDirectory,
            };
            startInfo.ArgumentList.Add("--silent");
            startInfo.ArgumentList.Add("--installto");
            startInfo.ArgumentList.Add(installDirectory);
            startInfo.ArgumentList.Add("--log");
            startInfo.ArgumentList.Add(Path.Combine(workDirectory, "velopack-install.log"));

            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动内部安装引擎。");
            long expectedBytes = InstallPayloadBytes;
            long observedBytes = 0;
            while (!process.HasExited)
            {
                if (expectedBytes > 0)
                {
                    long bytes = DirectorySize(installDirectory);
                    if (bytes > observedBytes)
                    {
                        observedBytes = bytes;
                        double fraction = Math.Min(1d, observedBytes / (double)expectedBytes);
                        Report(8 + (int)Math.Round(fraction * 88d));
                    }
                }
                await Task.Delay(50, cancellationToken);
            }
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode == 0) Report(96);
            return process.ExitCode;
        }
        finally
        {
            // The engine can still hold its log for a moment after exit; retry instead of
            // silently leaving a 50 MB copy of the installer behind in %TEMP%.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Directory.Delete(workDirectory, true);
                    break;
                }
                catch (Exception) when (attempt < 3)
                {
                    // Finish bounded cleanup even when installation was cancelled.
                    await Task.Delay(250, CancellationToken.None);
                }
                catch (Exception) { }
            }
        }
    }
}

/// <summary>
/// Two-step installer (destination, licence) whose window turns into a progress view on confirm,
/// plus a one-step uninstaller with the same chrome. Layout follows mainstream installers: a
/// branded banner with the oversized pixel wordmark, a plain white body, and a footer with
/// standard-sized buttons. The window is borderless, so no light system frame shows through.
/// </summary>
internal sealed class SetupForm : Form
{
    private enum Page { Destination, License, Progress, Complete, Failure }

    private static readonly Color Banner = Color.FromArgb(23, 40, 62);
    private static readonly Color BannerText = Color.FromArgb(238, 244, 251);
    private static readonly Color BannerMuted = Color.FromArgb(163, 184, 205);
    private static readonly Color BannerAccent = Color.FromArgb(130, 191, 245);
    private static readonly Color Rule = Color.FromArgb(46, 110, 165);
    private static readonly Color Surface = Color.White;
    private static readonly Color Band = Color.FromArgb(246, 248, 251);
    private static readonly Color Ink = Color.FromArgb(24, 34, 48);
    private static readonly Color Muted = Color.FromArgb(88, 103, 122);
    private static readonly Color Accent = Color.FromArgb(15, 100, 172);
    private static readonly Color AccentHover = Color.FromArgb(12, 84, 145);
    private static readonly Color Danger = Color.FromArgb(166, 43, 38);
    private static readonly Color Hairline = Color.FromArgb(219, 227, 236);
    private static readonly Color ButtonEdge = Color.FromArgb(193, 205, 218);
    private static readonly Color Disabled = Color.FromArgb(205, 215, 226);

    /// <summary>Thickness in pixels of the plain frame that separates the window from the desktop.</summary>
    private const int FrameMargin = 6;

    private readonly bool _uninstall;
    private readonly string? _installRoot;
    private readonly TableLayoutPanel _root;
    private readonly TableLayoutPanel _header;
    private readonly Control _banner;
    private bool _syncing;
    private readonly Label _title = new();
    private readonly Label _lead = new();
    private readonly Panel _content = new();
    private readonly Button _next = new();
    private readonly Button _back = new();
    private readonly Button _cancel = new();
    private readonly Label _hint = new();
    private readonly TextBox _path = new();
    private readonly CheckBox _accept = new();
    private readonly CheckBox _launch = new();
    private readonly ProgressBar _bar = new();
    private readonly Label _status = new();
    private readonly CheckBox _wipeData = new();
    private int _installPercent;
    private string? _installNotice;
    private string? _dataNotice;
    private string _failure = "";
    private bool _testMode;
    private bool _consent;
    private bool _restoringConsent;
    private Page _page;

    public int ExitCode { get; private set; }

    public SetupForm(bool uninstall, string? installRoot)
    {
        _uninstall = uninstall;
        _installRoot = installRoot;
        Text = uninstall ? "DuCom 卸载" : "DuCom 安装";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(720, 508);
        Font = new Font("Microsoft YaHei UI", 9F);
        ForeColor = Ink;
        BackColor = Surface;
        DoubleBuffered = true;

        TableLayoutPanel root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty,
            Padding = new Padding(FrameMargin), BackColor = Surface };
        root.Paint += PaintFrame;
        _root = root;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 3));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(BuildTitleBar(), 0, 0);
        _banner = BuildBanner();
        root.Controls.Add(_banner, 0, 1);
        root.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = Rule, Margin = Padding.Empty }, 0, 2);

        TableLayoutPanel body = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, BackColor = Surface };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(body, 0, 3);

        TableLayoutPanel header = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
            Padding = new Padding(34, 22, 34, 2), Margin = Padding.Empty, BackColor = Surface };
        _header = header;
        _title.AutoSize = true;
        _title.ForeColor = Ink;
        _title.Font = new Font(Font.FontFamily, 16F, FontStyle.Bold);
        _title.Margin = new Padding(0, 0, 0, 3);
        _lead.AutoSize = true;
        _lead.ForeColor = Muted;
        _lead.Margin = Padding.Empty;
        header.Controls.AddRange([_title, _lead]);
        header.SizeChanged += (_, _) =>
        {
            int width = Math.Max(1, header.ClientSize.Width - header.Padding.Horizontal);
            _title.MaximumSize = _lead.MaximumSize = new Size(width, 0);
        };
        body.Controls.Add(header, 0, 0);

        _content.Dock = DockStyle.Fill;
        _content.Margin = Padding.Empty;
        _content.Padding = new Padding(ScaleLogical(34), ScaleLogical(16), ScaleLogical(34), ScaleLogical(10));
        _content.BackColor = Surface;
        _content.ForeColor = Ink;
        body.Controls.Add(_content, 0, 1);

        TableLayoutPanel footer = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1,
            Margin = Padding.Empty, BackColor = Band };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, ScaleLogical(1)));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = Hairline, Margin = Padding.Empty }, 0, 0);
        TableLayoutPanel footerRow = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2,
            Padding = new Padding(ScaleLogical(32), ScaleLogical(14), ScaleLogical(24), ScaleLogical(16)), Margin = Padding.Empty };
        footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _hint.AutoSize = false;
        _hint.AutoEllipsis = true;
        _hint.Dock = DockStyle.Fill;
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        _hint.ForeColor = Muted;
        _hint.Margin = Padding.Empty;
        footerRow.Controls.Add(_hint, 0, 0);
        FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        _next.Text = "下一步";
        _cancel.Text = "取消";
        _back.Text = "上一步";
        foreach (Button button in new Button[] { _next, _cancel, _back }) StyleButton(button);
        _cancel.Size = _back.Size = new Size(ScaleLogical(80), ScaleLogical(30));
        _next.Size = new Size(ScaleLogical(92), ScaleLogical(30));
        _next.Click += async (_, _) => await AdvanceAsync();
        _cancel.Click += (_, _) => Close();
        _back.Click += (_, _) => ShowPage(Page.License);
        actions.Controls.AddRange([_next, _cancel, _back]);
        footerRow.Controls.Add(actions, 1, 0);
        footer.Controls.Add(footerRow, 0, 1);
        body.Controls.Add(footer, 0, 2);

        _accept.ForeColor = Ink;
        _accept.BackColor = Surface;
        _accept.CheckedChanged += (_, _) =>
        {
            if (!_restoringConsent) _consent = _accept.Checked;
            RefreshChrome();
        };
        _launch.Text = "启动 DuCom";
        _launch.Checked = true;
        _launch.ForeColor = Ink;
        _launch.BackColor = Surface;
        _launch.AutoSize = true;
        if (!uninstall) _path.Text = Program.DefaultInstallDirectory;
        _cancel.DialogResult = DialogResult.Cancel;
        CancelButton = _cancel;
        AcceptButton = _next;
        Controls.Add(root);
        FormClosing += OnFormClosing;
        ShowPage(uninstall ? Page.Destination : Page.License);
    }

    private Panel BuildTitleBar()
    {
        Panel bar = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(16, 30, 47), Margin = Padding.Empty };
        Label caption = new()
        {
            Text = Text, Dock = DockStyle.Fill, ForeColor = BannerMuted, BackColor = bar.BackColor,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0),
        };
        Button close = CaptionButton("✕");
        Button minimize = CaptionButton("—");
        close.FlatAppearance.MouseOverBackColor = Danger;
        close.Click += (_, _) => Close();
        minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        bar.Controls.AddRange([caption, close, minimize]);
        void Drag(object? _, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0x00A1, 2, 0);
        }
        caption.MouseDown += Drag;
        bar.MouseDown += Drag;
        return bar;
    }

    private Button CaptionButton(string glyph)
    {
        Button button = new()
        {
            Text = glyph, Dock = DockStyle.Right, Width = ScaleLogical(40), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(16, 30, 47), ForeColor = BannerMuted, TabStop = false, Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(38, 62, 88);
        button.UseVisualStyleBackColor = false;
        return button;
    }

    private TableLayoutPanel BuildBanner()
    {
        TableLayoutPanel banner = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            BackColor = Banner, Margin = Padding.Empty, Padding = new Padding(ScaleLogical(24), 0, ScaleLogical(28), 0) };
        banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        banner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        banner.Controls.Add(new Wordmark { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Banner }, 0, 0);
        TableLayoutPanel caption = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 2,
            BackColor = Banner, Margin = Padding.Empty };
        caption.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        caption.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        caption.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        caption.Controls.Add(new Label
        {
            Text = _uninstall ? "卸载程序" : "安装程序", AutoSize = true, ForeColor = BannerText,
            BackColor = Banner, Font = new Font(Font.FontFamily, 11F, FontStyle.Bold),
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0, 0, 0, 2),
        }, 0, 0);
        caption.Controls.Add(new Label
        {
            Text = $"版本 {Program.Version}", AutoSize = true, ForeColor = BannerMuted, BackColor = Banner,
            Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = Padding.Empty,
        }, 0, 1);
        banner.Controls.Add(caption, 1, 0);
        return banner;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitWindow(Screen.FromHandle(Handle).WorkingArea, center: true);
        SyncChrome();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SyncChrome();
    }

    /// <summary>
    /// Row heights are fixed pixel values that WinForms never auto-scales, so they are recomputed
    /// from the real client height (design reference 720x508). Without this the banner stays at
    /// its 96 px design height inside a 1.5x-scaled window and looks like a thin stripe.
    /// </summary>
    /// <summary>
    /// The system drop shadow (CS_DROPSHADOW) separates the borderless window from the desktop,
    /// and this hairline keeps the outermost pixel readable on both the dark banner and the
    /// white body. Both are applied to the installer and the uninstaller.
    /// </summary>
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return parameters;
        }
    }

    private void PaintFrame(object? sender, PaintEventArgs e)
    {
        Control surface = (Control)sender!;
        int width = surface.ClientSize.Width, height = surface.ClientSize.Height;
        int margin = Math.Min(_root.Padding.All, Math.Min(width, height) / 8);
        if (margin < 2) return;
        Graphics g = e.Graphics;
        // The ring copies whatever pane sits beside it, found by hit-testing the real control
        // tree. Row-based guessing broke as soon as the footer moved inside the body panel.
        List<(int Start, int End, Color Fill)> segments = [];
        for (int y = 0; y < height; y++)
        {
            Color fill = PaneColourAt(margin + 4, y);
            if (segments.Count > 0 && segments[^1].Fill == fill) segments[^1] = (segments[^1].Start, y + 1, fill);
            else segments.Add((y, y + 1, fill));
        }
        using SolidBrush brush = new(Surface);
        foreach ((int start, int end, Color fill) in segments)
        {
            brush.Color = fill;
            g.FillRectangle(brush, 0, start, width, end - start);
        }
        using Pen outline = new(Color.FromArgb(150, 164, 180));
        g.DrawRectangle(outline, 0, 0, width - 1, height - 1);
    }

    /// <summary>Deepest visible control colour under a point expressed in root coordinates.</summary>
    private Color PaneColourAt(int x, int y)
    {
        Control current = _root;
        int localX = x, localY = y;
        while (true)
        {
            Control? next = null;
            Point origin = Point.Empty;
            foreach (Control child in current.Controls)
            {
                if (!child.Visible) continue;
                origin = current.PointToClient(child.PointToScreen(Point.Empty));
                if (new Rectangle(origin, child.Size).Contains(localX, localY))
                {
                    next = child;
                    break;
                }
            }
            if (next is null) break;
            current = next;
            localX -= origin.X;
            localY -= origin.Y;
        }
        Color colour = current.BackColor;
        return colour.A == 255 ? colour : Surface;
    }

    private static void Fade(Graphics g, Rectangle area, Color from, Color to, float angle)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        using System.Drawing.Drawing2D.LinearGradientBrush brush = new(area, from, to, angle);
        g.FillRectangle(brush, area);
    }

    /// <summary>
    /// Light pages (destination, progress, complete) hold one short block; centring it keeps the
    /// window from looking like a mostly empty sheet of paper.
    /// </summary>
    private static TableLayoutPanel Centered(Control content)
    {
        TableLayoutPanel wrapper = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Surface };
        wrapper.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        wrapper.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        wrapper.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wrapper.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        content.Dock = DockStyle.Top;
        wrapper.Controls.Add(content, 0, 1);
        return wrapper;
    }

    private void SyncChrome()
    {
        if (_syncing || !IsHandleCreated || ClientSize.Height <= 0) return;
        _syncing = true;
        try
        {
            double factor = ClientSize.Height / 508d;
            int S(int value) => Math.Max(1, (int)Math.Round(value * factor));
            if (_root.RowStyles[0].Height != S(30)) _root.RowStyles[0].Height = S(30);
            if (_root.RowStyles[1].Height != S(96)) _root.RowStyles[1].Height = S(96);
            _root.RowStyles[2].Height = Math.Max(2, S(3));
            var frame = new Padding(Math.Max(4, S(FrameMargin)));
            if (_root.Padding != frame)
            {
                _root.Padding = frame;
                _root.Invalidate();
            }
            var header = new Padding(S(34), S(22), S(34), S(2));
            if (_header.Padding != header) _header.Padding = header;
            var content = new Padding(S(34), S(16), S(34), S(10));
            if (_content.Padding != content) _content.Padding = content;
            var primary = new Size(S(92), S(30));
            if (_next.Size != primary) _next.Size = primary;
            var secondary = new Size(S(80), S(30));
            if (_cancel.Size != secondary) _cancel.Size = secondary;
            if (_back.Size != secondary) _back.Size = secondary;
        }
        finally
        {
            _syncing = false;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated) BeginInvoke(() => FitWindow(Screen.FromHandle(Handle).WorkingArea, center: false));
    }

    private void FitWindow(Rectangle work, bool center)
    {
        int margin = Math.Min(ScaleLogical(16), Math.Min(work.Width, work.Height) / 18);
        int width = Math.Min(ScaleLogical(720), work.Width - margin * 2);
        int height = Math.Min(ScaleLogical(508), work.Height - margin * 2);
        Size = new Size(width, height);
        Location = center
            ? new Point(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2)
            : new Point(Math.Clamp(Left, work.Left, work.Right - width), Math.Clamp(Top, work.Top, work.Bottom - height));
    }

    /// <summary>
    /// Sizes follow font metrics and AutoSize panels, so high-DPI screens scale the banner and
    /// footer without any hard-coded pixel heights (RowStyle values are never auto-scaled).
    /// </summary>
    private int ScaleLogical(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    private static void StyleButton(Button button)
    {
        button.AutoSize = false;
        button.Size = new Size(84, 32);
        button.Margin = new Padding(8, 0, 0, 0);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = ButtonEdge;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 239, 246);
        button.BackColor = Surface;
        button.ForeColor = Ink;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
    }

    // ------------------------------------------------------------------ pages

    private void ShowPage(Page page)
    {
        _page = page;
        // Detach only: disposing a page panel would dispose the shared path box, checkbox
        // and progress bar that the next page re-parents.
        _content.Controls.Clear();
        switch (page)
        {
            case Page.Destination:
                _title.Text = _uninstall ? "卸载 DuCom" : "安装位置";
                _lead.Text = _uninstall ? "确认后移除程序与卸载记录。" : "确认安装目录，然后开始安装。";
                _content.Controls.Add(Centered(_uninstall ? BuildUninstallNotice() : BuildDestinationEditor()));
                break;
            case Page.License:
                _title.Text = "许可协议";
                _lead.Text = "同意后即可继续。";
                _content.Controls.Add(BuildLicense());
                break;
            case Page.Progress:
                _title.Text = _uninstall ? "正在卸载" : "正在安装";
                _lead.Text = "请稍候，不要关闭窗口。";
                _content.Controls.Add(Centered(BuildProgress()));
                break;
            case Page.Complete:
                _title.Text = _uninstall ? "卸载完成" : "安装完成";
                _lead.Text = _uninstall ? "DuCom 已移除。" : "DuCom 已就绪。";
                _content.Controls.Add(Centered(BuildComplete()));
                break;
            case Page.Failure:
                _title.Text = _uninstall ? "卸载未完成" : "安装未完成";
                _lead.Text = "请关闭正在运行的 DuCom 后重试。";
                _content.Controls.Add(Centered(BuildFailure()));
                break;
        }
        RefreshChrome();
    }

    private void RefreshChrome()
    {
        bool busy = _page == Page.Progress;
        bool done = _page == Page.Complete;
        _back.Visible = !_uninstall && _page is Page.Destination or Page.Failure;
        _back.Enabled = _back.Visible;
        _cancel.Visible = !done;
        _cancel.Enabled = !busy;
        _next.Visible = !busy;
        bool needsConsent = !_uninstall && _page == Page.License && !_consent;
        _next.Enabled = !needsConsent;
        _next.Text = _page switch
        {
            Page.Destination => _uninstall ? "卸载" : "安装",
            Page.License => "下一步",
            Page.Complete => "完成",
            Page.Failure => "返回",
            _ => "下一步",
        };
        bool destructive = _uninstall && _page == Page.Destination || _page == Page.Failure;
        if (_next.Enabled)
        {
            _next.BackColor = destructive ? Danger : Accent;
            _next.ForeColor = Color.White;
            _next.FlatAppearance.BorderSize = 0;
            _next.FlatAppearance.MouseOverBackColor = destructive ? Color.FromArgb(136, 33, 29) : AccentHover;
        }
        else
        {
            // A grey filled block reads as a broken button; keep the shape and fade the label.
            _next.BackColor = Color.FromArgb(233, 238, 244);
            _next.ForeColor = Color.FromArgb(138, 151, 166);
            _next.FlatAppearance.BorderSize = 1;
            _next.FlatAppearance.BorderColor = Color.FromArgb(206, 216, 226);
            _next.FlatAppearance.MouseOverBackColor = Color.FromArgb(233, 238, 244);
        }
        _next.FlatAppearance.MouseDownBackColor = _next.FlatAppearance.MouseOverBackColor;
        _hint.Text = needsConsent ? "勾选同意许可协议后即可继续。"
            : _page == Page.License ? "第 1 步，共 2 步"
            : _page == Page.Destination ? (_uninstall ? "此操作不可撤销。" : "第 2 步，共 2 步")
            : _page == Page.Complete && !_uninstall ? "可在 Windows 设置中卸载 DuCom。"
            : string.Empty;
        _next.Invalidate();
    }

    private TableLayoutPanel BuildDestinationEditor()
    {
        TableLayoutPanel form = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Surface };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // The page title already says "安装位置"; repeating it here just adds noise.
        _path.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _path.Margin = new Padding(0, 0, 0, 0);
        _path.BackColor = Surface;
        _path.ForeColor = Ink;
        _path.BorderStyle = BorderStyle.FixedSingle;
        _path.Font = new Font("Consolas", 9.5F);
        _path.Height = ScaleLogical(26);
        _path.AccessibleName = "安装位置";
        Button browse = new() { Text = "浏览…", AccessibleName = "浏览安装位置" };
        StyleButton(browse);
        browse.Size = new Size(ScaleLogical(76), ScaleLogical(26));
        browse.Margin = new Padding(ScaleLogical(8), 0, 0, 0);
        browse.Click += (_, _) => BrowseLocation();
        form.Controls.Add(_path, 0, 0);
        form.Controls.Add(browse, 1, 0);
        return form;
    }

    private TableLayoutPanel BuildUninstallNotice()
    {
        TableLayoutPanel form = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Surface };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        form.Controls.Add(new Label { Text = "安装位置", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 0, 0, 5) });
        form.Controls.Add(new Label
        {
            Text = _installRoot ?? "未找到安装目录", AutoSize = true, ForeColor = Ink,
            Font = new Font("Consolas", 9.5F), Margin = new Padding(0, 0, 0, 12),
        });
        _wipeData.Text = "同时删除用户数据与插件缓存（不可恢复）";
        _wipeData.AutoSize = true;
        _wipeData.ForeColor = Ink;
        _wipeData.BackColor = Surface;
        _wipeData.Checked = true;
        _wipeData.Margin = new Padding(0, 0, 0, 0);
        form.Controls.Add(_wipeData);
        return form;
    }

    private TableLayoutPanel BuildLicense()
    {
        TableLayoutPanel area = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        area.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RichTextBox text = new()
        {
            Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Surface, ForeColor = Ink, Text = ReadAgreement(), AccessibleName = "许可协议文本",
            Font = new Font("Microsoft YaHei UI", 9F), Margin = Padding.Empty,
        };
        text.SelectAll();
        text.SelectionColor = Ink;
        text.Select(0, 0);
        _accept.Text = "我已阅读并同意许可协议";
        _accept.AutoSize = true;
        _accept.Margin = new Padding(0, ScaleLogical(10), 0, 0);
        // The checkbox is re-parented on every visit; the field of record is _consent.
        _restoringConsent = true;
        _accept.Checked = _consent;
        _restoringConsent = false;
        area.Controls.Add(text, 0, 0);
        area.Controls.Add(_accept, 0, 1);
        return area;
    }

    private TableLayoutPanel BuildProgress()
    {
        TableLayoutPanel area = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Surface };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _bar.Style = _uninstall ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _bar.MarqueeAnimationSpeed = _uninstall ? 26 : 0;
        _bar.Minimum = 0;
        _bar.Maximum = 100;
        _bar.Value = _uninstall ? 0 : Math.Clamp(_installPercent, 0, 100);
        _bar.Height = ScaleLogical(8);
        _bar.Dock = DockStyle.Top;
        _bar.Margin = new Padding(0, ScaleLogical(12), 0, ScaleLogical(10));
        _bar.AccessibleName = "进度";
        _status.Text = _uninstall ? "正在移除程序文件…" : $"正在写入程序文件… {_installPercent}%";
        _status.AutoSize = true;
        _status.ForeColor = Muted;
        _status.Margin = Padding.Empty;
        area.Controls.Add(_bar);
        area.Controls.Add(_status);
        return area;
    }

    private TableLayoutPanel BuildComplete()
    {
        TableLayoutPanel area = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Surface };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (_uninstall)
        {
            area.Controls.Add(new Label { Text = "程序与卸载记录已移除。", AutoSize = true, ForeColor = Ink, Margin = Padding.Empty });
            if (_dataNotice is not null)
                area.Controls.Add(new Label { Text = _dataNotice, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 6, 0, 0) });
            return area;
        }
        area.Controls.Add(new Label
        {
            Text = _path.Text, AutoSize = true, ForeColor = Ink, Font = new Font("Consolas", 9.5F),
            Margin = new Padding(0, 0, 0, 6),
        });
        if (_installNotice is not null)
            area.Controls.Add(new Label { Text = _installNotice, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 0, 0, 6) });
        _launch.Margin = new Padding(0, ScaleLogical(8), 0, 0);
        area.Controls.Add(_launch);
        return area;
    }

    private TableLayoutPanel BuildFailure()
    {
        TableLayoutPanel area = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Surface };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        area.Controls.Add(new Label { Text = _failure, AutoSize = true, ForeColor = Danger, Margin = Padding.Empty });
        return area;
    }

    // -------------------------------------------------------------- behaviour

    private async Task AdvanceAsync()
    {
        if (_uninstall)
        {
            switch (_page)
            {
                case Page.Destination:
                    ShowPage(Page.Progress);
                    try
                    {
                        await Program.RemoveAsync(_installRoot!);
                        ExitCode = 0;
                        if (_wipeData.Checked) CleanUserData();
                        ShowPage(Page.Complete);
                    }
                    catch (Exception exception)
                    {
                        ExitCode = 1;
                        _failure = exception.Message;
                        ShowPage(Page.Failure);
                    }
                    return;
                case Page.Failure:
                    ShowPage(Page.Destination);
                    return;
                case Page.Complete:
                    Close();
                    return;
            }
            return;
        }

        switch (_page)
        {
            case Page.License:
                if (!_consent) return;
                ShowPage(Page.Destination);
                FocusPath();
                return;
            case Page.Destination:
                if (!ValidateInstallPath()) return;
                if (!_consent)
                {
                    ShowPage(Page.License);
                    _accept.Focus();
                    return;
                }
                if (_testMode) return;
                _installPercent = 0;
                ShowPage(Page.Progress);
                await InstallAsync();
                return;
            case Page.Failure:
                ShowPage(Page.Destination);
                return;
            case Page.Complete:
                if (_launch.Checked) LaunchInstalledApplication();
                ExitCode = 0;
                Close();
                return;
        }
    }

    private void FocusPath()
    {
        _path.Focus();
        // Focusing a text box selects everything, which looks like an accidental highlight.
        _path.SelectionStart = _path.TextLength;
        _path.SelectionLength = 0;
    }

    private void CleanUserData()
    {
        (List<string> removed, List<string> failed, long bytes) = Program.RemoveUserData();
        string size = bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024d:0.#} MB" : $"{bytes / 1024d:0.#} KB";
        _dataNotice = removed.Count == 0
            ? "没有找到需要清理的用户数据。"
            : $"已清理 {removed.Count} 处用户数据，释放 {size}。";
        if (failed.Count > 0)
            _dataNotice += $" 另有 {failed.Count} 处被占用或不受信任，未删除。";
    }

    private bool ValidateInstallPath()
    {
        string candidate = _path.Text.Trim();
        if (candidate.Length == 0 || !Path.IsPathFullyQualified(candidate))
        {
            Warn("请输入完整的安装路径。");
            return false;
        }
        try
        {
            _path.Text = Path.GetFullPath(candidate);
            if (Program.CanInstallTo(_path.Text)) return true;
            Warn("请选择空文件夹，或已有的 DuCom 安装目录。");
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Warn("无法访问安装位置。\r\n" + exception.Message);
        }
        _path.Focus();
        _path.SelectionStart = _path.TextLength;
        _path.SelectionLength = 0;
        return false;
    }

    private void Warn(string message)
    {
        if (_testMode)
        {
            _failure = message;
            return;
        }
        MessageBox.Show(this, message, "安装位置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ReportInstallProgress(int percent)
    {
        if (_uninstall || _page != Page.Progress) return;
        _installPercent = Math.Clamp(percent, 0, 100);
        _bar.Value = _installPercent;
        _status.Text = $"正在写入程序文件… {_installPercent}%";
    }

    private async Task InstallAsync()
    {
        try
        {
            int exitCode = await Program.InstallAsync(_path.Text, CancellationToken.None, ReportInstallProgress);
            if (exitCode != 0 || !File.Exists(Path.Combine(_path.Text, "current", "DuCom.exe")))
                throw new InvalidOperationException($"安装引擎未确认完成（退出代码 {exitCode}）。");
            try
            {
                if (!Program.RegisterUninstallWizard(_path.Text))
                    _installNotice = "卸载入口未更新，Windows 将使用原卸载界面。";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _installNotice = "卸载入口未更新，Windows 将使用原卸载界面。";
            }
            ReportInstallProgress(100);
            ShowPage(Page.Complete);
        }
        catch (Exception exception)
        {
            ExitCode = 1;
            _failure = exception.Message;
            ShowPage(Page.Failure);
        }
    }

    private void LaunchInstalledApplication()
    {
        string executable = Path.Combine(_path.Text, "current", "DuCom.exe");
        if (!File.Exists(executable)) executable = Path.Combine(_path.Text, "DuCom.exe");
        if (File.Exists(executable)) Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
    }

    private void BrowseLocation()
    {
        using FolderBrowserDialog dialog = new() { Description = "选择 DuCom 安装目录", SelectedPath = _path.Text, UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) _path.Text = dialog.SelectedPath;
    }

    private static string ReadAgreement()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DuCom.SetupWizard.InstallerAgreement.txt")
            ?? throw new InvalidOperationException("安装包缺少许可协议。");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_page == Page.Progress)
        {
            e.Cancel = true;
            return;
        }
        if (_page != Page.Complete && ExitCode == 0) ExitCode = 1;
    }

    // ------------------------------------------------------------- automation

    internal void VerifyFlowAndLayout()
    {
        _testMode = true;
        _path.Text = Path.Combine(Path.GetTempPath(), "DuCom-FlowTest");
        Show();
        Application.DoEvents();
        if (FormBorderStyle != FormBorderStyle.None || ClientSize != Size)
            throw new InvalidOperationException("Native frame still surrounds the wizard.");
        Rectangle work = Screen.FromHandle(Handle).WorkingArea;
        Rectangle small = new(work.Location, new Size(Math.Min(620, work.Width), Math.Min(420, work.Height)));
        FitWindow(small, center: true);
        Application.DoEvents();
        if (!small.Contains(Bounds)) throw new InvalidOperationException("Window does not fit a small work area.");

        if (_page != Page.License || _next.Text != "下一步" || _next.Enabled)
            throw new InvalidOperationException("The first page must be the licence and block 下一步 until accepted.");
        _accept.Checked = true;
        if (!_next.Enabled) throw new InvalidOperationException("Accepting the licence did not enable 下一步.");
        _next.PerformClick();
        if (_page != Page.Destination || !_path.Visible || _path.ReadOnly || !_back.Visible || _next.Text != "安装")
            throw new InvalidOperationException("The second page must edit the destination and offer 安装.");
        const string Edited = @"C:\Apps\DuCom";
        _path.Text = Edited;
        _back.PerformClick();
        if (_page != Page.License || !_accept.Checked || !_next.Enabled)
            throw new InvalidOperationException("Returning to the licence lost consent.");
        _accept.Checked = false;
        if (_next.Enabled) throw new InvalidOperationException("Revoking consent kept 下一步 enabled.");
        _accept.Checked = true;
        _next.PerformClick();
        if (_page != Page.Destination || _path.Text != Edited || !_next.Enabled)
            throw new InvalidOperationException("Destination edits or consent were not preserved.");
        _next.PerformClick();
        if (_page != Page.Destination) throw new InvalidOperationException("Test mode must not start the installer.");

        CheckContrast(_title.ForeColor, Surface);
        CheckContrast(_lead.ForeColor, Surface);
        CheckContrast(_hint.ForeColor, Band);
        CheckContrast(_path.ForeColor, _path.BackColor);
        CheckContrast(Color.White, Accent);
        CheckContrast(Color.White, Danger);
        CheckContrast(BannerText, Banner);
        CheckContrast(BannerMuted, Banner);
        AuditRender();
        Close();
        using SetupForm remove = new(true, @"C:\Apps\DuCom");
        remove._testMode = true;
        remove.Show();
        Application.DoEvents();
        if (remove._page != Page.Destination || remove._next.Text != "卸载")
            throw new InvalidOperationException("Uninstall landing page is wrong.");
        if (!ReferenceEquals(remove.CancelButton, remove._cancel))
            throw new InvalidOperationException("Uninstall must default focus to cancel.");
        if (!remove._wipeData.Checked)
            throw new InvalidOperationException("User-data cleanup must be offered, ticked by default.");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] roots = [local, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetTempPath()];
        foreach (string unsafePath in new[] { @"C:\", @"C:\Windows", local, @"C:\Windows\DuCom", Path.Combine(local, "OtherApp") })
            if (Program.IsSafeDuComPath(unsafePath, roots))
                throw new InvalidOperationException($"Cleanup would accept a forbidden path: {unsafePath}");
        if (!Program.IsSafeDuComPath(Path.Combine(local, "DuCom"), roots))
            throw new InvalidOperationException("Cleanup rejected the product data folder.");
        remove.Close();
    }

    private void AuditRender()
    {
        using Bitmap bitmap = new(ClientSize.Width, ClientSize.Height);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, ClientSize));
        static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255d;
        // Probe the real control rectangles instead of guessing bands from the window size.
        Rectangle banner = RectangleToClient(_banner.RectangleToScreen(_banner.ClientRectangle));
        Rectangle body = RectangleToClient(_content.RectangleToScreen(_content.ClientRectangle));
        int bannerTop = Math.Max(0, banner.Top + 2), bannerBottom = Math.Max(bannerTop + 1, banner.Bottom - 2);
        double bannerLuma = 0, bodyLuma = 0;
        int bannerSamples = 0, bodySamples = 0, red = 0, lightInBanner = 0, bodyWhite = 0;
        for (int x = 1; x < bitmap.Width - 1; x += 3)
            for (int y = 1; y < bitmap.Height - 1; y += 3)
            {
                Color sample = bitmap.GetPixel(x, y);
                if (sample.R > 200 && sample.G < 60 && sample.B < 60) red++;
                if (y >= bannerTop && y < bannerBottom)
                {
                    bannerLuma += Luma(sample);
                    bannerSamples++;
                    if (sample.R > 170 && sample.G > 190 && sample.B > 200) lightInBanner++;
                }
                else if (y >= body.Top && y < body.Bottom)
                {
                    bodyLuma += Luma(sample);
                    bodySamples++;
                    if (Luma(sample) > 0.93) bodyWhite++;
                }
            }
        bannerLuma /= Math.Max(1, bannerSamples);
        bodyLuma /= Math.Max(1, bodySamples);
        if (bannerLuma > 0.32)
        {
            bitmap.Save(Path.Combine(Path.GetTempPath(), "ducom-audit.png"), ImageFormat.Png);
            throw new InvalidOperationException($"Banner is too light (luma {bannerLuma:0.00}; bitmap {bitmap.Width}x{bitmap.Height}; band {bannerTop}-{bannerBottom}; client {ClientSize.Width}x{ClientSize.Height}).");
        }
        if (lightInBanner < bannerSamples / 200)
            throw new InvalidOperationException("Wordmark is missing from the banner.");
        if (bodySamples > 0 && bodyWhite / (double)bodySamples < 0.55)
        {
            bitmap.Save(Path.Combine(Path.GetTempPath(), "ducom-audit.png"), ImageFormat.Png);
            throw new InvalidOperationException($"Work area is not predominantly white (luma {bodyLuma:0.00}; bitmap {bitmap.Width}x{bitmap.Height}; banner {bannerTop}-{bannerBottom}; body {body.Top}-{body.Bottom}).");
        }
        if (red > 20) throw new InvalidOperationException("Rendering error placeholder (red X) is visible.");

        // The hairline ring must differ from the pane inside it, otherwise the frame melts into
        // the desktop exactly as before.
        int differences = 0;
        int inset = Math.Max(3, _root.Padding.All + 3);
        foreach (int y in new[] { bitmap.Height / 3, bitmap.Height / 2, bitmap.Height * 4 / 5 })
        {
            Color edge = bitmap.GetPixel(0, y), inner = bitmap.GetPixel(inset, y);
            if (Math.Abs(edge.R - inner.R) + Math.Abs(edge.G - inner.G) + Math.Abs(edge.B - inner.B) > 40) differences++;
        }
        if (differences < 2) throw new InvalidOperationException("Window frame hairline is missing.");
    }

    private static void CheckContrast(Color text, Color background)
    {
        static double Channel(byte value)
        {
            double s = value / 255d;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        double a = Luminance(text), b = Luminance(background);
        if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) < 4.5)
            throw new InvalidOperationException($"Low contrast text: {text} on {background}.");
    }

    internal void CapturePreview(string name, string folder)
    {
        _path.Text = @"C:\Users\你\AppData\Local\Programs\DuCom";
        _failure = "安装引擎返回错误代码 5：目标目录被占用。";
        if (!_uninstall && name == "progress") _installPercent = 62;
        ShowPage(name switch
        {
            "location" or "destination" => Page.Destination,
            "progress" or "remove-progress" => Page.Progress,
            "complete" or "remove-complete" => Page.Complete,
            "failure" => Page.Failure,
            _ => _uninstall ? Page.Destination : Page.License,
        });
        if (name == "license-accepted") _accept.Checked = true;
        Show();
        Application.DoEvents();
        if (name is "compact" or "compact-license")
        {
            Rectangle work = Screen.FromHandle(Handle).WorkingArea;
            FitWindow(new Rectangle(work.Location, new Size(Math.Min(620, work.Width), Math.Min(420, work.Height))), center: true);
            Application.DoEvents();
        }
        using Bitmap bitmap = new(ClientSize.Width, ClientSize.Height);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, ClientSize));
        string suffix = name is "compact" or "compact-license" ? "compact" : _page.ToString();
        bitmap.Save(Path.Combine(folder, $"DuCom-{suffix}-{(_uninstall ? "remove" : "setup")}.png"), ImageFormat.Png);
        if (_page == Page.Progress) ShowPage(Page.Destination);
        Close();
    }

    // ----------------------------------------------------------------- custom

    /// <summary>Oversized pixel wordmark, drawn with integer rectangles so it stays crisp.</summary>
    private sealed class Wordmark : Control
    {
        private static readonly string[][] Glyphs =
        [
            ["11110", "10001", "10001", "10001", "10001", "10001", "11110"],
            ["10001", "10001", "10001", "10001", "10001", "10001", "01110"],
            ["01110", "10001", "10000", "10000", "10000", "10001", "01110"],
            ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
            ["10001", "11011", "10101", "10101", "10001", "10001", "10001"],
        ];

        internal Wordmark()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Banner;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Banner);
            const int cell = 4, gap = 3, letterWidth = 5 * cell;
            int logicalWidth = Glyphs.Length * letterWidth + (Glyphs.Length - 1) * gap;
            double scale = Math.Max(0.5d, Math.Min((Width - 12) / (double)logicalWidth, Height * 0.58d / (7d * cell)));
            int pixel = Math.Max(1, (int)Math.Round(cell * scale));
            int glyphGap = Math.Max(1, (int)Math.Round(gap * scale));
            int glyphWidth = 5 * pixel;
            int total = Glyphs.Length * glyphWidth + (Glyphs.Length - 1) * glyphGap;
            int left = Math.Max(0, (Width - total) / 2);
            int top = Math.Max(0, (Height - 7 * pixel) / 2);
            using SolidBrush white = new(BannerText);
            using SolidBrush accent = new(BannerAccent);
            for (int letter = 0; letter < Glyphs.Length; letter++)
            {
                // A shared brush must never sit inside another using: disposal would kill it
                // after the first letter and every later fill would fail with InvalidParameter.
                SolidBrush brush = letter < 2 ? white : accent;
                int originX = left + letter * (glyphWidth + glyphGap);
                for (int row = 0; row < 7; row++)
                    for (int column = 0; column < 5; column++)
                        if (Glyphs[letter][row][column] == '1')
                            g.FillRectangle(brush, new Rectangle(originX + column * pixel, top + row * pixel, pixel, pixel));
            }
            using SolidBrush cursor = new(BannerAccent);
            g.FillRectangle(cursor, new Rectangle(left + total - glyphWidth + 4 * pixel, top + 7 * pixel + pixel / 2, pixel, pixel));
        }
    }
}
