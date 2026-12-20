using Rosterithm.Application.Documents;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public static class RegenerationAreaService
{
    public static RegenerationArea Normalize(ScheduleVersionView source, RegenerationArea? area)
    {
        var periodStart = ScheduleValidator.GetPeriodStart(source.Year, source.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(source.Year, source.Month).AddDays(-1);
        if (area is null)
        {
            return RegenerationArea.Full;
        }

        var rosterIds = source.Roster.Select(employee => employee.EmployeeId).ToHashSet();
        var employeeIds =
            area.EmployeeIds is null || area.EmployeeIds.Count == 0
                ? Array.Empty<Guid>()
                : area.EmployeeIds.Distinct().ToArray();
        if (employeeIds.Any(id => !rosterIds.Contains(id)))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidRegenerationArea, "unknown_employee");
        }

        var from = area.FromDate ?? periodStart;
        var to = area.ToDate ?? periodEnd;
        if (from < periodStart || to > periodEnd || from > to)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidRegenerationArea, "dates");
        }

        return new RegenerationArea(employeeIds, from, to);
    }

    public static bool IsWholePeriod(ScheduleVersionView source, RegenerationArea? area)
    {
        var normalized = area is null ? RegenerationArea.Full : Normalize(source, area);
        var periodStart = ScheduleValidator.GetPeriodStart(source.Year, source.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(source.Year, source.Month).AddDays(-1);
        var allEmployees =
            normalized.EmployeeIds is null
            || normalized.EmployeeIds.Count == 0
            || normalized.EmployeeIds.Distinct().Count()
                == source.Roster.Select(employee => employee.EmployeeId).Distinct().Count();
        return allEmployees
            && (normalized.FromDate ?? periodStart) <= periodStart
            && (normalized.ToDate ?? periodEnd) >= periodEnd;
    }

    public static IReadOnlyList<BoundaryConflict> FindBoundaryConflicts(
        ScheduleVersionView source,
        RegenerationArea? area
    )
    {
        var normalized = Normalize(source, area);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(source.Year, source.Month).AddDays(-1);
        var to = normalized.ToDate ?? periodEnd;
        if (to >= periodEnd)
        {
            return [];
        }

        var conflicts = new List<BoundaryConflict>();
        foreach (var employee in source.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            if (!normalized.IncludesEmployee(employee.EmployeeId))
            {
                continue;
            }

            if (
                source.Assignments.TryGetValue((employee.EmployeeId, to), out var assignment)
                && assignment.Status == AssignmentStatus.Work
                && ScheduleTimeRules.IsValidAssignment(assignment)
                && assignment.StartMinute is int start
                && assignment.DurationMinutes is int duration
                && start + duration > ScheduleTimeRules.MinutesPerDay
            )
            {
                conflicts.Add(
                    new BoundaryConflict(
                        employee.EmployeeId,
                        employee.DisplayName,
                        to,
                        start + duration - ScheduleTimeRules.MinutesPerDay
                    )
                );
            }
        }

        return conflicts;
    }

    public static RegenerationArea ExpandForBoundaryConflicts(ScheduleVersionView source, RegenerationArea? area)
    {
        var normalized = Normalize(source, area);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(source.Year, source.Month).AddDays(-1);
        var to = normalized.ToDate ?? periodEnd;
        var current = normalized;
        for (var guard = 0; guard < 62; guard++)
        {
            var conflicts = FindBoundaryConflicts(source, current);
            if (conflicts.Count == 0)
            {
                return current;
            }

            if (to >= periodEnd)
            {
                break;
            }

            to = to.AddDays(1);
            current = current with { ToDate = to };
        }

        return current;
    }
}
