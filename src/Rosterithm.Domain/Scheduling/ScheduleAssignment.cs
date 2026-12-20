namespace Rosterithm.Domain.Scheduling;

public sealed record ScheduleAssignment(AssignmentStatus Status, int? StartMinute = null, int? DurationMinutes = null)
{
    public bool IsWork => Status == AssignmentStatus.Work;

    public static ScheduleAssignment Work(int startMinute, int durationMinutes)
    {
        return new ScheduleAssignment(AssignmentStatus.Work, startMinute, durationMinutes);
    }

    public static ScheduleAssignment NonWorking(AssignmentStatus status)
    {
        if (status == AssignmentStatus.Work)
        {
            throw new ArgumentException("Work status requires an interval.", nameof(status));
        }

        return new ScheduleAssignment(status);
    }
}

public static class ScheduleTimeRules
{
    public const int StepMinutes = 30;
    public const int MinutesPerDay = 1440;
    public const int TechnicalMaxShiftMinutes = 1440;

    public static bool IsAligned(int minutes) => minutes % StepMinutes == 0;

    public static bool IsValidStartMinute(int minute) => minute >= 0 && minute < MinutesPerDay && IsAligned(minute);

    public static bool IsValidDurationMinutes(int minutes) =>
        minutes >= StepMinutes && minutes <= TechnicalMaxShiftMinutes && IsAligned(minutes);

    public static bool CrossesIntoNextDay(int startMinute, int durationMinutes) =>
        startMinute + durationMinutes > MinutesPerDay;

    public static int GetEndMinuteOfDay(int startMinute, int durationMinutes)
    {
        var end = startMinute + durationMinutes;
        return end == MinutesPerDay ? MinutesPerDay : end % MinutesPerDay;
    }

    public static bool IsValidAssignment(ScheduleAssignment? assignment)
    {
        if (assignment is null)
        {
            return true;
        }

        if (assignment.Status == AssignmentStatus.Work)
        {
            return assignment.StartMinute is int start
                && assignment.DurationMinutes is int duration
                && IsValidStartMinute(start)
                && IsValidDurationMinutes(duration);
        }

        return Enum.IsDefined(assignment.Status)
            && assignment.StartMinute is null
            && assignment.DurationMinutes is null;
    }
}
