using CommunityToolkit.Mvvm.ComponentModel;

namespace DuCom.ViewModels;

public partial class SessionViewModel
{
    /// <summary>
    /// Per-port switch for the bottom send panel, edited from the serial-parameters popup.
    /// It is persisted with the port overrides, unlike the global switch in the view menu.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBottomSendVisible { get; set; } = true;

    partial void OnIsBottomSendVisibleChanged(bool value) => OnPropertyChanged(nameof(IsSendPaneVisible));

    /// <summary>
    /// Global master switch (view menu). The panel is only visible when both the global switch
    /// and this port's own switch are on, so a hidden port never pops back open globally.
    /// </summary>
    internal bool GlobalBottomSendVisible { get; private set; } = true;

    /// <summary>Effective visibility of this workspace's bottom send panel.</summary>
    public bool IsSendPaneVisible => IsBottomSendVisible && GlobalBottomSendVisible;

    internal void ApplyGlobalBottomSendVisible(bool value)
    {
        if (GlobalBottomSendVisible == value)
        {
            return;
        }

        GlobalBottomSendVisible = value;
        OnPropertyChanged(nameof(IsSendPaneVisible));
    }
}
