using Rosterithm.Application.Scheduling;

namespace Rosterithm.Application.AI;

public sealed record ScheduleDescriptionWriteRequest(string Language, string FactualText);

public interface IScheduleDescriptionWriter
{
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
    string FactualText
);
