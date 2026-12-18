using System.Windows;
using System.Windows.Media;
using Rosterithm.Application.Settings;

namespace Rosterithm.Desktop.Services;

/// <summary>
/// Applies user-level appearance settings to the live WPF resources without restarting.
/// Every colour comes from <see cref="AppColors"/>; XAML only references dynamic resource keys.
/// </summary>
public sealed class AppThemeService
{
    private static readonly RoutedEventHandler WindowLoadedHandler = OnWindowLoaded;
    private static AppThemeService? _current;

    static AppThemeService()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, WindowLoadedHandler);
    }

    private static readonly IReadOnlyDictionary<string, string> LightColors = new Dictionary<string, string>
    {
        ["WindowBackgroundBrush"] = AppColors.LightWindowBackground,
        ["SurfaceBrush"] = AppColors.LightSurface,
        ["BorderBrush"] = AppColors.LightBorder,
        ["PrimaryTextBrush"] = AppColors.LightPrimaryText,
        ["SecondaryTextBrush"] = AppColors.LightSecondaryText,
        ["AccentBrush"] = AppColors.LightAccent,
        ["AccentHoverBrush"] = AppColors.LightAccentHover,
        ["AccentPressedBrush"] = AppColors.LightAccentPressed,
        ["SecondaryHoverBrush"] = AppColors.LightSecondaryHover,
        ["SecondaryPressedBrush"] = AppColors.LightSecondaryPressed,
        ["SavedBrush"] = AppColors.LightSaved,
        ["UnsavedBrush"] = AppColors.LightUnsaved,
        ["StatusBackgroundBrush"] = AppColors.LightStatusBackground,
        ["ErrorBrush"] = AppColors.LightError,
        ["PanelBrush"] = AppColors.LightPanel,
        ["ConflictPanelBackgroundBrush"] = AppColors.LightConflictPanelBackground,
        ["ConflictPanelBorderBrush"] = AppColors.LightConflictPanelBorder,
        ["ConflictTitleBrush"] = AppColors.LightConflictTitle,
        ["ConflictTextBrush"] = AppColors.LightConflictText,
        ["ScrollTrackBrush"] = AppColors.LightScrollTrack,
        ["ScrollThumbBrush"] = AppColors.LightScrollThumb,
        ["ScrollThumbHoverBrush"] = AppColors.LightScrollThumbHover,
        ["ScrollThumbPressedBrush"] = AppColors.LightScrollThumbPressed,
        ["OnAccentTextBrush"] = AppColors.OnAccentText,
    };

    private static readonly IReadOnlyDictionary<string, string> DarkColors = new Dictionary<string, string>
    {
        ["WindowBackgroundBrush"] = AppColors.DarkWindowBackground,
        ["SurfaceBrush"] = AppColors.DarkSurface,
        ["BorderBrush"] = AppColors.DarkBorder,
        ["PrimaryTextBrush"] = AppColors.DarkPrimaryText,
        ["SecondaryTextBrush"] = AppColors.DarkSecondaryText,
        ["AccentBrush"] = AppColors.DarkAccent,
        ["AccentHoverBrush"] = AppColors.DarkAccentHover,
        ["AccentPressedBrush"] = AppColors.DarkAccentPressed,
        ["SecondaryHoverBrush"] = AppColors.DarkSecondaryHover,
        ["SecondaryPressedBrush"] = AppColors.DarkSecondaryPressed,
        ["SavedBrush"] = AppColors.DarkSaved,
        ["UnsavedBrush"] = AppColors.DarkUnsaved,
        ["StatusBackgroundBrush"] = AppColors.DarkStatusBackground,
        ["ErrorBrush"] = AppColors.DarkError,
        ["PanelBrush"] = AppColors.DarkPanel,
        ["ConflictPanelBackgroundBrush"] = AppColors.DarkConflictPanelBackground,
        ["ConflictPanelBorderBrush"] = AppColors.DarkConflictPanelBorder,
        ["ConflictTitleBrush"] = AppColors.DarkConflictTitle,
        ["ConflictTextBrush"] = AppColors.DarkConflictText,
        ["ScrollTrackBrush"] = AppColors.DarkScrollTrack,
        ["ScrollThumbBrush"] = AppColors.DarkScrollThumb,
        ["ScrollThumbHoverBrush"] = AppColors.DarkScrollThumbHover,
        ["ScrollThumbPressedBrush"] = AppColors.DarkScrollThumbPressed,
        ["OnAccentTextBrush"] = AppColors.OnAccentText,
    };

    public AppThemeService()
    {
        _current = this;
        CurrentAppearance = AppearanceSettingsPolicy.CreateLight();
    }

    public AppearanceSettings CurrentAppearance { get; private set; }

    public event EventHandler? AppearanceChanged;

    public bool IsDark => CurrentAppearance.Theme == AppTheme.Dark;

    public static void EnsureDefaultResources()
    {
        ApplyPaletteToResources(System.Windows.Application.Current?.Resources, AppearanceSettingsPolicy.CreateLight());
    }

    public void Apply(AppearanceSettings? appearance)
    {
        var normalized = AppearanceSettingsPolicy.Normalize(appearance);
        CurrentAppearance = normalized;
        var isDark = normalized.Theme == AppTheme.Dark;

        var application = System.Windows.Application.Current;
        if (application is null)
        {
            WindowsThemeInterop.ApplyApplicationMode(isDark);
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        ApplyPaletteToResources(application.Resources, normalized);
        WindowsThemeInterop.ApplyApplicationMode(isDark);
        foreach (Window window in application.Windows)
        {
            ApplyWindowChrome(window);
        }

        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    public Color HeaderBackgroundColor =>
        ParseRequired(CurrentAppearance.Theme == AppTheme.Dark ? AppColors.DarkGridHeader : AppColors.LightGridHeader);

    public Color HeaderWeekendBackgroundColor =>
        ParseRequired(
            CurrentAppearance.Theme == AppTheme.Dark
                ? AppColors.DarkGridWeekendHeader
                : AppColors.LightGridWeekendHeader
        );

    public Color SecondaryTextColor =>
        ParseRequired(
            CurrentAppearance.Theme == AppTheme.Dark ? AppColors.DarkSecondaryText : AppColors.LightSecondaryText
        );

    public static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static bool TryParseColor(string? hex, out Color color)
    {
        color = default;
        if (!AppearanceSettingsPolicy.TryNormalizeColor(hex, out var normalized))
        {
            return false;
        }

        color = Color.FromRgb(
            byte.Parse(normalized.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(normalized.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(normalized.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber)
        );
        return true;
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            _current?.ApplyWindowChrome(window);
        }
    }

    private static void ApplyPaletteToResources(ResourceDictionary? resources, AppearanceSettings appearance)
    {
        if (resources is null)
        {
            return;
        }

        var colors = appearance.Theme == AppTheme.Dark ? DarkColors : LightColors;
        foreach (var (key, hex) in colors)
        {
            if (TryParseColor(hex, out var color))
            {
                resources[key] = CreateBrush(color);
            }
        }
    }

    private void ApplyWindowChrome(Window window)
    {
        WindowsThemeInterop.ApplyTitleBar(window, IsDark);
    }

    private static Color ParseRequired(string hex)
    {
        return TryParseColor(hex, out var color) ? color : Colors.Transparent;
    }
}
