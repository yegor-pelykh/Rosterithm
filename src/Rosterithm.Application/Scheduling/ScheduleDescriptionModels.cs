namespace Rosterithm.Application.Scheduling;

/// <summary>
/// A saved full schedule description attached to a version and written in one of the supported languages.
/// </summary>
public sealed record StoredScheduleDescription(
    Guid Id,
    Guid VersionId,
    string Language,
    string FactualText,
    string? NarrativeText,
    bool ModelUsed,
    DateTimeOffset CreatedAtUtc
)
{
    public bool HasNarrative => !string.IsNullOrWhiteSpace(NarrativeText);
}
