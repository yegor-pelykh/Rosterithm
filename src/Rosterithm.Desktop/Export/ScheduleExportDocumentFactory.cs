using Rosterithm.Application.Export;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.Export;

public static class ScheduleExportDocumentFactory
{
    public static ScheduleExportDocument Create(
        ScheduleVersionView view,
        AppearanceSettings appearance,
        LocalizationService localization,
        string languageCode,
        ExportPalette palette,
        bool showShiftTime,
        bool showShiftDuration
    )
    {
        var text = new ScheduleExportText(localization, languageCode);
        var normalizedAppearance = AppearanceSettingsPolicy.Normalize(appearance);
        var normalizedPalette = ExportPalettePolicy.Normalize(palette);

        var pageBackground = AppColors.LightSurface;
        var primaryText = AppColors.LightPrimaryText;
        var secondaryText = AppColors.LightSecondaryText;
        var headerBackground = AppColors.LightGridHeader;
        var headerWeekendBackground = AppColors.LightGridWeekendHeader;
        var gridBorder = AppColors.LightBorder;
        var emptyForeground = AppColors.LightEmptyForeground;

        var days = BuildDays(view.Year, view.Month, text);
        var conflictsByCell = view
            .Conflicts.GroupBy(conflict => (conflict.EmployeeId, conflict.Date))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<ScheduleConflict>)group.ToList());
        var employeeNames = view.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);

        var employees = new List<ScheduleExportEmployee>(view.Roster.Count);
        var totalWorkMinutes = 0;
        var totalShifts = 0;
        var totalNightMinutes = 0;

        foreach (var employee in view.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            var cells = new List<ScheduleExportCell>(days.Count);
            foreach (var day in days)
            {
                var date = new DateOnly(view.Year, view.Month, day.Day);
                view.Assignments.TryGetValue((employee.EmployeeId, date), out var assignment);
                conflictsByCell.TryGetValue((employee.EmployeeId, date), out var cellConflicts);
                cells.Add(
                    BuildCell(
                        assignment,
                        cellConflicts ?? [],
                        day.IsWeekend,
                        normalizedAppearance.HighlightWeekends,
                        normalizedPalette,
                        showShiftTime,
                        showShiftDuration,
                        pageBackground,
                        emptyForeground,
                        gridBorder,
                        text
                    )
                );
            }

            var metrics = view.Metrics.TryGetValue(employee.EmployeeId, out var value)
                ? value
                : new EmployeeScheduleMetrics(0, 0, 0);
            totalWorkMinutes += metrics.WorkMinutesInPeriod;
            totalShifts += metrics.ShiftCount;
            totalNightMinutes += metrics.NightMinutesInPeriod;
            employees.Add(
                new ScheduleExportEmployee(
                    employee.EmployeeId,
                    employee.DisplayName,
                    employee.Position,
                    cells,
                    metrics.WorkMinutesInPeriod,
                    metrics.ShiftCount,
                    metrics.NightMinutesInPeriod,
                    text.FormatDuration(metrics.WorkMinutesInPeriod),
                    metrics.ShiftCount.ToString(text.Culture),
                    text.FormatDuration(metrics.NightMinutesInPeriod)
                )
            );
        }

        var conflicts = new List<ScheduleExportConflict>(view.Conflicts.Count);
        foreach (var conflict in view.Conflicts)
        {
            var employeeName = employeeNames.GetValueOrDefault(conflict.EmployeeId, conflict.EmployeeId.ToString("D"));
            conflicts.Add(
                new ScheduleExportConflict(
                    employeeName,
                    text.FormatDate(conflict.Date),
                    text.LocalizeConflictDescription(conflict)
                )
            );
        }

        var warnings = BuildWarnings(view, text);
        var legend = BuildLegend(normalizedPalette, text, gridBorder, showShiftTime, showShiftDuration);
        var labels = BuildLabels(text);

        return new ScheduleExportDocument(
            view.Year,
            view.Month,
            text.FormatPeriodTitle(view.Year, view.Month),
            normalizedAppearance.ShowPosition,
            normalizedAppearance.HighlightWeekends,
            days,
            employees,
            legend,
            conflicts,
            warnings,
            new ScheduleExportTotals(
                text.FormatDuration(totalWorkMinutes),
                totalShifts.ToString(text.Culture),
                text.FormatDuration(totalNightMinutes)
            ),
            labels,
            pageBackground,
            primaryText,
            secondaryText,
            headerBackground,
            headerWeekendBackground,
            gridBorder,
            normalizedPalette.ConflictColor
        );
    }

    private static List<ScheduleExportDay> BuildDays(int year, int month, ScheduleExportText text)
    {
        var count = ScheduleValidator.GetDaysInPeriod(year, month);
        var days = new List<ScheduleExportDay>(count);
        for (var day = 1; day <= count; day++)
        {
            var date = new DateOnly(year, month, day);
            days.Add(
                new ScheduleExportDay(
                    day,
                    date.ToString("ddd", text.Culture),
                    date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                )
            );
        }

        return days;
    }

    private static ScheduleExportCell BuildCell(
        ScheduleAssignment? assignment,
        IReadOnlyList<ScheduleConflict> conflicts,
        bool isWeekend,
        bool highlightWeekends,
        ExportPalette palette,
        bool showShiftTime,
        bool showShiftDuration,
        string pageBackground,
        string emptyForeground,
        string gridBorder,
        ScheduleExportText text
    )
    {
        var kind = ScheduleExportCellKind.Empty;
        var cellText = string.Empty;
        var displayText = string.Empty;
        var background = highlightWeekends && isWeekend ? palette.EmptyWeekendBackground : palette.EmptyBackground;
        var foreground = emptyForeground;
        var border = gridBorder;

        if (assignment is not null && ScheduleTimeRules.IsValidAssignment(assignment))
        {
            switch (assignment.Status)
            {
                case AssignmentStatus.Work
                    when assignment.StartMinute is int start && assignment.DurationMinutes is int duration:
                {
                    var endMinute = ScheduleTimeRules.GetEndMinuteOfDay(start, duration);
                    var nextDay = ScheduleTimeRules.CrossesIntoNextDay(start, duration);
                    var range = $"{ScheduleExportText.FormatTime(start)}-{ScheduleExportText.FormatTime(endMinute)}";
                    var timeText = nextDay ? $"{range} {text["CellNextDaySuffix"]}" : range;
                    var endLine = nextDay
                        ? $"{ScheduleExportText.FormatTime(endMinute)} {text["CellNextDaySuffix"]}"
                        : ScheduleExportText.FormatTime(endMinute);
                    var durationText = text.FormatDuration(duration);
                    var displayDurationText = text.FormatDurationCompact(duration);
                    var includesTime = showShiftTime || !showShiftDuration;
                    var displayLines = new List<string>(3);
                    if (includesTime)
                    {
                        displayLines.Add(ScheduleExportText.FormatTime(start));
                        displayLines.Add(endLine);
                        cellText = timeText;
                    }

                    if (showShiftDuration)
                    {
                        displayLines.Add(displayDurationText);
                        cellText = includesTime ? $"{timeText} · {durationText}" : durationText;
                    }

                    displayText = string.Join("\n", displayLines);
                    background = palette.WorkBackground;
                    foreground = palette.WorkForeground;
                    border = Blend(background, foreground, AppColors.BorderBlendAmount);
                    kind = ScheduleExportCellKind.Work;
                    break;
                }
                case AssignmentStatus.DayOff:
                    cellText = text["StatusDayOff"];
                    displayText = cellText;
                    background = palette.DayOffBackground;
                    foreground = palette.DayOffForeground;
                    border = Blend(background, foreground, AppColors.BorderBlendAmount);
                    kind = ScheduleExportCellKind.DayOff;
                    break;
                case AssignmentStatus.Vacation:
                    cellText = text["StatusVacation"];
                    displayText = cellText;
                    background = palette.VacationBackground;
                    foreground = palette.VacationForeground;
                    border = Blend(background, foreground, AppColors.BorderBlendAmount);
                    kind = ScheduleExportCellKind.Vacation;
                    break;
                case AssignmentStatus.SickLeave:
                    cellText = text["StatusSickLeave"];
                    displayText = cellText;
                    background = palette.SickLeaveBackground;
                    foreground = palette.SickLeaveForeground;
                    border = Blend(background, foreground, AppColors.BorderBlendAmount);
                    kind = ScheduleExportCellKind.SickLeave;
                    break;
            }
        }

        var hasConflict = conflicts.Count > 0;
        if (hasConflict)
        {
            cellText = "⚠ " + cellText;
            displayText = string.IsNullOrEmpty(displayText) ? "⚠" : "⚠\n" + displayText;
            border = palette.ConflictColor;
            if (assignment is null || !ScheduleTimeRules.IsValidAssignment(assignment))
            {
                foreground = palette.ConflictColor;
            }
        }

        if (string.IsNullOrEmpty(background))
        {
            background = pageBackground;
        }

        return new ScheduleExportCell(
            cellText.TrimEnd(),
            displayText.TrimEnd(),
            kind,
            hasConflict,
            background,
            foreground,
            border
        );
    }

    private static List<ScheduleExportLegendItem> BuildLegend(
        ExportPalette palette,
        ScheduleExportText text,
        string gridBorder,
        bool showShiftTime,
        bool showShiftDuration
    )
    {
        var includesTime = showShiftTime || !showShiftDuration;
        var workSampleLines = new List<string>(3);
        if (includesTime)
        {
            workSampleLines.Add("09:00");
            workSampleLines.Add("18:00");
        }

        if (showShiftDuration)
        {
            workSampleLines.Add(text.FormatDurationCompact(9 * 60));
        }

        return
        [
            new ScheduleExportLegendItem(
                text["StatusWork"],
                text["ExportLegendWorkDescription"],
                string.Join("\n", workSampleLines),
                palette.WorkBackground,
                palette.WorkForeground,
                Blend(palette.WorkBackground, palette.WorkForeground, AppColors.BorderBlendAmount),
                false
            ),
            new ScheduleExportLegendItem(
                text["StatusDayOff"],
                text["ExportLegendDayOffDescription"],
                text["StatusDayOff"],
                palette.DayOffBackground,
                palette.DayOffForeground,
                Blend(palette.DayOffBackground, palette.DayOffForeground, AppColors.BorderBlendAmount),
                false
            ),
            new ScheduleExportLegendItem(
                text["StatusVacation"],
                text["ExportLegendVacationDescription"],
                text["StatusVacation"],
                palette.VacationBackground,
                palette.VacationForeground,
                Blend(palette.VacationBackground, palette.VacationForeground, AppColors.BorderBlendAmount),
                false
            ),
            new ScheduleExportLegendItem(
                text["StatusSickLeave"],
                text["ExportLegendSickLeaveDescription"],
                text["StatusSickLeave"],
                palette.SickLeaveBackground,
                palette.SickLeaveForeground,
                Blend(palette.SickLeaveBackground, palette.SickLeaveForeground, AppColors.BorderBlendAmount),
                false
            ),
            new ScheduleExportLegendItem(
                text["ExportLegendEmptyTitle"],
                text["ExportLegendEmptyDescription"],
                string.Empty,
                palette.EmptyBackground,
                AppColors.LightEmptyForeground,
                gridBorder,
                false
            ),
            new ScheduleExportLegendItem(
                text["ExportLegendConflictTitle"],
                text["ExportLegendConflictDescription"],
                "⚠",
                palette.EmptyBackground,
                palette.ConflictColor,
                palette.ConflictColor,
                true
            ),
        ];
    }

    private static List<ScheduleExportWarning> BuildWarnings(ScheduleVersionView view, ScheduleExportText text)
    {
        var warnings = new List<ScheduleExportWarning>();
        if (view.Status == ScheduleVersionStatus.Draft)
        {
            warnings.Add(new ScheduleExportWarning(text["ExportWarningDraft"]));
        }
        else if (view.Status == ScheduleVersionStatus.Archived)
        {
            warnings.Add(
                new ScheduleExportWarning(text[view.IsRejected ? "ExportWarningRejected" : "ExportWarningArchived"])
            );
        }
        else if (view.Status == ScheduleVersionStatus.Approved && view.ApprovedWithViolations)
        {
            warnings.Add(
                new ScheduleExportWarning(
                    text.Format("ExportWarningApprovedWithViolationsFormat", view.ApprovedConflictCount)
                )
            );
        }

        if (view.IsContextStale)
        {
            warnings.Add(new ScheduleExportWarning(text["ExportWarningContextStale"]));
        }

        return warnings;
    }

    private static ScheduleExportLabels BuildLabels(ScheduleExportText text)
    {
        return new ScheduleExportLabels(
            text["ExportSheetSchedule"],
            text["ExportSheetLegend"],
            text["ExportSheetTotals"],
            text["ExportSheetConflicts"],
            text["ExportEmployeeColumn"],
            text["ExportLegendTitle"],
            text["ExportLegendSampleColumn"],
            text["ExportLegendNameColumn"],
            text["ExportLegendDescriptionColumn"],
            text["ExportLegendNote"],
            text["ExportTotalsTitle"],
            text["ExportTotalsEmployeeColumn"],
            text["ExportTotalsPositionColumn"],
            text["ExportTotalsWorkHoursColumn"],
            text["ExportTotalsShiftsColumn"],
            text["ExportTotalsNightHoursColumn"],
            text["ExportTotalsTotalRow"],
            text["ExportConflictsTitle"],
            text["ExportConflictsSection"],
            text["ExportConflictEmployeeColumn"],
            text["ExportConflictDateColumn"],
            text["ExportConflictDescriptionColumn"],
            text["ExportNoConflicts"],
            text["ExportWarningsSection"],
            text["ExportNoWarnings"],
            text["ExportPageFooterFormat"]
        );
    }

    private static string Blend(string backgroundHex, string foregroundHex, double amount)
    {
        if (!TryParseColor(backgroundHex, out var background) || !TryParseColor(foregroundHex, out var foreground))
        {
            return backgroundHex;
        }

        var red = (byte)Math.Round(background.R + (foreground.R - background.R) * amount);
        var green = (byte)Math.Round(background.G + (foreground.G - background.G) * amount);
        var blue = (byte)Math.Round(background.B + (foreground.B - background.B) * amount);
        return $"#{red:X2}{green:X2}{blue:X2}";
    }

    private static bool TryParseColor(string? hex, out (byte R, byte G, byte B) color)
    {
        color = default;
        if (!AppearanceSettingsPolicy.TryNormalizeColor(hex, out var normalized))
        {
            return false;
        }

        color = (
            byte.Parse(normalized.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(normalized.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber),
            byte.Parse(normalized.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber)
        );
        return true;
    }
}
