using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        ScrollWheelForwarding.Register();
        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            ToolTipService.ToolTipOpeningEvent,
            new ToolTipEventHandler(OnToolTipOpening)
        );
        EventManager.RegisterClassHandler(typeof(Window), UIElement.KeyDownEvent, new KeyEventHandler(OnWindowKeyDown));
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnWindowLoadedLanguage)
        );
        base.OnStartup(e);
        AppThemeService.EnsureDefaultResources();
        WindowPlacementService.EnsureInitialized();

        try
        {
            _services = CompositionRoot.Build();
            var settingsService = _services.GetRequiredService<AppSettingsService>();
            await settingsService.InitializeAsync();
            await _services.GetRequiredService<RecentDocumentsService>().InitializeAsync();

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

    private static void OnWindowLoadedLanguage(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            var localization = LocalizationService.Instance;
            window.Language = XmlLanguage.GetLanguage(localization.Culture.IetfLanguageTag);
        }
    }

    private static void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || sender is not Window window || window == Current?.MainWindow)
        {
            return;
        }

        e.Handled = true;
        window.Close();
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is FrameworkElement element && IsEmptyToolTip(element.ToolTip))
        {
            e.Handled = true;
        }
    }

    private static bool IsEmptyToolTip(object? toolTip)
    {
        return toolTip switch
        {
            null => true,
            string text => string.IsNullOrWhiteSpace(text),
            ToolTip { Content: null } => true,
            ToolTip { Content: string text } => string.IsNullOrWhiteSpace(text),
            _ => false,
        };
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
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
