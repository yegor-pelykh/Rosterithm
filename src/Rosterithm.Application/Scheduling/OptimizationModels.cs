using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public enum OptimizationStatus
{
    Optimal,
    Feasible,
    Infeasible,
    Unknown,
    Cancelled,
    Error,
}

/// <summary>
/// Cross-period context taken from the latest active/approved schedule of the previous period.
/// Absolute minutes use the same timeline as ScheduleValidator.ToAbsoluteMinutes.
/// </summary>
public sealed record ScheduleContext(
    Guid? SourceVersionId,
    string? SourceFingerprint,
    int? SourceYear,
    int? SourceMonth,
    int? SourceVersionNumber,
    IReadOnlyDictionary<Guid, int> PriorConsecutiveWorkDays,
    IReadOnlyDictionary<Guid, long> PriorLastShiftEndAbsolute,
    IReadOnlyDictionary<Guid, int> PriorSpillSlots
)
{
    public static readonly ScheduleContext Empty = new(
        null,
        null,
        null,
        null,
        null,
        new Dictionary<Guid, int>(),
        new Dictionary<Guid, long>(),
        new Dictionary<Guid, int>()
    );

    public bool HasSource => SourceVersionId is not null;
}

public sealed record ScheduleContextPreview(
    bool HasSource,
    int PreviousYear,
    int PreviousMonth,
    int? SourceYear,
    int? SourceMonth,
    int? SourceVersionNumber,
    Guid? SourceVersionId
);

public sealed record ScheduleOptimizationRequest(
    int Year,
    int Month,
    PeriodParameters Parameters,
    PlanningConfig Config,
    IReadOnlyList<VersionEmployee> Roster,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> ExistingAssignments,
    RegenerationArea? Area = null,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment>? SourceAssignments = null,
    ScheduleContext? Context = null
)
{
    /// <summary>True when every employee/date cell of the period is loose.</summary>
    public bool IsFullRegeneration =>
        Area is null
        || ((Area.EmployeeIds is null || Area.EmployeeIds.Count == 0) && Area.FromDate is null && Area.ToDate is null);
}

public enum SoftViolationCode
{
    HoursBelowMin,
    HoursAboveMax,
    WorkDaysBelowMin,
    WorkDaysAboveMax,
    MaxConsecutiveExceeded,
    RestBelowMin,
    JointTogetherViolated,
    JointApartViolated,
    PreferenceDayOff,
    PreferenceLatestStart,
    PreferenceAvoidNight,
}

public sealed record SoftViolation(
    SoftViolationCode Code,
    Guid? EmployeeId = null,
    Guid? RelatedEmployeeId = null,
    DateOnly? Date = null,
    int? Value = null,
    int? Limit = null,
    string? Position = null
);

public enum VerificationFindingCode
{
    Understaffed,
    Overstaffed,
    PositionUnderstaffed,
    WorkOnUnavailableDate,
    WorkOnNonWorkingDay,
    WorkOnAbsence,
    HoursBelowMin,
    HoursAboveMax,
    WorkDaysBelowMin,
    WorkDaysAboveMax,
    MaxConsecutiveExceeded,
    RestBelowMin,
    CycleViolated,
    JointTogetherViolated,
    JointApartViolated,
    InvalidAssignment,
    FixationViolated,
}

public sealed record VerificationFinding(
    VerificationFindingCode Code,
    Guid? EmployeeId = null,
    Guid? RelatedEmployeeId = null,
    DateOnly? Date = null,
    int? TimeSlot = null,
    int? Value = null,
    int? Limit = null,
    string? Position = null
);

public sealed record FairnessSummary(int HoursSpreadMinutes, int NightSpreadMinutes, int WeekendSpreadDays);

public sealed record SolverReport(
    OptimizationStatus Status,
    double Objective,
    double BestBound,
    double WallTimeSeconds,
    FairnessSummary? Fairness,
    IReadOnlyList<SoftViolation> SoftViolations,
    int HardViolationCount,
    string? ErrorMessage = null
);

public sealed record OptimizationResult(
    OptimizationStatus Status,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> WorkAssignments,
    double Objective,
    double BestBound,
    double WallTimeSeconds,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    FairnessSummary? Fairness,
    IReadOnlyList<SoftViolation> SoftViolations,
    string? ErrorMessage = null
);

public interface IScheduleOptimizer
{
    Task<OptimizationResult> OptimizeAsync(
        ScheduleOptimizationRequest request,
        CancellationToken cancellationToken = default
    );
}

public sealed record ScheduleCalculationResult(
    OptimizationStatus Status,
    SolverReport Report,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    ScheduleVersionView? Version
);

/// <summary>Stored context metadata for a proposal; null means no previous approved schedule was used.</summary>
public sealed record ScheduleContextInfo(Guid? SourceVersionId, string? SourceFingerprint, string? State)
{
    public static readonly ScheduleContextInfo Empty = new(null, null, "empty");
}
