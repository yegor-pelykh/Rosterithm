using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppThemeService.EnsureDefaultResources();
        WindowPlacementService.EnsureInitialized();

        try
        {
            _services = CompositionRoot.Build();
            var settingsService = _services.GetRequiredService<AppSettingsService>();
            await settingsService.InitializeAsync();

            var localization = _services.GetRequiredService<LocalizationService>();
            localization.SetLanguage(settingsService.Current.Language);
            _services.GetRequiredService<AppThemeService>().Apply(settingsService.Current.Appearance);

            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(localization.Culture.IetfLanguageTag))
            );

            DispatcherUnhandledException += OnDispatcherUnhandledException;

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            var localization = LocalizationService.Instance;
            ShowThemedError(localization["DialogErrorTitle"], localization.Format("ErrorStartup", ex.Message));
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        _services?.Dispose();
        _services = null;
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var localization = LocalizationService.Instance;
        ShowThemedError(localization["DialogErrorTitle"], localization.Format("ErrorUnexpected", e.Exception.Message));
        e.Handled = true;
    }

    private static void ShowThemedError(string title, string message)
    {
        try
        {
            var dialog = new MessageDialog(
                title,
                message,
                [
                    new MessageDialogButton(
                        LocalizationService.Instance["ButtonOk"],
                        "ok",
                        true,
                        IsDefault: true,
                        IsCancel: true
                    ),
                ]
            );
            if (Current?.MainWindow is { IsVisible: true } owner)
            {
                dialog.Owner = owner;
            }

            dialog.ShowDialog();
        }
        catch (Exception)
        {
            // Keep a native fallback if the WPF dialog cannot be created (for example during early startup).
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
