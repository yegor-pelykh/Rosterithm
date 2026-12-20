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

    public bool ShowSettings(bool openModelSection = false)
    {
        var viewModel = _services.GetRequiredService<SettingsViewModel>();
        var window = new SettingsWindow { DataContext = viewModel };
        if (openModelSection)
        {
            window.ModelSettingsTab.IsSelected = true;
        }

        window.Closing += (_, e) =>
        {
            if (viewModel.IsSaving)
            {
                e.Cancel = true;
                return;
            }

            viewModel.CancelOnClosing();
        };

        var owner = System
            .Windows.Application.Current?.Windows.OfType<Window>()
            .FirstOrDefault(candidate => candidate.IsActive && candidate.IsVisible && candidate is not SettingsWindow)
            ?? System.Windows.Application.Current?.MainWindow;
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
