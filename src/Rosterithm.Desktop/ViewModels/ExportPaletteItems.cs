using System.Collections.ObjectModel;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;

namespace Rosterithm.Desktop.ViewModels;

internal static class ExportPaletteItems
{
    public static ObservableCollection<ColorSettingItem> Create(LocalizationService localization, ExportPalette palette)
    {
        var normalized = ExportPalettePolicy.Normalize(palette);
        return
        [
            new ColorSettingItem(
                "WorkBackground",
                localization["SettingsColorWorkBackground"],
                normalized.WorkBackground
            ),
            new ColorSettingItem(
                "WorkForeground",
                localization["SettingsColorWorkForeground"],
                normalized.WorkForeground
            ),
            new ColorSettingItem(
                "DayOffBackground",
                localization["SettingsColorDayOffBackground"],
                normalized.DayOffBackground
            ),
            new ColorSettingItem(
                "DayOffForeground",
                localization["SettingsColorDayOffForeground"],
                normalized.DayOffForeground
            ),
            new ColorSettingItem(
                "VacationBackground",
                localization["SettingsColorVacationBackground"],
                normalized.VacationBackground
            ),
            new ColorSettingItem(
                "VacationForeground",
                localization["SettingsColorVacationForeground"],
                normalized.VacationForeground
            ),
            new ColorSettingItem(
                "SickLeaveBackground",
                localization["SettingsColorSickLeaveBackground"],
                normalized.SickLeaveBackground
            ),
            new ColorSettingItem(
                "SickLeaveForeground",
                localization["SettingsColorSickLeaveForeground"],
                normalized.SickLeaveForeground
            ),
            new ColorSettingItem("EmptyBackground", localization["SettingsColorEmpty"], normalized.EmptyBackground),
            new ColorSettingItem(
                "EmptyWeekendBackground",
                localization["SettingsColorEmptyWeekend"],
                normalized.EmptyWeekendBackground
            ),
            new ColorSettingItem("ConflictColor", localization["SettingsColorConflict"], normalized.ConflictColor),
        ];
    }

    public static ExportPalette ToPalette(IEnumerable<ColorSettingItem> items)
    {
        var values = items.ToDictionary(item => item.Key, item => item.Value);
        var defaults = ExportPalette.CreateLight();
        return ExportPalettePolicy.Normalize(
            new ExportPalette
            {
                WorkBackground = Value(values, "WorkBackground", defaults.WorkBackground),
                WorkForeground = Value(values, "WorkForeground", defaults.WorkForeground),
                DayOffBackground = Value(values, "DayOffBackground", defaults.DayOffBackground),
                DayOffForeground = Value(values, "DayOffForeground", defaults.DayOffForeground),
                VacationBackground = Value(values, "VacationBackground", defaults.VacationBackground),
                VacationForeground = Value(values, "VacationForeground", defaults.VacationForeground),
                SickLeaveBackground = Value(values, "SickLeaveBackground", defaults.SickLeaveBackground),
                SickLeaveForeground = Value(values, "SickLeaveForeground", defaults.SickLeaveForeground),
                EmptyBackground = Value(values, "EmptyBackground", defaults.EmptyBackground),
                EmptyWeekendBackground = Value(values, "EmptyWeekendBackground", defaults.EmptyWeekendBackground),
                ConflictColor = Value(values, "ConflictColor", defaults.ConflictColor),
            }
        );
    }

    public static void Apply(ObservableCollection<ColorSettingItem> items, ExportPalette palette)
    {
        var normalized = ExportPalettePolicy.Normalize(palette);
        foreach (var item in items)
        {
            item.Value = item.Key switch
            {
                "WorkBackground" => normalized.WorkBackground,
                "WorkForeground" => normalized.WorkForeground,
                "DayOffBackground" => normalized.DayOffBackground,
                "DayOffForeground" => normalized.DayOffForeground,
                "VacationBackground" => normalized.VacationBackground,
                "VacationForeground" => normalized.VacationForeground,
                "SickLeaveBackground" => normalized.SickLeaveBackground,
                "SickLeaveForeground" => normalized.SickLeaveForeground,
                "EmptyBackground" => normalized.EmptyBackground,
                "EmptyWeekendBackground" => normalized.EmptyWeekendBackground,
                "ConflictColor" => normalized.ConflictColor,
                _ => item.Value,
            };
        }
    }

    private static string Value(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
        values.TryGetValue(key, out var value) ? value : fallback;
}
