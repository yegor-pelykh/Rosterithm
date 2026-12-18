using System.Globalization;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

internal static class ScheduleFormatting
{
    public static string FormatTime(int minuteOfDay)
    {
        var normalized = ((minuteOfDay % 1440) + 1440) % 1440;
        return $"{normalized / 60:00}:{normalized % 60:00}";
    }

    public static string FormatDuration(int minutes, LocalizationService localization)
    {
        var safe = Math.Max(0, minutes);
        var hours = safe / 60;
        var mins = safe % 60;
        if (hours > 0 && mins > 0)
        {
            return localization.Format("DurationHoursMinutesFormat", hours, mins);
        }

        if (hours > 0)
        {
            return localization.Format("DurationHoursFormat", hours);
        }

        return localization.Format("DurationMinutesFormat", mins);
    }

    public static string FormatDate(DateOnly date, CultureInfo culture) => date.ToString("d", culture);

    public static string FormatPeriodTitle(int year, int month, CultureInfo culture)
    {
        var text = new DateTime(year, month, 1).ToString("MMMM yyyy", culture);
        return text.Length == 0 ? text : char.ToUpper(text[0], culture) + text[1..];
    }

    public static string StatusText(AssignmentStatus status, LocalizationService localization) =>
        status switch
        {
            AssignmentStatus.Work => localization["StatusWork"],
            AssignmentStatus.DayOff => localization["StatusDayOff"],
            AssignmentStatus.Vacation => localization["StatusVacation"],
            AssignmentStatus.SickLeave => localization["StatusSickLeave"],
            _ => status.ToString(),
        };

    public static string LocalizeConflict(
        ScheduleConflict conflict,
        string? employeeDisplayName,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var date = FormatDate(conflict.Date, culture);
        var message = conflict.Code switch
        {
            ScheduleConflictCode.InvalidInterval => localization["ConflictInvalidInterval"],
            ScheduleConflictCode.ExceedsMaxShift => localization.Format(
                "ConflictExceedsMaxShiftFormat",
                FormatDuration(conflict.ValueMinutes ?? 0, localization),
                FormatDuration(conflict.LimitMinutes ?? 0, localization)
            ),
            ScheduleConflictCode.UnavailableDate => localization.Format(
                "ConflictUnavailableDateFormat",
                FormatDate(conflict.OtherDate ?? conflict.Date, culture)
            ),
            ScheduleConflictCode.OverlapsAbsence => localization.Format(
                "ConflictOverlapsAbsenceFormat",
                StatusText(conflict.OtherStatus ?? AssignmentStatus.DayOff, localization),
                FormatDate(conflict.OtherDate ?? conflict.Date, culture)
            ),
            ScheduleConflictCode.OverlappingShifts => localization.Format(
                "ConflictOverlappingShiftsFormat",
                FormatDate(conflict.OtherDate ?? conflict.Date, culture)
            ),
            _ => conflict.Code.ToString(),
        };

        return localization.Format(
            "ConflictLineFormat",
            employeeDisplayName ?? conflict.EmployeeId.ToString(),
            date,
            message
        );
    }
}
