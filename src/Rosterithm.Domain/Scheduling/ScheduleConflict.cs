namespace Rosterithm.Domain.Scheduling;

public enum ScheduleConflictCode
{
    InvalidInterval,
    UnavailableDate,
    OverlapsAbsence,
    OverlappingShifts,
}

public sealed record ScheduleConflict(
    ScheduleConflictCode Code,
    Guid EmployeeId,
    DateOnly Date,
    DateOnly? OtherDate = null,
    AssignmentStatus? OtherStatus = null
);

public sealed record EmployeeScheduleMetrics(int WorkMinutesInPeriod, int ShiftCount, int NightMinutesInPeriod);
