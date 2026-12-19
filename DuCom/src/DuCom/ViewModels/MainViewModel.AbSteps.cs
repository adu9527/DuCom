using CommunityToolkit.Mvvm.Input;
using DuCom.Services;

namespace DuCom.ViewModels;

// Only session preferences. Erase is never part of the plan; it stays bound to a port generation.
internal readonly record struct AbSteps(bool Compile, bool Flash)
{
    internal string? Mode => (Compile,Flash) switch
    {
        (true,false) => "build",
        (true,true) => "flash",
        (false,true) => "only",
        _ => null
    };

    internal AbSteps WithFlash(bool enabled) => new(Compile || !enabled,enabled);
}

public partial class MainViewModel
{
    private AbSteps _abSteps=new(true,true);
    private AbDownloadSpeed _abSpeed;
    public bool AbBuildSelected
    {
        get=>_abSteps.Compile;
        set
        {
            if (!CanToggleAbFlash) return;
            _abSteps=_abSteps with {Compile=value};
            RefreshAbPlan();
        }
    }
    public bool AbFlashSelected
    {
        get=>_abSteps.Flash && AbFlashEnabled;
        set
        {
            if (!CanToggleAbFlash || !AbFlashEnabled) return;
            _abSteps=_abSteps with {Flash=value};
            if (!value) ClearAbErase();
            RefreshAbPlan();
        }
    }
    public bool CanArmAbErase=>CanToggleAbFlash && AbFlashSelected && HasAbProject;
    public string AbSpeedName=>_abSpeed.ToString();
    [RelayCommand]
    private void AbSpeed(string name)
    {
        if (!CanToggleAbFlash || !AbFlashEnabled || name is not ("Low" or "Standard" or "High")) return;
        var speed=Enum.Parse<AbDownloadSpeed>(name);
        _abSpeed=speed;
        OnPropertyChanged(nameof(AbSpeedName));
        RefreshAbPlan();
    }
    public string AbPlanLabel
    {
        get
        {
            if (!HasAbProject) return GetResourceString("Ab.NoProject");
            var plan=GetResourceString(_abSteps.Mode switch
            {
                "build"=>"Ab.Build", "flash"=>AbEraseOnce ? "Ab.EraseQuick" : "Ab.Quick",
                "only"=>AbEraseOnce ? "Ab.EraseOnly" : "Ab.Only", _=>"Ab.ChooseSteps"
            });
            if (AbFlashSelected && _abSpeed!=AbDownloadSpeed.Vendor) plan+=" · "+GetResourceString("Ab.Speed"+AbSpeedName);
            return plan;
        }
    }
    private void RefreshAbPlan()
    {
        OnPropertyChanged(nameof(AbBuildSelected));
        OnPropertyChanged(nameof(AbFlashSelected));
        OnPropertyChanged(nameof(CanArmAbErase));
        OnPropertyChanged(nameof(AbPlanLabel));
        RunAbCommand.NotifyCanExecuteChanged();
        if (!CanToggleAbFlash) return;
        AbStateIcon="Idle";
        AbProgress=AbRecoveryNeeded ? GetResourceString("Ab.AutoRecover") : AbPlanLabel;
        AbDetail="";
        OnPropertyChanged(nameof(AbPauseHint));
    }
}
