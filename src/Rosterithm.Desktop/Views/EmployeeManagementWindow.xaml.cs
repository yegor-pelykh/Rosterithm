using System.Windows;
using Rosterithm.Desktop.ViewModels;

namespace Rosterithm.Desktop.Views;

public partial class EmployeeManagementWindow : Window
{
    public EmployeeManagementWindow()
    {
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is EmployeeManagementViewModel viewModel)
        {
            await viewModel.InitializeAsync();
        }
    }
}
