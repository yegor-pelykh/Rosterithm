using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop.Services;

public sealed class WpfEmployeeDialogService : IEmployeeDialogService
{
    private readonly IServiceProvider _services;

    public WpfEmployeeDialogService(IServiceProvider services)
    {
        _services = services;
    }

    public bool ShowEmployees()
    {
        var viewModel = _services.GetRequiredService<EmployeeManagementViewModel>();
        var window = new EmployeeManagementWindow { DataContext = viewModel };
        var owner = System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
        }

        window.Closing += (_, e) =>
        {
            if (!viewModel.IsNotBusy)
            {
                e.Cancel = true;
            }
        };
        viewModel.CloseRequested += (_, _) =>
        {
            try
            {
                window.DialogResult = true;
            }
            catch (InvalidOperationException)
            {
                window.Close();
            }
        };

        window.ShowDialog();
        return true;
    }
}
