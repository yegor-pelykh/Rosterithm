namespace Rosterithm.Application.Settings;

public enum AppTheme
{
    Light,
    Dark,
}

public sealed record AppearanceSettings
{
    public AppTheme Theme { get; init; } = AppTheme.Light;

    public string WorkBackground { get; init; } = AppColors.LightWorkBackground;

    public string WorkForeground { get; init; } = AppColors.LightWorkForeground;

    public string DayOffBackground { get; init; } = AppColors.LightDayOffBackground;

    public string DayOffForeground { get; init; } = AppColors.LightDayOffForeground;

    public string VacationBackground { get; init; } = AppColors.LightVacationBackground;

    public string VacationForeground { get; init; } = AppColors.LightVacationForeground;

    public string SickLeaveBackground { get; init; } = AppColors.LightSickLeaveBackground;

    public string SickLeaveForeground { get; init; } = AppColors.LightSickLeaveForeground;

    public string EmptyBackground { get; init; } = AppColors.LightEmptyBackground;

    public string EmptyWeekendBackground { get; init; } = AppColors.LightEmptyWeekendBackground;

    public string ConflictColor { get; init; } = AppColors.LightConflict;

    public double RowHeight { get; init; } = AppearanceSettingsPolicy.DefaultRowHeight;

    public double DayColumnWidth { get; init; } = AppearanceSettingsPolicy.DefaultDayColumnWidth;

    public double EmployeeColumnWidth { get; init; } = AppearanceSettingsPolicy.DefaultEmployeeColumnWidth;

    public double CellFontSize { get; init; } = AppearanceSettingsPolicy.DefaultCellFontSize;

    public bool ShowShiftTime { get; init; } = true;

    public bool ShowShiftDuration { get; init; } = true;

    public bool ShowPosition { get; init; } = true;

    public bool HighlightWeekends { get; init; } = true;
}

public static class AppearanceSettingsPolicy
{
    public const double DefaultRowHeight = 64;
    public const double DefaultDayColumnWidth = 124;
    public const double DefaultEmployeeColumnWidth = 232;
    public const double DefaultCellFontSize = 12.5;
    public const double MinRowHeight = 40;
    public const double MaxRowHeight = 140;
    public const double MinDayColumnWidth = 60;
    public const double MaxDayColumnWidth = 280;
    public const double MinEmployeeColumnWidth = 140;
    public const double MaxEmployeeColumnWidth = 520;
    public const double MinCellFontSize = 9;
    public const double MaxCellFontSize = 24;

    public static AppearanceSettings CreateLight() => new();

    public static AppearanceSettings CreateDark() =>
        new()
        {
            Theme = AppTheme.Dark,
            WorkBackground = AppColors.DarkWorkBackground,
            WorkForeground = AppColors.DarkWorkForeground,
            DayOffBackground = AppColors.DarkDayOffBackground,
            DayOffForeground = AppColors.DarkDayOffForeground,
            VacationBackground = AppColors.DarkVacationBackground,
            VacationForeground = AppColors.DarkVacationForeground,
            SickLeaveBackground = AppColors.DarkSickLeaveBackground,
            SickLeaveForeground = AppColors.DarkSickLeaveForeground,
            EmptyBackground = AppColors.DarkEmptyBackground,
            EmptyWeekendBackground = AppColors.DarkEmptyWeekendBackground,
            ConflictColor = AppColors.DarkConflict,
            RowHeight = DefaultRowHeight,
            DayColumnWidth = DefaultDayColumnWidth,
            EmployeeColumnWidth = DefaultEmployeeColumnWidth,
            CellFontSize = DefaultCellFontSize,
            ShowShiftTime = true,
            ShowShiftDuration = true,
            ShowPosition = true,
            HighlightWeekends = true,
        };

    public static AppearanceSettings CreateDefaults(AppTheme theme) =>
        theme == AppTheme.Dark ? CreateDark() : CreateLight();

    public static AppearanceSettings Normalize(AppearanceSettings? settings)
    {
        if (settings is null)
        {
            return CreateLight();
        }

        var theme = Enum.IsDefined(settings.Theme) ? settings.Theme : AppTheme.Light;
        var defaults = CreateDefaults(theme);
        var showShiftTime = settings.ShowShiftTime;
        var showShiftDuration = settings.ShowShiftDuration;
        if (!showShiftTime && !showShiftDuration)
        {
            showShiftTime = defaults.ShowShiftTime;
            showShiftDuration = defaults.ShowShiftDuration;
        }

        var result = settings with
        {
            Theme = theme,
            WorkBackground = NormalizeColorOrFallback(settings.WorkBackground, defaults.WorkBackground),
            WorkForeground = NormalizeColorOrFallback(settings.WorkForeground, defaults.WorkForeground),
            DayOffBackground = NormalizeColorOrFallback(settings.DayOffBackground, defaults.DayOffBackground),
            DayOffForeground = NormalizeColorOrFallback(settings.DayOffForeground, defaults.DayOffForeground),
            VacationBackground = NormalizeColorOrFallback(settings.VacationBackground, defaults.VacationBackground),
            VacationForeground = NormalizeColorOrFallback(settings.VacationForeground, defaults.VacationForeground),
            SickLeaveBackground = NormalizeColorOrFallback(settings.SickLeaveBackground, defaults.SickLeaveBackground),
            SickLeaveForeground = NormalizeColorOrFallback(settings.SickLeaveForeground, defaults.SickLeaveForeground),
            EmptyBackground = NormalizeColorOrFallback(settings.EmptyBackground, defaults.EmptyBackground),
            EmptyWeekendBackground = NormalizeColorOrFallback(
                settings.EmptyWeekendBackground,
                defaults.EmptyWeekendBackground
            ),
            ConflictColor = NormalizeColorOrFallback(settings.ConflictColor, defaults.ConflictColor),
            RowHeight = NormalizeRange(settings.RowHeight, MinRowHeight, MaxRowHeight, defaults.RowHeight),
            DayColumnWidth = NormalizeRange(
                settings.DayColumnWidth,
                MinDayColumnWidth,
                MaxDayColumnWidth,
                defaults.DayColumnWidth
            ),
            EmployeeColumnWidth = NormalizeRange(
                settings.EmployeeColumnWidth,
                MinEmployeeColumnWidth,
                MaxEmployeeColumnWidth,
                defaults.EmployeeColumnWidth
            ),
            CellFontSize = NormalizeRange(
                settings.CellFontSize,
                MinCellFontSize,
                MaxCellFontSize,
                defaults.CellFontSize
            ),
            ShowShiftTime = showShiftTime,
            ShowShiftDuration = showShiftDuration,
            ShowPosition = settings.ShowPosition,
            HighlightWeekends = settings.HighlightWeekends,
        };

        var oppositeDefaults = CreateDefaults(theme == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);
        if (HasPalette(result, oppositeDefaults))
        {
            result = result with
            {
                WorkBackground = defaults.WorkBackground,
                WorkForeground = defaults.WorkForeground,
                DayOffBackground = defaults.DayOffBackground,
                DayOffForeground = defaults.DayOffForeground,
                VacationBackground = defaults.VacationBackground,
                VacationForeground = defaults.VacationForeground,
                SickLeaveBackground = defaults.SickLeaveBackground,
                SickLeaveForeground = defaults.SickLeaveForeground,
                EmptyBackground = defaults.EmptyBackground,
                EmptyWeekendBackground = defaults.EmptyWeekendBackground,
                ConflictColor = defaults.ConflictColor,
            };
        }

        return result;
    }

    private static bool HasPalette(AppearanceSettings settings, AppearanceSettings palette)
    {
        return string.Equals(settings.WorkBackground, palette.WorkBackground, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.WorkForeground, palette.WorkForeground, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.DayOffBackground, palette.DayOffBackground, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.DayOffForeground, palette.DayOffForeground, StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                settings.VacationBackground,
                palette.VacationBackground,
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(
                settings.VacationForeground,
                palette.VacationForeground,
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(
                settings.SickLeaveBackground,
                palette.SickLeaveBackground,
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(
                settings.SickLeaveForeground,
                palette.SickLeaveForeground,
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(settings.EmptyBackground, palette.EmptyBackground, StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                settings.EmptyWeekendBackground,
                palette.EmptyWeekendBackground,
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(settings.ConflictColor, palette.ConflictColor, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryValidate(AppearanceSettings? settings)
    {
        if (settings is null || !Enum.IsDefined(settings.Theme))
        {
            return false;
        }

        return IsValidColor(settings.WorkBackground)
            && IsValidColor(settings.WorkForeground)
            && IsValidColor(settings.DayOffBackground)
            && IsValidColor(settings.DayOffForeground)
            && IsValidColor(settings.VacationBackground)
            && IsValidColor(settings.VacationForeground)
            && IsValidColor(settings.SickLeaveBackground)
            && IsValidColor(settings.SickLeaveForeground)
            && IsValidColor(settings.EmptyBackground)
            && IsValidColor(settings.EmptyWeekendBackground)
            && IsValidColor(settings.ConflictColor)
            && IsInRange(settings.RowHeight, MinRowHeight, MaxRowHeight)
            && IsInRange(settings.DayColumnWidth, MinDayColumnWidth, MaxDayColumnWidth)
            && IsInRange(settings.EmployeeColumnWidth, MinEmployeeColumnWidth, MaxEmployeeColumnWidth)
            && IsInRange(settings.CellFontSize, MinCellFontSize, MaxCellFontSize)
            && (settings.ShowShiftTime || settings.ShowShiftDuration);
    }

    public static bool IsValidColor(string? value)
    {
        return TryNormalizeColor(value, out _);
    }

    public static bool TryNormalizeColor(string? value, out string normalized)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length != 7 || text[0] != '#')
        {
            normalized = string.Empty;
            return false;
        }

        for (var index = 1; index < text.Length; index++)
        {
            if (!Uri.IsHexDigit(text[index]))
            {
                normalized = string.Empty;
                return false;
            }
        }

        normalized = text.ToUpperInvariant();
        return true;
    }

    private static string NormalizeColorOrFallback(string? value, string fallback) =>
        TryNormalizeColor(value, out var normalized) ? normalized : fallback;

    private static double NormalizeRange(double value, double min, double max, double fallback) =>
        double.IsFinite(value) && value >= min && value <= max ? value : fallback;

    private static bool IsInRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
