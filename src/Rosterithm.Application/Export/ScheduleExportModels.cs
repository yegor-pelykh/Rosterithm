namespace Rosterithm.Application.Export;

public enum ScheduleExportCellKind
{
    Empty,
    Work,
    DayOff,
    Vacation,
    SickLeave,
}

public sealed record ScheduleExportDay(int Day, string Weekday, bool IsWeekend);

public sealed record ScheduleExportCell(
    string Text,
    string DisplayText,
    ScheduleExportCellKind Kind,
    bool HasConflict,
    string Background,
    string Foreground,
    string Border
);

public sealed record ScheduleExportEmployee(
    Guid EmployeeId,
    string Name,
    string Position,
    IReadOnlyList<ScheduleExportCell> Cells,
    int WorkMinutes,
    int ShiftCount,
    int NightMinutes,
    string WorkHoursText,
    string ShiftsText,
    string NightHoursText
);

public sealed record ScheduleExportLegendItem(
    string Title,
    string Description,
    string SampleText,
    string Background,
    string Foreground,
    string Border,
    bool HasConflict
);

public sealed record ScheduleExportConflict(string EmployeeName, string DateText, string Description);

public sealed record ScheduleExportWarning(string Text);

public sealed record ScheduleExportTotals(string WorkHoursText, string ShiftsText, string NightHoursText);

public sealed record ScheduleExportLabels(
    string SheetSchedule,
    string SheetLegend,
    string SheetTotals,
    string SheetConflicts,
    string EmployeeColumn,
    string LegendTitle,
    string LegendSampleColumn,
    string LegendNameColumn,
    string LegendDescriptionColumn,
    string LegendNote,
    string TotalsTitle,
    string TotalsEmployeeColumn,
    string TotalsPositionColumn,
    string TotalsWorkHoursColumn,
    string TotalsShiftsColumn,
    string TotalsNightHoursColumn,
    string TotalsTotalRow,
    string ConflictsTitle,
    string ConflictsSection,
    string ConflictEmployeeColumn,
    string ConflictDateColumn,
    string ConflictDescriptionColumn,
    string NoConflicts,
    string WarningsSection,
    string NoWarnings,
    string PageFooterFormat
);

public sealed record ScheduleExportDocument(
    int Year,
    int Month,
    string Title,
    bool ShowPosition,
    bool HighlightWeekends,
    IReadOnlyList<ScheduleExportDay> Days,
    IReadOnlyList<ScheduleExportEmployee> Employees,
    IReadOnlyList<ScheduleExportLegendItem> Legend,
    IReadOnlyList<ScheduleExportConflict> Conflicts,
    IReadOnlyList<ScheduleExportWarning> Warnings,
    ScheduleExportTotals Totals,
    ScheduleExportLabels Labels,
    string PageBackground,
    string PrimaryText,
    string SecondaryText,
    string HeaderBackground,
    string HeaderWeekendBackground,
    string GridBorder,
    string ConflictColor
);
