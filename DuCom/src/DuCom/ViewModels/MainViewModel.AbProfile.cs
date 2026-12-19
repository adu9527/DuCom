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
        _abSteps = new(true, _ab.FlashEnabled);
        _abSpeed = AbStation.InitialSpeed(_ab.Downloader);
        OnPropertyChanged(nameof(AbSpeedName));
        OnPropertyChanged(nameof(AbRecoveryNeeded));
        RestoreAbProject();
        NotifyAbFlashSetting();
        Program.DiagnosticLog?.Information($"[AB] native=2.3.1 control=observe_normal_flash restored={HasAbProject} flashEnabled={AbFlashEnabled}");
    }
    private AbStation? _lastBuild;
    private string? _abOutput;
    internal AbChoice? AbCurrent { get; private set; }
    internal string[] AbTargets { get; private set; } = [];
    internal AbChoice[] AbRecent => _ab.Recent;
    public bool HasAbProject => AbCurrent != null;
    public string AbSelectFirmwareLabel => GetResourceString(AbEraseOnce ? "Ab.SelectEraseFirmware" : "Ab.SelectFirmware");
    public bool ShowAbStrip => HasAbProject || _abBusy != 0 || _ab.Ide.Length!=0 || _ab.Downloader.Length!=0;
    public bool CanToggleAbFlash => !_abExiting && _abBusy==0;
    // Never persist a destructive option or carry it to a different open session.
    private Guid? _eraseGeneration;
    public bool AbEraseOnce
    {
        get => _eraseGeneration.HasValue;
        set
        {
            if (!value) { ClearAbErase(); RefreshAbPlan(); return; }
            if (!CanArmAbErase) { OnPropertyChanged(nameof(AbEraseOnce)); return; }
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
            RefreshAbPlan();
        }
    }
    private void ClearAbErase()
    {
        _eraseGeneration=null;
        OnPropertyChanged(nameof(AbEraseOnce)); OnPropertyChanged(nameof(AbSelectFirmwareLabel));
        OnPropertyChanged(nameof(AbPlanLabel));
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
                _abSteps=_abSteps.WithFlash(value);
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
        OnPropertyChanged(nameof(ShowAbStrip));
        RefreshAbPlan();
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
        if (_ab.Remember && _ab.Reopen && _ab.Recent.FirstOrDefault() is { } choice) OpenAbChoice(choice, true);
    }
    [RelayCommand]
    private void AbSetup()
    {
        if (!CanToggleAbFlash || RunAbCommand.IsRunning) return;
        CheckRecentProjects();
        var dialog = new AbToolsWindow(_ab) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;
        if (dialog.Profile.FlashEnabled!=_ab.FlashEnabled) _abSteps=_abSteps.WithFlash(dialog.Profile.FlashEnabled);
        if (!string.Equals(_ab.Downloader,dialog.Profile.Downloader,StringComparison.OrdinalIgnoreCase))
        {
            _abSpeed=AbStation.InitialSpeed(dialog.Profile.Downloader);
            OnPropertyChanged(nameof(AbSpeedName));
        }
        _ab = dialog.Profile;
        NotifyAbFlashSetting();
        OnPropertyChanged(nameof(AbRecoveryNeeded));
        _lastBuild = null;
    }
    [RelayCommand]
    private void AbOpen()
    {
        if (!CanToggleAbFlash || RunAbCommand.IsRunning) return;
        if (!File.Exists(_ab.Ide))
        {
            AbSetup();
            return;
        }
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
        if (!CanToggleAbFlash || RunAbCommand.IsRunning) return;
        if (AbProfile.IsMissingProject(choice.Path)) { RemoveMissingProjects([choice]); return; }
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
        if (!CanToggleAbFlash || RunAbCommand.IsRunning) return;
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
        AbDetail = "";
        RefreshAbPlan();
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
    private async Task AbManualDownloaderAsync()
    {
        if (!CanToggleAbFlash || !AbFlashEnabled || RunAbCommand.IsRunning) return;
        var owner=Application.Current.MainWindow;
        var title=GetResourceString("Ab.ManualOpen");
        if (!File.Exists(_ab.Downloader)) {AbSetup();return;}
        var file=PickAbFirmware(picker=>picker.ShowDialog(owner),title,GetResourceString("Ab.FirmwareFilter"));
        if (file==null || !ThemedMessageDialog.Confirm(owner,GetResourceString("Ab.ManualConfirm")+"\n"+file,title)) return;
        if (!CanToggleAbFlash || !AbFlashEnabled || Interlocked.Exchange(ref _abBusy,1)!=0) return;
        OnPropertyChanged(nameof(CanToggleAbFlash));
        OnPropertyChanged(nameof(CanArmAbErase));
        RunAbCommand.NotifyCanExecuteChanged();
        ClearAbErase();
        var trace=NewAbTrace();
        var tools=_ab;
        try
        {
            Directory.CreateDirectory(AbProfile.Home);
            using var exclusive=new FileStream(Path.Combine(AbProfile.Home,"station.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            trace.Mark("manual.prepare",$"downloaderVersion={AbProfile.ToolVersion(tools.Downloader)}");
            await Task.Run(()=>AbStation.FromFirmware(tools,file,trace,default).OpenManual(default));
            trace.Mark("manual.opened","startSent=false");
            AbStateIcon="Idle";
            AbProgress=StatusMessage=GetResourceString("Ab.ManualStatus");
            AbDetail=file;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            trace.Fault(ex);
            ThemedMessageDialog.ShowInfo(owner,GetResourceString(AbTrace.Reason(ex)=="CLOSE_DOWNLOADER" ? "Ab.ToolRunning" : "Ab.ManualFailed")+"\n"+AbTrace.Reason(ex),title);
        }
        finally
        {
            Interlocked.Exchange(ref _abBusy,0);
            OnPropertyChanged(nameof(CanToggleAbFlash));
            OnPropertyChanged(nameof(CanArmAbErase));
            RunAbCommand.NotifyCanExecuteChanged();
        }
    }
    [RelayCommand]
    private void AbEditSettings()
    {
        if (!CanToggleAbFlash || RunAbCommand.IsRunning || AbCurrent is not { } project) return;
        var owner=Application.Current.MainWindow;
        var title=GetResourceString("Ab.ConfigEdit");
        try
        {
            var selection=new AbSettingSelection(project.Path);
            if (AbProfile.IsMissingProject(project.Path) || selection.MissingConfiguration())
            {
                RemoveMissingProjects([project]);
                return;
            }
            var dialog=new AbSettingWindow(selection,null) { Owner=owner };
            dialog.ShowDialog();
            if (dialog.Changed)
            {
                ClearAbErase();
                RefreshAbPlan();
                if (selection.Selected(AbSettingSelection.Files(selection.Bin)) is { } active)
                    AbDetail=GetResourceString("Ab.ConfigDownload")+": "+Path.GetFileName(active);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Program.DiagnosticLog?.Warning("[AB] settings.open_failed code="+AbTrace.Reason(ex));
            ThemedMessageDialog.ShowInfo(owner,GetResourceString(ex.Message=="SETTING_MISSING" ? "Ab.NoSetting" : "Ab.ConfigReadError"),title);
        }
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
