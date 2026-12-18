using Rosterithm.Application.Documents;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

/// <summary>
/// Builds cross-period context from the latest active/approved schedule of the previous period.
/// </summary>
public sealed class ScheduleContextService
{
    private readonly DocumentWorkspace _workspace;

    public ScheduleContextService(DocumentWorkspace workspace)
    {
        _workspace = workspace;
    }

    public async Task<ScheduleContextPreview> PreviewAsync(
        int year,
        int month,
        CancellationToken cancellationToken = default
    )
    {
        var previous = new DateOnly(year, month, 1).AddMonths(-1);
        var (period, sourceSummary) = await FindSourceAsync(previous.Year, previous.Month, cancellationToken)
            .ConfigureAwait(false);
        return new ScheduleContextPreview(
            period is not null && sourceSummary is not null,
            previous.Year,
            previous.Month,
            period?.Year,
            period?.Month,
            sourceSummary?.Number,
            sourceSummary?.Id
        );
    }

    public async Task<ScheduleContext> BuildAsync(
        int year,
        int month,
        IReadOnlyList<VersionEmployee> currentRoster,
        CancellationToken cancellationToken = default
    )
    {
        var previous = new DateOnly(year, month, 1).AddMonths(-1);
        var (period, sourceSummary) = await FindSourceAsync(previous.Year, previous.Month, cancellationToken)
            .ConfigureAwait(false);
        if (period is null || sourceSummary is null)
        {
            return ScheduleContext.Empty with { SourceYear = previous.Year, SourceMonth = previous.Month };
        }

        var sourceView = await _workspace
            .GetScheduleAsync(period.Id, sourceSummary.Id, cancellationToken)
            .ConfigureAwait(false);
        if (sourceView is null)
        {
            return ScheduleContext.Empty with { SourceYear = previous.Year, SourceMonth = previous.Month };
        }

        var fingerprint = ScheduleFingerprint.Compute(sourceView);
        var previousStart = ScheduleValidator.GetPeriodStart(period.Year, period.Month);
        var previousEndExclusive = ScheduleValidator.GetPeriodEndExclusive(period.Year, period.Month);
        var currentStart = ScheduleValidator.GetPeriodStart(year, month);
        var currentStartAbsolute = ScheduleValidator.ToAbsoluteMinutes(currentStart, 0);

        var consecutive = new Dictionary<Guid, int>();
        var lastShiftEnd = new Dictionary<Guid, long>();
        var spillSlots = new Dictionary<Guid, int>();

        foreach (var employee in currentRoster)
        {
            var workDates = new HashSet<DateOnly>();
            long? latestEnd = null;

            foreach (var (key, assignment) in sourceView.Assignments)
            {
                if (
                    key.EmployeeId != employee.EmployeeId
                    || assignment.Status != AssignmentStatus.Work
                    || !ScheduleTimeRules.IsValidAssignment(assignment)
                )
                {
                    continue;
                }

                var startAbsolute = ScheduleValidator.ToAbsoluteMinutes(key.Date, assignment.StartMinute!.Value);
                var endAbsolute = startAbsolute + assignment.DurationMinutes!.Value;
                latestEnd = latestEnd is null ? endAbsolute : Math.Max(latestEnd.Value, endAbsolute);

                var lastTouched = DateOnly.FromDayNumber((int)((endAbsolute - 1) / ScheduleTimeRules.MinutesPerDay));
                for (var touched = key.Date; touched <= lastTouched; touched = touched.AddDays(1))
                {
                    if (touched >= previousStart && touched < previousEndExclusive)
                    {
                        workDates.Add(touched);
                    }
                }
            }

            var trailing = 0;
            for (
                var date = previousEndExclusive.AddDays(-1);
                date >= previousStart && workDates.Contains(date);
                date = date.AddDays(-1)
            )
            {
                trailing++;
            }

            consecutive[employee.EmployeeId] = trailing;
            if (latestEnd is long end)
            {
                lastShiftEnd[employee.EmployeeId] = end;
                var spill =
                    end > currentStartAbsolute
                        ? (int)((end - currentStartAbsolute) / ScheduleTimeRules.StepMinutes)
                        : 0;
                spillSlots[employee.EmployeeId] = Math.Clamp(spill, 0, 48);
            }
            else
            {
                spillSlots[employee.EmployeeId] = 0;
            }
        }

        return new ScheduleContext(
            sourceView.VersionId,
            fingerprint,
            sourceView.Year,
            sourceView.Month,
            sourceView.VersionNumber,
            consecutive,
            lastShiftEnd,
            spillSlots
        );
    }

    private async Task<(PeriodSummary? Period, VersionSummary? Source)> FindSourceAsync(
        int year,
        int month,
        CancellationToken cancellationToken
    )
    {
        var periods = await _workspace.GetPeriodsAsync(cancellationToken).ConfigureAwait(false);
        var period = periods.FirstOrDefault(item => item.Year == year && item.Month == month);
        if (period is null)
        {
            return (null, null);
        }

        var active = period
            .Versions.Where(version => version.Status == ScheduleVersionStatus.Approved)
            .OrderByDescending(version => version.Number)
            .FirstOrDefault();
        if (active is not null)
        {
            return (period, active);
        }

        var historicalApproved = period
            .Versions.Where(version => version.ApprovedAtUtc is not null && !version.IsRejected)
            .OrderByDescending(version => version.Number)
            .FirstOrDefault();
        return (period, historicalApproved);
    }
}
