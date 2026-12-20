namespace Rosterithm.Application.Documents;

public sealed record CollectiveInfo(
    Guid DocumentId,
    string Name,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc
);
