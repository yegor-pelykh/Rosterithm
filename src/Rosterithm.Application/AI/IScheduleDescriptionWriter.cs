using Rosterithm.Application.Scheduling;

namespace Rosterithm.Application.AI;

public sealed record ScheduleDescriptionWriteRequest(string Language, string FactualText);

public interface IScheduleDescriptionWriter
{
    /// <summary>
    /// Produces a coherent natural-language retelling of the factual schedule summary in the requested language.
    /// Implementations must not invent facts and should throw <see cref="AiInferenceException"/> on failures.
    /// </summary>
    Task<string> WriteNarrativeAsync(
        ScheduleDescriptionWriteRequest request,
        CancellationToken cancellationToken = default
    );
}

public sealed record ScheduleDescriptionDraft(
    ScheduleVersionView View,
    int Year,
    int Month,
    Guid PeriodId,
    Guid VersionId,
    int VersionNumber,
    string Language,
    string FactualText,
    StoredScheduleDescription? Saved
);
