namespace Rosterithm.Domain.Scheduling;

public static class ScheduleValidator
{
    public static DateOnly GetPeriodStart(int year, int month)
    {
        return new DateOnly(year, month, 1);
    }

    public static DateOnly GetPeriodEndExclusive(int year, int month)
    {
        return new DateOnly(year, month, 1).AddMonths(1);
    }

    public static int GetDaysInPeriod(int year, int month)
    {
        return DateTime.DaysInMonth(year, month);
    }

    public static IReadOnlyList<ScheduleConflict> Validate(
        int year,
        int month,
        PeriodParameters parameters,
        IReadOnlyList<VersionEmployee> roster,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> assignments
    )
    {
        var conflicts = new List<ScheduleConflict>();
        var periodStart = GetPeriodStart(year, month);
        var periodEnd = GetPeriodEndExclusive(year, month);

        foreach (var employee in roster.OrderBy(e => e.SortOrder).ThenBy(e => e.EmployeeId))
        {
            var employeeAssignments = assignments
                .Where(pair => pair.Key.EmployeeId == employee.EmployeeId)
                .OrderBy(pair => pair.Key.Date)
                .ToList();

            var workIntervals = new List<WorkInterval>();

            foreach (var (key, assignment) in employeeAssignments)
            {
                var date = key.Date;

                if (date < periodStart || date >= periodEnd || !ScheduleTimeRules.IsValidAssignment(assignment))
                {
                    conflicts.Add(
                        new ScheduleConflict(ScheduleConflictCode.InvalidInterval, employee.EmployeeId, date)
                    );
                    continue;
                }

                if (!assignment.IsWork)
                {
                    continue;
                }

                var startMinute = assignment.StartMinute!.Value;
                var duration = assignment.DurationMinutes!.Value;

                if (duration > parameters.MaxShiftMinutes)
                {
                    conflicts.Add(
                        new ScheduleConflict(
                            ScheduleConflictCode.ExceedsMaxShift,
                            employee.EmployeeId,
                            date,
                            ValueMinutes: duration,
                            LimitMinutes: parameters.MaxShiftMinutes
                        )
                    );
                }

                var startAbsolute = ToAbsoluteMinutes(date, startMinute);
                var endAbsolute = startAbsolute + duration;
                workIntervals.Add(new WorkInterval(date, startAbsolute, endAbsolute));

                var lastTouchedDate = DateOnly.FromDayNumber(
                    (int)((endAbsolute - 1) / ScheduleTimeRules.MinutesPerDay)
                );
                var unavailableReported = false;
                var absenceReported = false;

                for (var touched = date; touched <= lastTouchedDate; touched = touched.AddDays(1))
                {
                    if (touched < periodStart || touched >= periodEnd)
                    {
                        continue;
                    }

                    if (!unavailableReported && (touched < employee.AvailableFrom || touched > employee.AvailableTo))
                    {
                        conflicts.Add(
                            new ScheduleConflict(
                                ScheduleConflictCode.UnavailableDate,
                                employee.EmployeeId,
                                date,
                                OtherDate: touched
                            )
                        );
                        unavailableReported = true;
                    }

                    if (
                        !absenceReported
                        && touched != date
                        && assignments.TryGetValue((employee.EmployeeId, touched), out var touchedAssignment)
                        && touchedAssignment.Status != AssignmentStatus.Work
                        && ScheduleTimeRules.IsValidAssignment(touchedAssignment)
                    )
                    {
                        conflicts.Add(
                            new ScheduleConflict(
                                ScheduleConflictCode.OverlapsAbsence,
                                employee.EmployeeId,
                                date,
                                OtherDate: touched,
                                OtherStatus: touchedAssignment.Status
                            )
                        );
                        absenceReported = true;
                    }
                }
            }

            workIntervals.Sort((left, right) => left.StartAbsolute.CompareTo(right.StartAbsolute));
            for (var i = 0; i < workIntervals.Count; i++)
            {
                for (var j = i + 1; j < workIntervals.Count; j++)
                {
                    if (workIntervals[j].StartAbsolute >= workIntervals[i].EndAbsolute)
                    {
                        break;
                    }

                    conflicts.Add(
                        new ScheduleConflict(
                            ScheduleConflictCode.OverlappingShifts,
                            employee.EmployeeId,
                            workIntervals[j].Date,
                            OtherDate: workIntervals[i].Date
                        )
                    );
                }
            }
        }

        return conflicts;
    }

    public static IReadOnlyDictionary<Guid, EmployeeScheduleMetrics> CalculateMetrics(
        int year,
        int month,
        PeriodParameters parameters,
        IReadOnlyList<VersionEmployee> roster,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> assignments
    )
    {
        var periodStart = GetPeriodStart(year, month);
        var periodEnd = GetPeriodEndExclusive(year, month);
        var clipStart = ToAbsoluteMinutes(periodStart, 0);
        var clipEnd = ToAbsoluteMinutes(periodEnd, 0);

        var result = new Dictionary<Guid, EmployeeScheduleMetrics>();
        foreach (var employee in roster)
        {
            var workMinutes = 0;
            var shiftCount = 0;
            var nightMinutes = 0;

            foreach (var (key, assignment) in assignments)
            {
                if (
                    key.EmployeeId != employee.EmployeeId
                    || !assignment.IsWork
                    || !ScheduleTimeRules.IsValidAssignment(assignment)
                )
                {
                    continue;
                }

                shiftCount++;
                var start = ToAbsoluteMinutes(key.Date, assignment.StartMinute!.Value);
                var end = start + assignment.DurationMinutes!.Value;

                workMinutes += (int)Overlap(start, end, clipStart, clipEnd);
                nightMinutes += (int)CalculateNightOverlap(start, end, clipStart, clipEnd, parameters);
            }

            result[employee.EmployeeId] = new EmployeeScheduleMetrics(workMinutes, shiftCount, nightMinutes);
        }

        return result;
    }

    public static long CalculateNightOverlap(
        long startAbsolute,
        long endAbsolute,
        long clipStartAbsolute,
        long clipEndAbsolute,
        PeriodParameters parameters
    )
    {
        if (
            parameters.NightStartMinute == parameters.NightEndMinute
            || endAbsolute <= startAbsolute
            || clipEndAbsolute <= clipStartAbsolute
        )
        {
            return 0;
        }

        var firstDate = DateOnly.FromDayNumber((int)(startAbsolute / ScheduleTimeRules.MinutesPerDay)).AddDays(-1);
        var lastDate = DateOnly.FromDayNumber((int)((endAbsolute - 1) / ScheduleTimeRules.MinutesPerDay));
        long total = 0;

        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var dayBase = ToAbsoluteMinutes(date, 0);
            var nightStart = dayBase + parameters.NightStartMinute;
            var nightEnd =
                parameters.NightEndMinute > parameters.NightStartMinute
                    ? dayBase + parameters.NightEndMinute
                    : dayBase + ScheduleTimeRules.MinutesPerDay + parameters.NightEndMinute;

            var clippedStart = Math.Max(startAbsolute, clipStartAbsolute);
            var clippedEnd = Math.Min(endAbsolute, clipEndAbsolute);
            total += Overlap(clippedStart, clippedEnd, nightStart, nightEnd);
        }

        return total;
    }

    public static long ToAbsoluteMinutes(DateOnly date, int minuteOfDay)
    {
        return (long)date.DayNumber * ScheduleTimeRules.MinutesPerDay + minuteOfDay;
    }

    private static long Overlap(long leftStart, long leftEnd, long rightStart, long rightEnd)
    {
        var start = Math.Max(leftStart, rightStart);
        var end = Math.Min(leftEnd, rightEnd);
        return Math.Max(0, end - start);
    }

    private readonly record struct WorkInterval(DateOnly Date, long StartAbsolute, long EndAbsolute);
}
