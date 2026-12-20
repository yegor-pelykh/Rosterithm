using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public sealed class AiCommandContext
{
    public required Guid PeriodId { get; init; }
    public required Guid VersionId { get; init; }
    public required int Year { get; init; }
    public required int Month { get; init; }
    public required string CollectiveName { get; init; }
    public required IReadOnlyList<Employee> Employees { get; init; }
    public required PlanningConfig CurrentConfig { get; init; }
    public required DateOnly Today { get; init; }
    public required ScheduleVersionView Version { get; init; }
}

public sealed class AiRawCommand
{
    public List<AiRawAssignmentEdit>? AssignmentEdits { get; set; }
    public AiRawArea? Area { get; set; }
    public bool? Regenerate { get; set; }
    public AiRawRules? Rules { get; set; }
    public AiRawDemand? Demand { get; set; }
    public List<AiRawPosition>? Positions { get; set; }
    public List<AiRawPreference>? Preferences { get; set; }
    public List<AiRawCycle>? Cycles { get; set; }
    public List<AiRawJointRule>? JointRules { get; set; }
    public AiRawNightWindow? NightWindow { get; set; }
    public List<AiRawClarification>? Clarifications { get; set; }
    public List<string>? Unsupported { get; set; }
}

public sealed class AiRawAssignmentEdit
{
    public string? Employee { get; set; }
    public string? Date { get; set; }
    public string? ToDate { get; set; }
    public string? Action { get; set; }
    public string? Status { get; set; }
    public string? Start { get; set; }
    public string? End { get; set; }
}

public sealed class AiRawArea
{
    public List<string>? Employees { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
}

public sealed record AiAssignmentEdit(Guid EmployeeId, DateOnly Date, ScheduleAssignment? Assignment);

public sealed record AiCommandPlan(
    Guid PeriodId,
    Guid VersionId,
    int Year,
    int Month,
    IReadOnlyList<AiAssignmentEdit> AssignmentEdits,
    PlanningConfig ProposedConfig,
    bool RulesChanged,
    RegenerationArea? Area,
    bool Regenerate,
    IReadOnlyList<AiEmployeeRef> Roster,
    string SourceFingerprint = ""
);

public sealed record AiCommandResult(
    AiCommandPlan? Plan,
    IReadOnlyList<AiClarification> Clarifications,
    IReadOnlyList<string> Unsupported,
    string RawJson
)
{
    public bool CanApply => Plan is not null && Clarifications.Count == 0 && Unsupported.Count == 0;
}

public sealed record AiCommandApplyOutcome(
    Guid PeriodId,
    Guid VersionId,
    bool RulesRegeneratedProposal,
    OptimizationStatus? CalculationStatus,
    SolverReport? Report,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    int AppliedAssignmentEdits,
    ScheduleOptimizationRequest? Request = null,
    string? SourceText = null,
    bool? AssignmentsChanged = null,
    bool ConfigurationChanged = false
);

public interface IScheduleCommandInterpreter
{
    Task<AiCommandResult> InterpretAsync(
        AiCommandContext context,
        string userText,
        CancellationToken cancellationToken = default
    );
}
