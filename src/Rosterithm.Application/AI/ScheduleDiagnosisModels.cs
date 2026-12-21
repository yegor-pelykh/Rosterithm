using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public sealed record ScheduleDiagnosisContext(
    ScheduleOptimizationRequest Request,
    SolverReport Report,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    string Language
);

public enum ScheduleDiagnosisSuggestionType
{
    SetRule,
    RemoveRule,
    SetDemandMinStaff,
    SetDemandMaxStaff,
    RemovePosition,
    RemoveCycle,
    RemoveJointRule,
    SetAvailability,
    FullRegeneration,
    Other,
}

public sealed record ScheduleDiagnosisCause(string Title, string Explanation);

public sealed record ScheduleDiagnosisSuggestionDraft(
    string Title,
    string Description,
    ScheduleDiagnosisSuggestionType Type,
    string? Target = null,
    string? Employee = null,
    string? SecondEmployee = null,
    string? Date = null,
    string? DateTo = null,
    double? Number = null
);

public sealed record ScheduleDiagnosisCandidate(
    IReadOnlyList<ScheduleDiagnosisCause> Causes,
    IReadOnlyList<ScheduleDiagnosisSuggestionDraft> Suggestions
);

public sealed record ScheduleDiagnosisSuggestion(string Title, string Description, bool ConfirmedByCalculation);

public sealed record ScheduleDiagnosisResult(
    bool Succeeded,
    IReadOnlyList<ScheduleDiagnosisCause> Causes,
    IReadOnlyList<ScheduleDiagnosisSuggestion> Suggestions,
    string FailureDetail = ""
);

public interface IScheduleDiagnosisInterpreter
{
    Task<ScheduleDiagnosisCandidate?> DiagnoseAsync(
        ScheduleDiagnosisContext context,
        CancellationToken cancellationToken = default
    );
}

public sealed record CommandHelpContext(
    string SourceText,
    string Summary,
    IReadOnlyList<string> Clarifications,
    IReadOnlyList<string> Unsupported,
    ScheduleOptimizationRequest? SnapshotRequest,
    string Language
);

public interface IScheduleCommandHelpInterpreter
{
    Task<ScheduleDiagnosisCandidate?> ExplainAsync(
        CommandHelpContext context,
        CancellationToken cancellationToken = default
    );
}
