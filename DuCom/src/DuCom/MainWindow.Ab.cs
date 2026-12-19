using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Automation;
using System.Windows.Input;
using DuCom.ViewModels;

namespace DuCom;

public sealed class AbWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [double window, double trailing, double package, double menus] ? Math.Clamp(window - trailing - package - menus - 58, 165, 835) : 250d;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public partial class MainWindow
{
    private static readonly string[] AbStandardTargets = ["Debug", "Release"];
    private void AbProject_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not Button button || !vm.CanToggleAbFlash || vm.RunAbCommand.IsRunning) return;
        var menu = BuildAbProjectMenu(vm);
        button.ContextMenu=menu;
        menu.Closed+=(_,_)=> { if (button.ContextMenu==menu) button.ContextMenu=null; };
        OpenButtonContextMenu(button);
    }
    internal ContextMenu BuildAbProjectMenu(MainViewModel vm)
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth=212 };
        menu.Items.Add(new MenuItem { Header = FindResource("Ab.Open"), Command = vm.AbOpenCommand });
        if (vm.HasAbProject)
        {
            menu.Items.Add(new MenuItem { Header = FindResource("Ab.Remark"), Command = vm.AbRenameCommand });
            menu.Items.Add(new Separator());
            foreach (var name in AbStandardTargets.Concat(vm.AbTargets).Distinct(StringComparer.Ordinal))
            {
                bool available = vm.AbTargets.Contains(name,StringComparer.Ordinal);
                var target = new MenuItem { Header = name, IsChecked = name == vm.AbCurrent?.Target, IsEnabled = available,
                    Command = vm.AbSelectCommand, CommandParameter = name, ToolTip = available ? null : FindResource("Ab.TargetMissing") };
                ToolTipService.SetShowOnDisabled(target,true);
                menu.Items.Add(target);
            }
        }
        if (vm.AbRecent.Length>0) menu.Items.Add(new Separator());
        foreach (var item in vm.AbRecent)
        {
            var header=new DockPanel {MinWidth=174};
            var icon=new System.Windows.Shapes.Path
            {
                Data=System.Windows.Media.Geometry.Parse("M 1,1 L 11,11 M 11,1 L 1,11"),
                Width=12, Height=12, StrokeThickness=1.5, IsHitTestVisible=false
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Brush.TextSecondary");
            var remove=new Button
            {
                Style=(Style)FindResource("Style.TopNavButton"), Padding=new Thickness(0), MinWidth=26, Width=26,Height=26,
                ToolTip=FindResource("Ab.RemoveRecent"), Content=icon
            };
            AutomationProperties.SetName(remove,$"{FindResource("Ab.RemoveRecent")} {item.Label}");
            DockPanel.SetDock(remove,Dock.Right);
            header.Children.Add(remove);
            header.Children.Add(new TextBlock {Text=item.Label,MaxWidth=360,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
            var row=new MenuItem {Header=header,ToolTip=item.Path,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            AutomationProperties.SetName(row,item.Label);
            void Forget() { menu.IsOpen=false; vm.ForgetAbProject(item); }
            remove.Click+=(_,args)=>{args.Handled=true; Forget();};
            row.PreviewKeyDown+=(_,args)=>{if (args.Key==Key.Delete) {args.Handled=true; Forget();}};
            row.Click += (_, _) => vm.OpenAbChoice(item);
            menu.Items.Add(row);
        }
        if (vm.AbRecent.Length>0)
        {
            var clear=new MenuItem { Header=FindResource("Ab.ClearRecent") };
            clear.Click+=(_,_)=>vm.ClearAbHistory();
            menu.Items.Add(clear);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(vm.HasAbProject ? new MenuItem { Header = FindResource("Ab.Close"), Command = vm.AbCloseCommand }
            : new MenuItem { Header = FindResource("Ab.Settings"), Command = vm.AbSetupCommand });
        return menu;
    }
}
