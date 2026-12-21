using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public sealed class AiInterpretationContext
{
    public required int Year { get; init; }
    public required int Month { get; init; }
    public required string CollectiveName { get; init; }
    public required IReadOnlyList<Employee> Employees { get; init; }
    public required PlanningConfig BaseConfig { get; init; }
    public required DateOnly Today { get; init; }
}

public sealed class AiRawProposal
{
    public AiRawDemand? Demand { get; set; }
    public List<AiRawPosition>? Positions { get; set; }
    public AiRawRules? Rules { get; set; }
    public List<AiRawAbsence>? Absences { get; set; }
    public List<AiRawPreference>? Preferences { get; set; }
    public List<AiRawCycle>? Cycles { get; set; }
    public List<AiRawJointRule>? JointRules { get; set; }
    public AiRawNightWindow? NightWindow { get; set; }
    public List<AiRawClarification>? Clarifications { get; set; }
    public List<string>? Unsupported { get; set; }
}

public sealed class AiRawNightWindow
{
    public string? Start { get; set; }
    public string? End { get; set; }
}

public sealed class AiRawClarification
{
    public string? Question { get; set; }
    public List<string>? Options { get; set; }
}

public sealed class AiRawDemand
{
    public List<string>? WorkingDays { get; set; }
    public string? Start { get; set; }
    public string? End { get; set; }
    public int? MinStaff { get; set; }
    public int? MaxStaff { get; set; }
    public List<AiRawException>? Exceptions { get; set; }
    public List<AiRawWeekdayDemand>? WeekdayDemands { get; set; }
}

public sealed class AiRawWeekdayDemand
{
    public string? Day { get; set; }
    public string? Start { get; set; }
    public string? End { get; set; }
    public int? MinStaff { get; set; }
    public int? MaxStaff { get; set; }
}

public sealed class AiRawException
{
    public string? Date { get; set; }
    public bool? Working { get; set; }
    public string? Start { get; set; }
    public string? End { get; set; }
    public int? MinStaff { get; set; }
    public int? MaxStaff { get; set; }
}

public sealed class AiRawPosition
{
    public string? Position { get; set; }
    public int? Minimum { get; set; }
}

public sealed class AiRawRules
{
    public int? MaxConsecutiveDays { get; set; }
    public string? MaxConsecutivePriority { get; set; }
    public AiRawRest? MinRest { get; set; }
    public double? MinHours { get; set; }
    public double? MaxHours { get; set; }
    public string? HoursPriority { get; set; }
    public double? MinDailyHours { get; set; }
    public double? MaxDailyHours { get; set; }
    public string? DailyHoursPriority { get; set; }
    public int? MinDays { get; set; }
    public int? MaxDays { get; set; }
    public string? DaysPriority { get; set; }
    public bool? DistributeLoad { get; set; }
    public bool? DistributeNight { get; set; }
    public bool? DistributeWeekend { get; set; }
    public bool? MinimizeHours { get; set; }
}

public sealed class AiRawRest
{
    public double? Value { get; set; }
    public string? Unit { get; set; }
    public string? Priority { get; set; }
}

public sealed class AiRawAbsence
{
    public string? Employee { get; set; }
    public string? Status { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
}

public sealed class AiRawPreference
{
    public string? Employee { get; set; }
    public string? Type { get; set; }
    public string? Time { get; set; }
    public string? Date { get; set; }
    public string? Priority { get; set; }
}

public sealed class AiRawCycle
{
    public string? Employee { get; set; }
    public int? WorkDays { get; set; }
    public int? OffDays { get; set; }
    public string? AnchorDate { get; set; }
}

public sealed class AiRawJointRule
{
    public string? FirstEmployee { get; set; }
    public string? SecondEmployee { get; set; }
    public string? Type { get; set; }
    public string? Priority { get; set; }
}

public sealed record AiPlanAbsence(
    Guid EmployeeId,
    string EmployeeDisplayName,
    AssignmentStatus Status,
    DateOnly From,
    DateOnly To
);

public sealed record AiEmployeeRef(Guid Id, string DisplayName, string Position);

public sealed record AiInterpretedPlan(
    int Year,
    int Month,
    PlanningConfig Config,
    IReadOnlyList<AiPlanAbsence> Absences,
    IReadOnlyList<AiEmployeeRef> Roster
);

public sealed record AiClarification(string Code, string Detail = "", IReadOnlyList<string>? Options = null)
{
    public IReadOnlyList<string> ChoiceOptions => Options ?? [];
}

public sealed record AiInterpretationResult(
    AiInterpretedPlan? Plan,
    IReadOnlyList<AiClarification> Clarifications,
    IReadOnlyList<string> Unsupported,
    string RawJson,
    string? FailureDetail = null
)
{
    public bool CanConfirm => Plan is not null && Clarifications.Count == 0 && Unsupported.Count == 0;
}

public sealed record AiGenerationOutcome(
    Guid PeriodId,
    Guid VersionId,
    bool ProposalCreated,
    OptimizationStatus Status,
    SolverReport Report,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    ScheduleOptimizationRequest? Request = null,
    string? SourceText = null
);

public sealed record InferenceRequest(string SystemPrompt, string UserPrompt, string Grammar, int MaxTokens);

public sealed record InferenceResponse(string Text, string LoadedBackend, long ElapsedMilliseconds);

public enum InferenceEngineState
{
    NotConfigured,
    NotLoaded,
    Loading,
    WarmingUp,
    Ready,
    Failed,
}

public sealed record InferenceEngineStatus(InferenceEngineState State, string? Backend = null, string? Detail = null);

public enum AiInferenceErrorCode
{
    ModelNotConfigured,
    ModelNotFound,
    ModelLoadFailed,
    NativeLoadFailed,
    OutOfMemory,
    GenerationFailed,
    ContextOverflow,
}

public sealed class AiInferenceException : Exception
{
    public AiInferenceException(AiInferenceErrorCode code, string? detail = null, Exception? innerException = null)
        : base(detail is null ? code.ToString() : $"{code}: {detail}", innerException)
    {
        Code = code;
        Detail = detail;
    }

    public AiInferenceErrorCode Code { get; }

    public string? Detail { get; }
}

public interface IInferenceEngine
{
    InferenceEngineStatus Status { get; }

    event EventHandler<InferenceEngineStatus>? StatusChanged;

    Task EnsureLoadedAsync(CancellationToken cancellationToken = default);

    Task<InferenceResponse> GenerateAsync(InferenceRequest request, CancellationToken cancellationToken = default);
}

public interface IScheduleDescriptionInterpreter
{
    Task<AiInterpretationResult> InterpretAsync(
        AiInterpretationContext context,
        string userText,
        CancellationToken cancellationToken = default
    );
}
