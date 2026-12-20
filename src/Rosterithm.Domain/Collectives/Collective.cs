namespace Rosterithm.Domain.Collectives;

public sealed record Collective(Guid Id, string Name, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc)
{
    public static Collective Create(string name, DateTimeOffset now)
    {
        if (!CollectiveNamePolicy.TryNormalize(name, out var normalized))
        {
            throw new ArgumentException("Collective name is invalid.", nameof(name));
        }

        var utcNow = now.ToUniversalTime();
        return new Collective(Guid.NewGuid(), normalized, utcNow, utcNow);
    }

    public Collective Rename(string name, DateTimeOffset now)
    {
        if (!CollectiveNamePolicy.TryNormalize(name, out var normalized))
        {
            throw new ArgumentException("Collective name is invalid.", nameof(name));
        }

        return this with
        {
            Name = normalized,
            UpdatedAtUtc = now.ToUniversalTime(),
        };
    }
}
