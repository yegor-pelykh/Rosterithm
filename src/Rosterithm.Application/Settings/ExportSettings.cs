namespace Rosterithm.Application.Settings;

public enum ExportFormat
{
    Xlsx,
    Png,
}

public enum ExportPaperSize
{
    A4,
    A3,

    // Kept only so settings saved by the earlier Letter option still deserialize; normalized to A4.
    Letter,
}

public sealed record ExportPalette
{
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

    public static ExportPalette CreateLight() => new();
}

public static class ExportPalettePolicy
{
    public static ExportPalette Normalize(ExportPalette? palette)
    {
        var defaults = ExportPalette.CreateLight();
        if (palette is null)
        {
            return defaults;
        }

        return new ExportPalette
        {
            WorkBackground = NormalizeColorOrFallback(palette.WorkBackground, defaults.WorkBackground),
            WorkForeground = NormalizeColorOrFallback(palette.WorkForeground, defaults.WorkForeground),
            DayOffBackground = NormalizeColorOrFallback(palette.DayOffBackground, defaults.DayOffBackground),
            DayOffForeground = NormalizeColorOrFallback(palette.DayOffForeground, defaults.DayOffForeground),
            VacationBackground = NormalizeColorOrFallback(palette.VacationBackground, defaults.VacationBackground),
            VacationForeground = NormalizeColorOrFallback(palette.VacationForeground, defaults.VacationForeground),
            SickLeaveBackground = NormalizeColorOrFallback(palette.SickLeaveBackground, defaults.SickLeaveBackground),
            SickLeaveForeground = NormalizeColorOrFallback(palette.SickLeaveForeground, defaults.SickLeaveForeground),
            EmptyBackground = NormalizeColorOrFallback(palette.EmptyBackground, defaults.EmptyBackground),
            EmptyWeekendBackground = NormalizeColorOrFallback(
                palette.EmptyWeekendBackground,
                defaults.EmptyWeekendBackground
            ),
            ConflictColor = NormalizeColorOrFallback(palette.ConflictColor, defaults.ConflictColor),
        };
    }

    public static bool TryValidate(ExportPalette? palette)
    {
        if (palette is null)
        {
            return false;
        }

        return AppearanceSettingsPolicy.IsValidColor(palette.WorkBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.WorkForeground)
            && AppearanceSettingsPolicy.IsValidColor(palette.DayOffBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.DayOffForeground)
            && AppearanceSettingsPolicy.IsValidColor(palette.VacationBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.VacationForeground)
            && AppearanceSettingsPolicy.IsValidColor(palette.SickLeaveBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.SickLeaveForeground)
            && AppearanceSettingsPolicy.IsValidColor(palette.EmptyBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.EmptyWeekendBackground)
            && AppearanceSettingsPolicy.IsValidColor(palette.ConflictColor);
    }

    private static string NormalizeColorOrFallback(string? value, string fallback) =>
        AppearanceSettingsPolicy.TryNormalizeColor(value, out var normalized) ? normalized : fallback;
}

public sealed record ExportSettings
{
    public ExportFormat Format { get; init; } = ExportFormat.Xlsx;

    public ExportPaperSize PaperSize { get; init; } = ExportPaperSize.A4;

    public bool IncludeLegend { get; init; } = true;

    public bool IncludeTotals { get; init; } = true;

    public bool IncludeConflicts { get; init; } = true;

    public bool ShowShiftTime { get; init; } = true;

    public bool ShowShiftDuration { get; init; } = true;

    public ExportPalette Palette { get; init; } = ExportPalette.CreateLight();
}

public static class ExportSettingsPolicy
{
    public static ExportSettings Normalize(ExportSettings? settings)
    {
        var defaults = new ExportSettings();
        if (settings is null)
        {
            return defaults;
        }

        var showShiftTime = settings.ShowShiftTime;
        var showShiftDuration = settings.ShowShiftDuration;
        if (!showShiftTime && !showShiftDuration)
        {
            showShiftTime = defaults.ShowShiftTime;
            showShiftDuration = defaults.ShowShiftDuration;
        }

        return new ExportSettings
        {
            Format = Enum.IsDefined(settings.Format) ? settings.Format : defaults.Format,
            PaperSize = settings.PaperSize is ExportPaperSize.A4 or ExportPaperSize.A3
                ? settings.PaperSize
                : defaults.PaperSize,
            IncludeLegend = settings.IncludeLegend,
            IncludeTotals = settings.IncludeTotals,
            IncludeConflicts = settings.IncludeConflicts,
            ShowShiftTime = showShiftTime,
            ShowShiftDuration = showShiftDuration,
            Palette = ExportPalettePolicy.Normalize(settings.Palette),
        };
    }

    public static bool TryValidate(ExportSettings? settings)
    {
        if (
            settings is null
            || !Enum.IsDefined(settings.Format)
            || settings.PaperSize is not (ExportPaperSize.A4 or ExportPaperSize.A3)
        )
        {
            return false;
        }

        return (settings.ShowShiftTime || settings.ShowShiftDuration)
            && ExportPalettePolicy.TryValidate(settings.Palette);
    }
}
