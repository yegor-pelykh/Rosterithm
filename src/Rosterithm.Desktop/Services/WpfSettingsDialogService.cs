using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop.Services;

public sealed class WpfSettingsDialogService : ISettingsDialogService
{
    private readonly IServiceProvider _services;

    public WpfSettingsDialogService(IServiceProvider services)
    {
        _services = services;
    }

    public bool ShowSettings()
    {
        var viewModel = _services.GetRequiredService<SettingsViewModel>();
        var window = new SettingsWindow { DataContext = viewModel };
        window.Closing += (_, _) => viewModel.CancelOnClosing();

        var owner = System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
        }

        viewModel.CloseRequested += (_, result) =>
        {
            try
            {
                window.DialogResult = result;
            }
            catch (InvalidOperationException)
            {
                window.Close();
            }
        };

        return window.ShowDialog() == true;
    }
}
