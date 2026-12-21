using System.Globalization;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.Export;

internal sealed class ScheduleExportText
{
    private readonly LocalizationService _localization;

    public ScheduleExportText(LocalizationService localization, string languageCode)
    {
        _localization = localization;
        LanguageCode = LocalizationService.NormalizeLanguageCode(languageCode);
        Culture = LocalizationService.ResolveCulture(LanguageCode);
    }

    public string LanguageCode { get; }

    public CultureInfo Culture { get; }

    public string this[string key] => _localization.GetString(key, Culture);

    public string Format(string key, params object?[] args) => _localization.Format(key, Culture, args);

    public static string FormatTime(int minuteOfDay)
    {
        if (minuteOfDay == ScheduleTimeRules.MinutesPerDay)
        {
            return "24:00";
        }

        var normalized = ((minuteOfDay % 1440) + 1440) % 1440;
        return $"{normalized / 60:00}:{normalized % 60:00}";
    }

    public string FormatDuration(int minutes)
    {
        var safe = Math.Max(0, minutes);
        var hours = safe / 60;
        var mins = safe % 60;
        if (hours > 0 && mins > 0)
        {
            return Format("DurationHoursMinutesFormat", hours, mins);
        }

        if (hours > 0)
        {
            return Format("DurationHoursFormat", hours);
        }

        return Format("DurationMinutesFormat", mins);
    }

    public string FormatDurationCompact(int minutes)
    {
        var safe = Math.Max(0, minutes);
        var hours = safe / 60d;
        var number = hours == Math.Floor(hours) ? ((int)hours).ToString(Culture) : hours.ToString("0.#", Culture);
        return Format("DurationHoursFormat", number);
    }

    public string FormatDate(DateOnly date) => date.ToString("d", Culture);

    public string FormatPeriodTitle(int year, int month)
    {
        var text = new DateTime(year, month, 1).ToString("MMMM yyyy", Culture);
        return text.Length == 0 ? text : char.ToUpper(text[0], Culture) + text[1..];
    }

    public string StatusText(AssignmentStatus status) =>
        status switch
        {
            AssignmentStatus.Work => this["StatusWork"],
            AssignmentStatus.DayOff => this["StatusDayOff"],
            AssignmentStatus.Vacation => this["StatusVacation"],
            AssignmentStatus.SickLeave => this["StatusSickLeave"],
            _ => status.ToString(),
        };

    public string VersionStatusText(ScheduleVersionView view)
    {
        if (view.Status == ScheduleVersionStatus.Draft)
        {
            return this["PeriodStatusDraft"];
        }

        if (view.Status == ScheduleVersionStatus.Approved)
        {
            return view.ApprovedWithViolations
                ? Format("PeriodStatusApprovedWithViolationsFormat", view.ApprovedConflictCount)
                : this["PeriodStatusApproved"];
        }

        if (view.IsRejected)
        {
            return this["PeriodStatusRejected"];
        }

        return this["PeriodStatusSuperseded"];
    }

    public string LocalizeConflictDescription(ScheduleConflict conflict)
    {
        return conflict.Code switch
        {
            ScheduleConflictCode.InvalidInterval => this["ConflictInvalidInterval"],
            ScheduleConflictCode.UnavailableDate => Format(
                "ConflictUnavailableDateFormat",
                FormatDate(conflict.OtherDate ?? conflict.Date)
            ),
            ScheduleConflictCode.OverlapsAbsence => Format(
                "ConflictOverlapsAbsenceFormat",
                StatusText(conflict.OtherStatus ?? AssignmentStatus.DayOff),
                FormatDate(conflict.OtherDate ?? conflict.Date)
            ),
            ScheduleConflictCode.OverlappingShifts => Format(
                "ConflictOverlappingShiftsFormat",
                FormatDate(conflict.OtherDate ?? conflict.Date)
            ),
            _ => conflict.Code.ToString(),
        };
    }

    public string LocalizeConflictLine(ScheduleConflict conflict, string? employeeDisplayName)
    {
        return Format(
            "ConflictLineFormat",
            employeeDisplayName ?? conflict.EmployeeId.ToString(),
            FormatDate(conflict.Date),
            LocalizeConflictDescription(conflict)
        );
    }
}
