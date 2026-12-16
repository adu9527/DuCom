using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using DuCom.Services;
using Microsoft.Win32;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    private AbProfile _ab = new("", "", true, true, true, []);
    private static AbTrace NewAbTrace() => new(message => Program.DiagnosticLog?.Information(message), message => Program.DiagnosticLog?.Warning(message));
    internal void InitializeAbToolchain(AbProfile? profile = null)
    {
        if (_abExiting || RunAbCommand.IsRunning || AbCurrent != null) return;
        _ab = (profile ?? AbProfile.Load()) with { AutoStart = true, Quiet = true };
        OnPropertyChanged(nameof(AbRecoveryNeeded));
        RestoreAbProject();
        NotifyAbFlashSetting();
        Program.DiagnosticLog?.Information($"[AB] native=2.0.12 control=observe_normal_flash restored={HasAbProject} flashEnabled={AbFlashEnabled}");
    }
    private AbStation? _lastBuild;
    private string? _abOutput;
    internal AbChoice? AbCurrent { get; private set; }
    internal string[] AbTargets { get; private set; } = [];
    internal AbChoice[] AbRecent => _ab.Recent;
    public bool HasAbProject => AbCurrent != null;
    public string AbSelectFirmwareLabel => GetResourceString(AbEraseOnce ? "Ab.SelectEraseFirmware" : "Ab.SelectFirmware");
    public bool ShowAbStrip => HasAbProject || _abBusy != 0;
    public bool CanToggleAbFlash => !_abExiting && _abBusy==0;
    // Never persist a destructive option or carry it to a different open session.
    private Guid? _eraseGeneration;
    public bool AbEraseOnce
    {
        get => _eraseGeneration.HasValue;
        set
        {
            if (!value) { ClearAbErase(); return; }
            if (!CanToggleAbFlash || !AbFlashEnabled || !HasAbProject) return;
            var tab=Workspace.ActiveSession;
            if (tab is not { IsOpen:true } || tab.WorkspaceSession.RuntimeGeneration is not { } generation)
            {
                AbProgress=StatusMessage=GetResourceString("Ab.Check");
                AbDetail="";
                OnPropertyChanged(nameof(AbEraseOnce)); OnPropertyChanged(nameof(AbSelectFirmwareLabel));
                return;
            }
            _eraseGeneration=generation;
            OnPropertyChanged(nameof(AbEraseOnce)); OnPropertyChanged(nameof(AbSelectFirmwareLabel));
        }
    }
    private void ClearAbErase()
    {
        _eraseGeneration=null;
        OnPropertyChanged(nameof(AbEraseOnce)); OnPropertyChanged(nameof(AbSelectFirmwareLabel));
    }
    public bool AbFlashEnabled
    {
        get => _ab.FlashEnabled;
        set
        {
            if (value==_ab.FlashEnabled) return;
            if (!CanToggleAbFlash) { OnPropertyChanged(nameof(AbFlashEnabled)); return; }
            var next=_ab with { FlashEnabled=value };
            try
            {
                next.Save();
                _ab=next;
                _lastBuild=null; // Re-read the persisted cache with the current profile.
                Program.DiagnosticLog?.Information($"[AB] flash.enabled={value}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Program.DiagnosticLog?.Warning("[AB] flash.settings_failed " + ex.GetType().Name);
                ThemedMessageDialog.ShowInfo(Application.Current.MainWindow,GetResourceString("Ab.ToggleFailed"),GetResourceString("Ab.Tools"));
            }
            NotifyAbFlashSetting();
        }
    }
    private void NotifyAbFlashSetting()
    {
        ClearAbErase();
        OnPropertyChanged(nameof(AbFlashEnabled));
        RunAbCommand.NotifyCanExecuteChanged();
    }
    public bool AbRecoveryNeeded => !string.IsNullOrWhiteSpace(_ab.Downloader) && File.Exists(Path.Combine(Path.GetDirectoryName(_ab.Downloader) ?? "", "Downloader.config.ducom-pending"));
    public string AbProjectPath => AbCurrent?.Path ?? "";
    public string AbLabel => AbCurrent?.Label ?? "";
    public string AbRemark => AbCurrent?.Name ?? "";
    public string AbTargetName => AbCurrent?.Target ?? "";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial string AbDetail { get; set; } = "";

    internal void RestoreAbProject()
    {
        if (_ab.Remember && _ab.Reopen && _ab.Recent.FirstOrDefault() is { } choice && File.Exists(choice.Path)) OpenAbChoice(choice, true);
    }
    [RelayCommand]
    private void AbSetup()
    {
        if (_abExiting || RunAbCommand.IsRunning) return;
        var dialog = new AbToolsWindow(_ab) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;
        _ab = dialog.Profile;
        NotifyAbFlashSetting();
        OnPropertyChanged(nameof(AbRecoveryNeeded));
        _lastBuild = null;
    }
    [RelayCommand]
    private void AbOpen()
    {
        if (_abExiting || RunAbCommand.IsRunning) return;
        if (!File.Exists(_ab.Ide)) AbSetup();
        if (!File.Exists(_ab.Ide)) return;
        var picker = new OpenFileDialog { Title = GetResourceString("Ab.Open"), Filter = "Code::Blocks (*.cbp)|*.cbp", CheckFileExists = true };
        if (picker.ShowDialog(Application.Current.MainWindow) != true) return;
        EditAbRemark(_ab.Recent.FirstOrDefault(c => string.Equals(c.Path, picker.FileName, StringComparison.OrdinalIgnoreCase)) ?? new(picker.FileName, ""));
    }
    [RelayCommand]
    private void AbRename()
    {
        if (AbCurrent is { } choice && !_abExiting && !RunAbCommand.IsRunning) EditAbRemark(choice);
    }
    private void EditAbRemark(AbChoice choice)
    {
        string? remark = ThemedInputDialog.Prompt(Application.Current.MainWindow,GetResourceString("Ab.RemarkHint"),GetResourceString("Ab.Remark"),choice.Name,
            s => string.IsNullOrWhiteSpace(s) || s.Trim().Length > 48 || s.Any(char.IsControl) ? GetResourceString("Ab.RemarkHint") : null);
        if (!string.IsNullOrWhiteSpace(remark)) OpenAbChoice(choice with { Remark = remark.Trim() });
    }
    [RelayCommand]
    private void AbSelect(string name)
    {
        if (AbCurrent is { } c && AbTargets.Contains(name, StringComparer.Ordinal)) OpenAbChoice(c with { Target = name });
    }
    internal void OpenAbChoice(AbChoice choice, bool restoring = false)
    {
        if (_abExiting || RunAbCommand.IsRunning) return;
        try
        {
            var targets = AbProfile.Targets(choice.Path);
            if (choice.Target == "") choice = choice with { Target = targets.Contains("Debug", StringComparer.Ordinal) ? "Debug" : targets[0] };
            if (!targets.Contains(choice.Target, StringComparer.Ordinal)) throw new InvalidDataException("TARGET_CHANGED");
            var next = _ab.WithProject(choice);
            if (!restoring) next.Save();
            _ab = next; AbTargets = targets; AbCurrent = choice;
            AbChanged();
            Program.DiagnosticLog?.Information($"[AB] project.open targets={targets.Length} targetIndex={Array.IndexOf(targets,choice.Target)} restored={restoring}");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Program.DiagnosticLog?.Warning("[AB] project.rejected code=" + AbTrace.Reason(e));
            if (!restoring) ThemedMessageDialog.ShowInfo(Application.Current.MainWindow, GetResourceString("Ab.ProjectScope") + "\n" + AbTrace.Reason(e), GetResourceString("Ab.Tools"));
        }
    }
    [RelayCommand]
    private void AbClose()
    {
        if (_abExiting || RunAbCommand.IsRunning) return;
        AbCurrent = null; AbTargets = []; AbChanged();
        _ab = _ab with { Reopen = false };
        try { _ab.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Program.DiagnosticLog?.Warning("[AB] settings.save.failed"); }
    }
    private void AbChanged()
    {
        ClearAbErase();
        _lastBuild = null; _abOutput = null;
        AbStateIcon = "Idle";
        OnPropertyChanged(nameof(AbRecoveryNeeded));
        AbDetail = AbProgress = GetResourceString(AbRecoveryNeeded ? "Ab.AutoRecover" : "Ab.Ready");
        OnPropertyChanged(nameof(AbPauseHint));
        OnPropertyChanged(nameof(ShowAbStrip)); OnPropertyChanged(nameof(HasAbProject)); OnPropertyChanged(nameof(AbProjectPath)); OnPropertyChanged(nameof(AbLabel));
        OnPropertyChanged(nameof(AbRemark)); OnPropertyChanged(nameof(AbTargetName));
    }
    [RelayCommand]
    private void AbRecover()
    {
        if (_abExiting || RunAbCommand.IsRunning) return;
        var owner = Application.Current.MainWindow;
        string title = GetResourceString("Ab.Recover");
        if (!ThemedMessageDialog.Confirm(owner,GetResourceString("Ab.RecoverAsk"),title)) return;
        var trace = NewAbTrace();
        try
        {
            using var exclusive = new FileStream(Path.Combine(AbProfile.Home,"station.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            AbStation.RecoverConfig(_ab); trace.Mark("config.recovered");
            AbChanged();
            ThemedMessageDialog.ShowInfo(owner,GetResourceString("Ab.Ready"),title);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { trace.Fault(e); ThemedMessageDialog.ShowInfo(owner,AbTrace.Reason(e),title); }
    }
    [RelayCommand]
    private void AbFolder()
    {
        if (_abExiting) return;
        try
        {
            var folder = _abOutput ?? (HasAbProject ? Path.Combine(Path.GetDirectoryName(AbProjectPath)!, "Output", "bin") : null);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { ThemedMessageDialog.ShowInfo(Application.Current.MainWindow, AbTrace.Reason(e), GetResourceString("Ab.Output")); }
    }
}
