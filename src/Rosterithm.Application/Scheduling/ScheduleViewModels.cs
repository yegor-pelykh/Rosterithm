using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public sealed record VersionSummary(
    Guid Id,
    int Number,
    ScheduleVersionStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ApprovedAtUtc,
    bool ApprovedWithViolations,
    int ApprovedConflictCount,
    bool IsProposal = false,
    bool HasCalculationReport = false,
    DateTimeOffset? ArchivedAtUtc = null,
    string? ArchivedReason = null,
    bool IsContextStale = false
)
{
    public bool IsActive => Status == ScheduleVersionStatus.Approved;
    public bool IsArchived => Status == ScheduleVersionStatus.Archived;
    public bool IsRejected => Status == ScheduleVersionStatus.Archived && ArchivedReason == "rejected";
}

public sealed record PeriodSummary(Guid Id, int Year, int Month, IReadOnlyList<VersionSummary> Versions)
{
    public VersionSummary? ActiveVersion => Versions.FirstOrDefault(v => v.Status == ScheduleVersionStatus.Approved);
    public VersionSummary? DraftVersion => Versions.FirstOrDefault(v => v.Status == ScheduleVersionStatus.Draft);
    public VersionSummary? LatestVersion => Versions.OrderByDescending(v => v.Number).FirstOrDefault();
}

public sealed record ScheduleVersionView(
    Guid PeriodId,
    int Year,
    int Month,
    Guid VersionId,
    int VersionNumber,
    ScheduleVersionStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ApprovedAtUtc,
    bool ApprovedWithViolations,
    int ApprovedConflictCount,
    PeriodParameters Parameters,
    IReadOnlyList<VersionEmployee> Roster,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> Assignments,
    IReadOnlyList<ScheduleConflict> Conflicts,
    IReadOnlyDictionary<Guid, EmployeeScheduleMetrics> Metrics,
    PlanningConfig Config,
    SolverReport? CalculationReport,
    bool IsProposal,
    DateTimeOffset? ArchivedAtUtc = null,
    string? ArchivedReason = null,
    Guid? ContextVersionId = null,
    string? ContextFingerprint = null,
    int? ContextSourceYear = null,
    int? ContextSourceMonth = null,
    int? ContextSourceVersionNumber = null,
    bool IsContextStale = false
)
{
    public bool IsEditable => Status is ScheduleVersionStatus.Draft or ScheduleVersionStatus.Approved;
    public bool IsActive => Status == ScheduleVersionStatus.Approved;
    public bool IsArchived => Status == ScheduleVersionStatus.Archived;
    public bool IsRejected => IsArchived && ArchivedReason == "rejected";
}

public sealed record RosterUpdate(Guid EmployeeId, DateOnly AvailableFrom, DateOnly AvailableTo);

public sealed record RosterEdit(
    IReadOnlyList<Guid> AddEmployeeIds,
    IReadOnlyList<Guid> RemoveEmployeeIds,
    IReadOnlyList<RosterUpdate> Updates,
    bool RefreshSnapshotFromEmployees
)
{
    public static RosterEdit Empty { get; } = new([], [], [], false);
}

/// <summary>
/// Area of a partial or full regeneration. Null or empty employee list means all employees;
/// null dates mean the full period. Cells outside the area stay fixed, including empty cells.
/// </summary>
public sealed record RegenerationArea(
    IReadOnlyList<Guid>? EmployeeIds = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null
)
{
    public static readonly RegenerationArea Full = new();

    public bool IncludesEmployee(Guid employeeId) =>
        EmployeeIds is null || EmployeeIds.Count == 0 || EmployeeIds.Contains(employeeId);

    public bool IncludesDate(DateOnly date) =>
        (FromDate is null || date >= FromDate.Value) && (ToDate is null || date <= ToDate.Value);

    public bool IsLoose(Guid employeeId, DateOnly date) => IncludesEmployee(employeeId) && IncludesDate(date);
}

public sealed record BoundaryConflict(
    Guid EmployeeId,
    string EmployeeDisplayName,
    DateOnly Date,
    int EndMinuteAfterMidnight
);

public sealed record RegenerationRequest(bool FullMonth, IReadOnlyList<Guid> EmployeeIds, int FromDay, int ToDay)
{
    public RegenerationArea ToArea(int year, int month)
    {
        var lastDay = ScheduleValidator.GetDaysInPeriod(year, month);
        if (FullMonth)
        {
            return RegenerationArea.Full;
        }

        var from = Math.Clamp(FromDay, 1, lastDay);
        var to = Math.Clamp(ToDay, 1, lastDay);
        if (from > to)
        {
            (from, to) = (to, from);
        }

        return new RegenerationArea(
            EmployeeIds.Distinct().ToArray(),
            new DateOnly(year, month, from),
            new DateOnly(year, month, to)
        );
    }
}
