using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
    private void AbTools_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender || sender is not MenuItem menu || menu.Items[1] is not MenuItem recent || DataContext is not MainViewModel vm) return;
        recent.Items.Clear();
        foreach (var choice in vm.AbRecent)
        {
            var row = new MenuItem { Header = new TextBlock { Text = choice.Label, MaxWidth = 490, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = choice.Path };
            row.Click += (_, _) => vm.OpenAbChoice(choice);
            recent.Items.Add(row);
        }
        recent.IsEnabled = recent.Items.Count != 0 && !vm.RunAbCommand.IsRunning;
    }
    private void AbProject_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not Button button || vm.RunAbCommand.IsRunning) return;
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        button.ContextMenu = menu;
        menu.Items.Add(new MenuItem { Header = FindResource("Ab.Open"), Command = vm.AbOpenCommand });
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
        menu.Items.Add(new Separator());
        foreach (var item in vm.AbRecent)
        {
            var row = new MenuItem { Header = new TextBlock { Text = item.Label, MaxWidth = 490, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = item.Path };
            row.Click += (_, _) => vm.OpenAbChoice(item);
            menu.Items.Add(row);
        }
        menu.Items.Add(new MenuItem { Header = FindResource("Ab.Close"), Command = vm.AbCloseCommand });
        OpenButtonContextMenu(button);
    }
}
