namespace Rosterithm.Domain.Scheduling;

public enum ScheduleVersionStatus
{
    Draft,
    Approved,
    Archived,
}

public sealed record VersionEmployee(
    Guid EmployeeId,
    string LastName,
    string FirstName,
    string Position,
    DateOnly AvailableFrom,
    DateOnly AvailableTo,
    int SortOrder
)
{
    public string DisplayName => $"{LastName} {FirstName}";
}
