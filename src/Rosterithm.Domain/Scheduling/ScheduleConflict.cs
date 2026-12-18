namespace Rosterithm.Domain.Scheduling;

public enum ScheduleConflictCode
{
    InvalidInterval,
    ExceedsMaxShift,
    UnavailableDate,
    OverlapsAbsence,
    OverlappingShifts,
}

public sealed record ScheduleConflict(
    ScheduleConflictCode Code,
    Guid EmployeeId,
    DateOnly Date,
    DateOnly? OtherDate = null,
    int? ValueMinutes = null,
    int? LimitMinutes = null,
    AssignmentStatus? OtherStatus = null
);

public sealed record EmployeeScheduleMetrics(int WorkMinutesInPeriod, int ShiftCount, int NightMinutesInPeriod);
