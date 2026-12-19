using System.Globalization;
using System.IO;
using System.Windows;
using DuCom.Services;

namespace DuCom.ViewModels;

public partial class MainViewModel
{
    internal void ForgetAbProject(AbChoice choice)
    {
        if (!CanToggleAbFlash || RunAbCommand.IsRunning) return;
        SaveAbHistory([choice],closeMissing:false);
    }

    internal void ClearAbHistory()
    {
        if (!CanToggleAbFlash || RunAbCommand.IsRunning || _ab.Recent.Length==0) return;
        if (ThemedMessageDialog.Confirm(Application.Current.MainWindow,GetResourceString("Ab.ClearRecentAsk"),GetResourceString("Ab.ClearRecent")))
            SaveAbHistory(_ab.Recent,closeMissing:false);
    }

    private void CheckRecentProjects()
    {
        var missing=_ab.Recent.Where(c=>AbProfile.IsMissingProject(c.Path) ||
            (File.Exists(c.Path) && new AbSettingSelection(c.Path).MissingConfiguration(rememberedOnly:true))).ToArray();
        if (missing.Length!=0) RemoveMissingProjects(missing);
    }

    private void RemoveMissingProjects(AbChoice[] missing)
    {
        if (!SaveAbHistory(missing,closeMissing:true)) return;
        var labels=string.Join(Environment.NewLine,missing.Select(c=>c.Name+" · "+c.Path));
        ThemedMessageDialog.ShowInfo(Application.Current.MainWindow,
            string.Format(CultureInfo.CurrentCulture,GetResourceString("Ab.ProjectMissing"),labels),GetResourceString("Ab.Recent"));
    }

    private bool SaveAbHistory(AbChoice[] removed,bool closeMissing)
    {
        var next=_ab.WithoutProjects(removed);
        try { next.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Program.DiagnosticLog?.Warning("[AB] history.save_failed "+AbTrace.Reason(ex));
            ThemedMessageDialog.ShowInfo(Application.Current.MainWindow,GetResourceString("Ab.HistoryFailed"),GetResourceString("Ab.Recent"));
            return false;
        }
        _ab=next;
        if (closeMissing)
        {
            // Only discard DuCom's own per-path binding, never the user's project or .setting files.
            foreach (var item in removed)
            {
                try { new AbSettingSelection(item.Path).Forget(); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { Program.DiagnosticLog?.Warning("[AB] history.binding_cleanup_failed "+AbTrace.Reason(ex)); }
            }
            if (AbCurrent is { } current && removed.Any(c=>c.Path.Equals(current.Path,StringComparison.OrdinalIgnoreCase)))
            {
                AbCurrent=null; AbTargets=[]; AbChanged();
            }
        }
        OnPropertyChanged(nameof(AbRecent));
        return true;
    }
}
