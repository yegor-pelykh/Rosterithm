using Rosterithm.Domain.Employees;

namespace Rosterithm.Application.AI;

public enum FailureAnalysisSourceKind
{
    ManualCalculation,
    DescriptionGeneration,
    TextCommand,
}

public sealed record FailureAnalysisSourceContext(
    string? CollectiveName,
    IReadOnlyList<Employee> CollectiveEmployees,
    string? UserText,
    FailureAnalysisSourceKind SourceKind
)
{
    public static readonly FailureAnalysisSourceContext Empty = new(
        null,
        [],
        null,
        FailureAnalysisSourceKind.ManualCalculation
    );
}

public sealed record FailureAnalysisCause(string Title, string Explanation, string Evidence);

public sealed record FailureAnalysisSuggestion(string Title, string Explanation, string Effect, bool Recommended);

public sealed record FailureAnalysisResult(
    string Summary,
    IReadOnlyList<FailureAnalysisCause> Causes,
    IReadOnlyList<FailureAnalysisSuggestion> Suggestions
);

public sealed record FailureAnalysisWriteRequest(string Language, string FactualText);

public interface IFailureAnalysisWriter
{
    Task<FailureAnalysisResult> AnalyzeAsync(
        FailureAnalysisWriteRequest request,
        CancellationToken cancellationToken = default
    );
}
