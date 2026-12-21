using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Rosterithm.Desktop.Views;

public partial class PlanningSettingsWindow : Window
{
    public PlanningSettingsWindow()
    {
        InitializeComponent();
    }

    private void TitleMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.HorizontalOffset = button.ActualWidth - menu.MinWidth;
            menu.IsOpen = true;
        }
    }
}
