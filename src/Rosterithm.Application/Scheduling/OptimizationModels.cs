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
    PlanningConfig Config,
    IReadOnlyList<VersionEmployee> Roster,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> ExistingAssignments,
    RegenerationArea? Area = null,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment>? SourceAssignments = null,
    ScheduleContext? Context = null
)
{
    public bool IsFullRegeneration =>
        Area is null
        || ((Area.EmployeeIds is null || Area.EmployeeIds.Count == 0) && Area.FromDate is null && Area.ToDate is null);
}

public enum SoftViolationCode
{
    HoursBelowMin,
    HoursAboveMax,
    DailyHoursBelowMin,
    DailyHoursAboveMax,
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

public enum InfeasibilityReasonCode
{
    EmptyRoster,
    AvailableBelowDemand,
    CycleLeavesBelowMinStaff,
    CycleForcesWorkAboveMaxStaff,
    CycleRequiresUnavailableWork,
    PositionRequirementExceedsRoster,
    TotalWorkCapacityExceeded,
    MinDailyHoursExceedsDemandWindow,
    MandatoryMinHoursUnattainable,
    MandatoryMinHoursExceedDemandCapacity,
    MandatoryMinDaysUnattainable,
    MandatoryMinDaysExceedDemandCapacity,
    MandatoryMaxDaysInsufficient,
    MandatoryMaxConsecutiveConflict,
    FixedAssignmentViolatesRule,
    RelaxationMakesFeasible,
}

public enum InfeasibilityRelaxation
{
    MandatoryHoursRules,
    MandatoryDailyHoursRules,
    MandatoryWorkDaysRules,
    MandatoryMaxConsecutiveRule,
    MandatoryRestRule,
    JointRules,
    Availability,
    Cycles,
    PositionRequirements,
    DemandMaxStaff,
    DemandMinStaff,
    DemandHours,
    FixedArea,
    FixedAbsences,
    PreviousContext,
}

public enum InfeasibilityParameterCode
{
    DemandGroup,
    DemandDay,
    RosterCount,
    MaxHoursPerEmployee,
    MinHoursPerEmployee,
    MaxHoursPerDay,
    MinHoursPerDay,
    MinDaysPerEmployee,
    MaxDaysPerEmployee,
    MaxConsecutiveDays,
    PositionRequirement,
    PositionStaffCount,
    CycleRule,
    AvailabilityRange,
    FixedAssignment,
    RuleLimit,
}

public sealed record InfeasibilityParameter(
    InfeasibilityParameterCode Code,
    DateOnly? Date = null,
    DateOnly? Date2 = null,
    string? Subject = null,
    int? First = null,
    int? Second = null,
    int? Third = null,
    int? Fourth = null,
    int? Fifth = null,
    PriorityLevel? Priority = null
);

public sealed record InfeasibilityReason(
    InfeasibilityReasonCode Code,
    DateOnly? Date = null,
    string? Subject = null,
    int? Required = null,
    int? Actual = null,
    int? Limit = null,
    int? Count = null,
    IReadOnlyList<InfeasibilityParameter>? Parameters = null,
    InfeasibilityRelaxation? Relaxation = null,
    DateOnly? Date2 = null
);

public enum VerificationFindingCode
{
    Understaffed,
    Overstaffed,
    PositionUnderstaffed,
    WorkOnUnavailableDate,
    WorkOnNonWorkingDay,
    WorkOnAbsence,
    WorkOutsideDemandHours,
    OverlappingShifts,
    HoursBelowMin,
    HoursAboveMax,
    DailyHoursBelowMin,
    DailyHoursAboveMax,
    WorkDaysBelowMin,
    WorkDaysAboveMax,
    MaxConsecutiveExceeded,
    RestBelowMin,
    CycleViolated,
    JointTogetherViolated,
    JointApartViolated,
    InvalidAssignment,
    FixationViolated,
    OverlapWithPriorShift,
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
    string? ErrorMessage = null,
    IReadOnlyList<InfeasibilityReason>? InfeasibilityReasons = null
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
    ScheduleVersionView? Version,
    ScheduleOptimizationRequest? Request = null
);

public sealed record ScheduleContextInfo(Guid? SourceVersionId, string? SourceFingerprint)
{
    public static readonly ScheduleContextInfo Empty = new(null, null);
}
