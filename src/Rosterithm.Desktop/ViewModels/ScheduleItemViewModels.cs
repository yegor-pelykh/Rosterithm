using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record DayHeader(int Day, string Weekday, bool IsWeekend);

public sealed class ScheduleRowViewModel
{
    public ScheduleRowViewModel(
        Guid employeeId,
        string displayName,
        string position,
        string summary,
        IReadOnlyList<DayCellViewModel> cells,
        ICommand editCellCommand,
        bool isEditable
    )
    {
        EmployeeId = employeeId;
        DisplayName = displayName;
        Position = position;
        Summary = summary;
        Cells = cells;
        EditCellCommand = editCellCommand;
        IsEditable = isEditable;
    }

    public Guid EmployeeId { get; }

    public string DisplayName { get; }

    public string Position { get; }

    public string Summary { get; }

    public IReadOnlyList<DayCellViewModel> Cells { get; }

    public ICommand EditCellCommand { get; }

    public bool IsEditable { get; }
}

public sealed class SchedulePalette
{
    private SchedulePalette(
        Brush workBackground,
        Brush workForeground,
        Brush workBorder,
        Brush dayOffBackground,
        Brush dayOffForeground,
        Brush dayOffBorder,
        Brush vacationBackground,
        Brush vacationForeground,
        Brush vacationBorder,
        Brush sickBackground,
        Brush sickForeground,
        Brush sickBorder,
        Brush emptyBackground,
        Brush emptyWeekendBackground,
        Brush emptyForeground,
        Brush conflict,
        bool highlightWeekends
    )
    {
        WorkBackground = workBackground;
        WorkForeground = workForeground;
        WorkBorder = workBorder;
        DayOffBackground = dayOffBackground;
        DayOffForeground = dayOffForeground;
        DayOffBorder = dayOffBorder;
        VacationBackground = vacationBackground;
        VacationForeground = vacationForeground;
        VacationBorder = vacationBorder;
        SickBackground = sickBackground;
        SickForeground = sickForeground;
        SickBorder = sickBorder;
        EmptyBackground = emptyBackground;
        EmptyWeekendBackground = emptyWeekendBackground;
        EmptyForeground = emptyForeground;
        Conflict = conflict;
        HighlightWeekends = highlightWeekends;
        Transparent = Brushes.Transparent;
    }

    public static SchedulePalette Create(AppearanceSettings? appearance)
    {
        var value = AppearanceSettingsPolicy.Normalize(appearance);
        var workBg = Parse(value.WorkBackground);
        var workFg = Parse(value.WorkForeground);
        var dayOffBg = Parse(value.DayOffBackground);
        var dayOffFg = Parse(value.DayOffForeground);
        var vacationBg = Parse(value.VacationBackground);
        var vacationFg = Parse(value.VacationForeground);
        var sickBg = Parse(value.SickLeaveBackground);
        var sickFg = Parse(value.SickLeaveForeground);
        var emptyBg = Parse(value.EmptyBackground);
        var emptyWeekendBg = Parse(value.EmptyWeekendBackground);
        var emptyFg = Parse(
            value.Theme == AppTheme.Dark ? AppColors.DarkEmptyForeground : AppColors.LightEmptyForeground
        );
        var conflict = Parse(value.ConflictColor);

        return new SchedulePalette(
            Brush(workBg),
            Brush(workFg),
            Border(workBg, workFg),
            Brush(dayOffBg),
            Brush(dayOffFg),
            Border(dayOffBg, dayOffFg),
            Brush(vacationBg),
            Brush(vacationFg),
            Border(vacationBg, vacationFg),
            Brush(sickBg),
            Brush(sickFg),
            Border(sickBg, sickFg),
            Brush(emptyBg),
            Brush(emptyWeekendBg),
            Brush(emptyFg),
            Brush(conflict),
            value.HighlightWeekends
        );
    }

    public Brush WorkBackground { get; }

    public Brush WorkForeground { get; }

    public Brush WorkBorder { get; }

    public Brush DayOffBackground { get; }

    public Brush DayOffForeground { get; }

    public Brush DayOffBorder { get; }

    public Brush VacationBackground { get; }

    public Brush VacationForeground { get; }

    public Brush VacationBorder { get; }

    public Brush SickBackground { get; }

    public Brush SickForeground { get; }

    public Brush SickBorder { get; }

    public Brush EmptyBackground { get; }

    public Brush EmptyWeekendBackground { get; }

    public Brush EmptyForeground { get; }

    public Brush Conflict { get; }

    public bool HighlightWeekends { get; }

    public Brush Transparent { get; }

    private static Color Parse(string hex) =>
        AppThemeService.TryParseColor(hex, out var color) ? color : Colors.Transparent;

    private static Brush Brush(Color color) => AppThemeService.CreateBrush(color);

    private static Brush Border(Color background, Color foreground) =>
        Brush(Blend(background, foreground, AppColors.BorderBlendAmount));

    private static Color Blend(Color first, Color second, double amount) =>
        Color.FromRgb(
            (byte)Math.Round(first.R + (second.R - first.R) * amount),
            (byte)Math.Round(first.G + (second.G - first.G) * amount),
            (byte)Math.Round(first.B + (second.B - first.B) * amount)
        );
}

public sealed class DayCellViewModel
{
    public DayCellViewModel(
        Guid employeeId,
        string employeeDisplayName,
        DateOnly date,
        ScheduleAssignment? assignment,
        IReadOnlyList<ScheduleConflict> conflicts,
        LocalizationService localization,
        bool showShiftTime,
        bool showShiftDuration,
        bool isWeekend,
        SchedulePalette palette,
        double fontSize
    )
    {
        EmployeeId = employeeId;
        EmployeeDisplayName = employeeDisplayName;
        Date = date;
        Assignment = assignment;
        FontSize = fontSize;

        var text = string.Empty;
        var tooltip = string.Empty;
        Brush background =
            isWeekend && palette.HighlightWeekends ? palette.EmptyWeekendBackground : palette.EmptyBackground;
        Brush foreground = palette.EmptyForeground;
        Brush border = palette.Transparent;

        if (assignment is not null && ScheduleTimeRules.IsValidAssignment(assignment))
        {
            switch (assignment.Status)
            {
                case AssignmentStatus.Work
                    when assignment.StartMinute is int start && assignment.DurationMinutes is int duration:
                {
                    var endAbsolute = start + duration;
                    var endMinute = ScheduleTimeRules.GetEndMinuteOfDay(start, duration);
                    var nextDay = ScheduleTimeRules.CrossesIntoNextDay(start, duration);
                    var range = $"{ScheduleFormatting.FormatTime(start)}-{ScheduleFormatting.FormatTime(endMinute)}";
                    var timeText = nextDay ? $"{range} {localization["CellNextDaySuffix"]}" : range;
                    var durationText = ScheduleFormatting.FormatDuration(duration, localization);
                    var lines = new List<string>(2);
                    if (showShiftTime)
                    {
                        lines.Add(timeText);
                    }

                    if (showShiftDuration)
                    {
                        lines.Add(durationText);
                    }

                    if (lines.Count == 0)
                    {
                        lines.Add(timeText);
                    }

                    text = string.Join(Environment.NewLine, lines);
                    tooltip = $"{range} · {durationText}";
                    if (nextDay)
                    {
                        var endDate = date.AddDays(endAbsolute / ScheduleTimeRules.MinutesPerDay);
                        tooltip +=
                            Environment.NewLine
                            + localization.Format(
                                "TooltipEndFormat",
                                $"{ScheduleFormatting.FormatDate(endDate, localization.Culture)} {ScheduleFormatting.FormatTime(endMinute)}"
                            );
                    }

                    background = palette.WorkBackground;
                    foreground = palette.WorkForeground;
                    border = palette.WorkBorder;
                    break;
                }
                case AssignmentStatus.DayOff:
                    text = localization["StatusDayOff"];
                    tooltip = text;
                    background = palette.DayOffBackground;
                    foreground = palette.DayOffForeground;
                    border = palette.DayOffBorder;
                    break;
                case AssignmentStatus.Vacation:
                    text = localization["StatusVacation"];
                    tooltip = text;
                    background = palette.VacationBackground;
                    foreground = palette.VacationForeground;
                    border = palette.VacationBorder;
                    break;
                case AssignmentStatus.SickLeave:
                    text = localization["StatusSickLeave"];
                    tooltip = text;
                    background = palette.SickBackground;
                    foreground = palette.SickForeground;
                    border = palette.SickBorder;
                    break;
            }
        }

        if (conflicts.Count > 0)
        {
            HasConflict = true;
            text = "⚠ " + text;
            border = palette.Conflict;
            BorderThickness = new Thickness(AppMetrics.ScheduleConflictBorderThickness);
            if (assignment is null || !ScheduleTimeRules.IsValidAssignment(assignment))
            {
                foreground = palette.Conflict;
            }

            var messages = conflicts
                .Select(conflict => ScheduleFormatting.LocalizeConflict(conflict, employeeDisplayName, localization))
                .ToArray();
            tooltip = string.IsNullOrEmpty(tooltip)
                ? string.Join(Environment.NewLine, messages)
                : tooltip + Environment.NewLine + string.Join(Environment.NewLine, messages);
        }
        else
        {
            BorderThickness = new Thickness(AppMetrics.ScheduleCellBorderThickness);
        }

        Text = text;
        ToolTipText = tooltip;
        Background = background;
        Foreground = foreground;
        BorderBrush = border;
    }

    public Guid EmployeeId { get; }

    public string EmployeeDisplayName { get; }

    public DateOnly Date { get; }

    public ScheduleAssignment? Assignment { get; }

    public double FontSize { get; }

    public bool HasConflict { get; }

    public string Text { get; }

    public string ToolTipText { get; }

    public Brush Background { get; }

    public Brush Foreground { get; }

    public Brush BorderBrush { get; }

    public Thickness BorderThickness { get; }
}

public sealed class PeriodItemViewModel
{
    public PeriodItemViewModel(PeriodSummary summary, LocalizationService localization)
    {
        Id = summary.Id;
        Year = summary.Year;
        Month = summary.Month;
        Title = ScheduleFormatting.FormatPeriodTitle(summary.Year, summary.Month, localization.Culture);
        HasDraft = summary.DraftVersion is not null;
        var displayVersion = summary.ActiveVersion ?? summary.LatestVersion;
        StatusText = displayVersion is null
            ? localization["PeriodStatusDraft"]
            : VersionStatusText(displayVersion, localization);
        Versions = summary.Versions;
    }

    public static string VersionStatusText(VersionSummary version, LocalizationService localization)
    {
        return version.Status switch
        {
            ScheduleVersionStatus.Draft => localization["PeriodStatusDraft"],
            ScheduleVersionStatus.Approved => version.ApprovedWithViolations
                ? localization.Format("PeriodStatusApprovedWithViolationsFormat", version.ApprovedConflictCount)
                : localization["PeriodStatusApproved"],
            _ => version.ArchivedReason == "rejected"
                ? localization["PeriodStatusRejected"]
                : localization["PeriodStatusSuperseded"],
        };
    }

    public Guid Id { get; }

    public int Year { get; }

    public int Month { get; }

    public string Title { get; }

    public string StatusText { get; }

    public bool HasDraft { get; }

    public IReadOnlyList<VersionSummary> Versions { get; }
}

public sealed class VersionItemViewModel
{
    public VersionItemViewModel(VersionSummary summary, LocalizationService localization)
    {
        Id = summary.Id;
        Number = summary.Number;
        Status = summary.Status;
        IsActive = summary.Status == ScheduleVersionStatus.Approved;
        IsArchived = summary.Status == ScheduleVersionStatus.Archived;
        IsDraft = summary.Status == ScheduleVersionStatus.Draft;
        HasDraft = IsDraft;
        ArchivedReason = summary.ArchivedReason;
        DisplayText = localization.Format(
            "VersionItemFormat",
            summary.Number,
            PeriodItemViewModel.VersionStatusText(summary, localization)
        );
    }

    public Guid Id { get; }

    public int Number { get; }

    public ScheduleVersionStatus Status { get; }

    public bool HasDraft { get; }

    public bool IsActive { get; }

    public bool IsArchived { get; }

    public bool IsDraft { get; }

    public string? ArchivedReason { get; }

    public string DisplayText { get; }

    public override string ToString() => DisplayText;
}
