namespace Rosterithm.Domain.Employees;

public sealed record Employee(
    Guid Id,
    string LastName,
    string FirstName,
    string Position,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ArchivedAtUtc
)
{
    public bool IsArchived => ArchivedAtUtc is not null;

    public string DisplayName => $"{LastName} {FirstName}";

    public static Employee Create(string lastName, string firstName, string position, DateTimeOffset now)
    {
        if (
            !EmployeeFieldPolicy.TryNormalize(lastName, out var normalizedLastName)
            || !EmployeeFieldPolicy.TryNormalize(firstName, out var normalizedFirstName)
            || !EmployeeFieldPolicy.TryNormalize(position, out var normalizedPosition)
        )
        {
            throw new ArgumentException("Employee data is invalid.");
        }

        var utcNow = now.ToUniversalTime();
        return new Employee(
            Guid.NewGuid(),
            normalizedLastName,
            normalizedFirstName,
            normalizedPosition,
            utcNow,
            utcNow,
            null
        );
    }

    public Employee Update(string lastName, string firstName, string position, DateTimeOffset now)
    {
        if (
            !EmployeeFieldPolicy.TryNormalize(lastName, out var normalizedLastName)
            || !EmployeeFieldPolicy.TryNormalize(firstName, out var normalizedFirstName)
            || !EmployeeFieldPolicy.TryNormalize(position, out var normalizedPosition)
        )
        {
            throw new ArgumentException("Employee data is invalid.");
        }

        return this with
        {
            LastName = normalizedLastName,
            FirstName = normalizedFirstName,
            Position = normalizedPosition,
            UpdatedAtUtc = now.ToUniversalTime(),
        };
    }

    public Employee Archive(DateTimeOffset now)
    {
        if (IsArchived)
        {
            return this;
        }

        var utcNow = now.ToUniversalTime();
        return this with { ArchivedAtUtc = utcNow, UpdatedAtUtc = utcNow };
    }

    public Employee Restore(DateTimeOffset now)
    {
        if (!IsArchived)
        {
            return this;
        }

        var utcNow = now.ToUniversalTime();
        return this with { ArchivedAtUtc = null, UpdatedAtUtc = utcNow };
    }
}
