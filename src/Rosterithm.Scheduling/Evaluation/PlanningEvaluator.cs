using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Scheduling.Evaluation;

internal sealed record PlanningEvaluation(
    IReadOnlyList<VerificationFinding> HardFindings,
    IReadOnlyList<SoftViolation> SoftViolations,
    FairnessSummary Fairness
);

internal static class PlanningEvaluator
{
    public static IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> CombineAssignments(
        ScheduleOptimizationRequest request,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments
    )
    {
        var result = request
            .ExistingAssignments.Where(pair => pair.Value.Status != AssignmentStatus.Work)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (key, assignment) in workAssignments)
        {
            if (assignment.Status == AssignmentStatus.Work)
            {
                result[key] = assignment;
            }
        }

        return result;
    }

    public static PlanningEvaluation Evaluate(
        ScheduleOptimizationRequest request,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> fullAssignments
    )
    {
        var year = request.Year;
        var month = request.Month;
        var config = request.Config;
        var nightWindow = config.NightWindow;
        var roster = request.Roster;
        var periodStart = ScheduleValidator.GetPeriodStart(year, month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(year, month);
        var periodStartAbs = ScheduleValidator.ToAbsoluteMinutes(periodStart, 0);
        var periodEndAbs = ScheduleValidator.ToAbsoluteMinutes(periodEnd, 0);

        var hard = new List<VerificationFinding>();
        var soft = new List<SoftViolation>();

        foreach (var conflict in ScheduleValidator.Validate(year, month, roster, fullAssignments))
        {
            hard.Add(MapConflictFinding(conflict));
        }

        var workIntervals = new Dictionary<Guid, List<WorkInterval>>();
        var workDays = new Dictionary<Guid, HashSet<DateOnly>>();
        var workMinutes = new Dictionary<Guid, int>();
        var nightMinutes = new Dictionary<Guid, int>();
        var weekendDays = new Dictionary<Guid, int>();
        var context = request.Context;
        var priorSpillByEmployee = new Dictionary<Guid, int>();

        foreach (var employee in roster)
        {
            var intervals = new List<WorkInterval>();
            var days = new HashSet<DateOnly>();
            var minutes = 0;
            var nights = 0;

            foreach (var (key, assignment) in fullAssignments)
            {
                if (
                    key.EmployeeId != employee.EmployeeId
                    || assignment.Status != AssignmentStatus.Work
                    || !ScheduleTimeRules.IsValidAssignment(assignment)
                )
                {
                    continue;
                }

                var start = ScheduleValidator.ToAbsoluteMinutes(key.Date, assignment.StartMinute!.Value);
                var end = start + assignment.DurationMinutes!.Value;
                intervals.Add(new WorkInterval(key.Date, assignment.StartMinute.Value, start, end));

                foreach (var date in DatesTouched(key.Date, end))
                {
                    if (date >= periodStart && date < periodEnd && end > ScheduleValidator.ToAbsoluteMinutes(date, 0))
                    {
                        days.Add(date);
                    }
                }

                var clippedStart = Math.Max(start, periodStartAbs);
                var clippedEnd = Math.Min(end, periodEndAbs);
                if (clippedEnd > clippedStart)
                {
                    minutes += (int)(clippedEnd - clippedStart);
                    nights += (int)
                        ScheduleValidator.CalculateNightOverlap(start, end, periodStartAbs, periodEndAbs, nightWindow);
                }
            }

            var priorSpill = 0;
            if (context is not null && context.PriorSpillSlots.TryGetValue(employee.EmployeeId, out var spill))
            {
                priorSpill = Math.Clamp(spill, 0, 48);
            }

            if (priorSpill > 0)
            {
                priorSpillByEmployee[employee.EmployeeId] = priorSpill;
                days.Add(periodStart);
                var spillMinutes = priorSpill * ScheduleTimeRules.StepMinutes;
                minutes += spillMinutes;
                nights += (int)
                    ScheduleValidator.CalculateNightOverlap(
                        periodStartAbs,
                        periodStartAbs + spillMinutes,
                        periodStartAbs,
                        periodEndAbs,
                        nightWindow
                    );

                if (periodStart < employee.AvailableFrom || periodStart > employee.AvailableTo)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.WorkOnUnavailableDate,
                            employee.EmployeeId,
                            Date: periodStart
                        )
                    );
                }

                if (
                    fullAssignments.TryGetValue((employee.EmployeeId, periodStart), out var firstDayAssignment)
                    && firstDayAssignment.Status != AssignmentStatus.Work
                )
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.WorkOnAbsence,
                            employee.EmployeeId,
                            Date: periodStart
                        )
                    );
                }

                var priorShiftEnd = periodStartAbs + spillMinutes;
                foreach (var interval in intervals)
                {
                    if (interval.StartAbsolute < priorShiftEnd && interval.EndAbsolute > periodStartAbs)
                    {
                        hard.Add(
                            new VerificationFinding(
                                VerificationFindingCode.OverlapWithPriorShift,
                                employee.EmployeeId,
                                Date: periodStart,
                                TimeSlot: (int)(
                                    (interval.StartAbsolute - periodStartAbs) / ScheduleTimeRules.StepMinutes
                                ),
                                Value: (int)(interval.StartAbsolute - periodStartAbs)
                            )
                        );
                    }
                }
            }

            intervals.Sort((left, right) => left.StartAbsolute.CompareTo(right.StartAbsolute));
            workIntervals[employee.EmployeeId] = intervals;
            workDays[employee.EmployeeId] = days;
            workMinutes[employee.EmployeeId] = minutes;
            nightMinutes[employee.EmployeeId] = nights;
            weekendDays[employee.EmployeeId] = days.Count(date =>
                date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            );
        }

        for (var date = periodStart; date < periodEnd; date = date.AddDays(1))
        {
            var demand = config.Demand.Resolve(date);
            var dayStartAbs = ScheduleValidator.ToAbsoluteMinutes(date, 0);
            var dayEndAbs = dayStartAbs + 1440;

            if (!demand.IsWorking)
            {
                foreach (var employee in roster)
                {
                    var hasWork = workIntervals[employee.EmployeeId]
                        .Any(interval => interval.StartAbsolute < dayEndAbs && interval.EndAbsolute > dayStartAbs);
                    var hasPriorSpill =
                        date == periodStart
                        && priorSpillByEmployee.TryGetValue(employee.EmployeeId, out var spill)
                        && spill > 0;
                    if (hasWork || hasPriorSpill)
                    {
                        hard.Add(
                            new VerificationFinding(
                                VerificationFindingCode.WorkOnNonWorkingDay,
                                employee.EmployeeId,
                                Date: date
                            )
                        );
                    }
                }

                continue;
            }

            var demandStartAbs = dayStartAbs + demand.StartMinute;
            var demandEndAbs = dayStartAbs + demand.EndMinute;
            foreach (var employee in roster)
            {
                var outsideDemandHours = workIntervals[employee.EmployeeId]
                    .Any(interval =>
                    {
                        var overlapStart = Math.Max(interval.StartAbsolute, dayStartAbs);
                        var overlapEnd = Math.Min(interval.EndAbsolute, dayEndAbs);
                        return overlapEnd > overlapStart
                            && (overlapStart < demandStartAbs || overlapEnd > demandEndAbs);
                    });
                if (outsideDemandHours)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.WorkOutsideDemandHours,
                            employee.EmployeeId,
                            Date: date
                        )
                    );
                }
            }

            EvaluateDemandDay(date, demand, config, roster, workIntervals, priorSpillByEmployee, periodStart, hard);
        }

        EvaluateEmployeeRules(request, config, roster, workIntervals, workDays, workMinutes, nightMinutes, hard, soft);
        EvaluateCycles(config, periodStart, periodEnd, workDays, hard);
        EvaluateJointRules(config, periodStart, periodEnd, workDays, hard, soft);
        EvaluatePreferences(config, periodStart, periodEnd, workIntervals, workDays, nightMinutes, soft);
        EvaluateFixations(request, fullAssignments, periodStart, periodEnd, hard);

        var fairness = new FairnessSummary(
            Spread(roster.Select(employee => workMinutes[employee.EmployeeId])),
            Spread(roster.Select(employee => nightMinutes[employee.EmployeeId])),
            Spread(roster.Select(employee => weekendDays[employee.EmployeeId]))
        );

        return new PlanningEvaluation(hard, soft, fairness);
    }

    private static void EvaluateDemandDay(
        DateOnly date,
        DemandDay demand,
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster,
        IReadOnlyDictionary<Guid, List<WorkInterval>> workIntervals,
        IReadOnlyDictionary<Guid, int> priorSpillByEmployee,
        DateOnly periodStart,
        List<VerificationFinding> hard
    )
    {
        var startSlot = demand.StartMinute / 30;
        var endSlot = demand.EndMinute / 30;
        var dayBase = ScheduleValidator.ToAbsoluteMinutes(date, 0);

        for (var slot = startSlot; slot < endSlot; slot++)
        {
            var slotStart = dayBase + slot * 30;
            var slotEnd = slotStart + 30;

            var active = new List<VersionEmployee>();
            foreach (var employee in roster)
            {
                var activeByInterval = workIntervals[employee.EmployeeId]
                    .Any(interval => interval.StartAbsolute < slotEnd && interval.EndAbsolute > slotStart);
                var activeByPriorSpill =
                    date == periodStart
                    && priorSpillByEmployee.TryGetValue(employee.EmployeeId, out var spill)
                    && slot < spill;
                if (activeByInterval || activeByPriorSpill)
                {
                    active.Add(employee);
                }
            }

            if (active.Count < demand.MinStaff)
            {
                hard.Add(
                    new VerificationFinding(
                        VerificationFindingCode.Understaffed,
                        Date: date,
                        TimeSlot: slot,
                        Value: active.Count,
                        Limit: demand.MinStaff
                    )
                );
            }

            if (active.Count > demand.MaxStaff)
            {
                hard.Add(
                    new VerificationFinding(
                        VerificationFindingCode.Overstaffed,
                        Date: date,
                        TimeSlot: slot,
                        Value: active.Count,
                        Limit: demand.MaxStaff
                    )
                );
            }

            foreach (var requirement in config.Demand.Positions.Where(item => item.Minimum > 0))
            {
                var count = active.Count(employee =>
                    string.Equals(employee.Position, requirement.Position, StringComparison.Ordinal)
                );
                if (count < requirement.Minimum)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.PositionUnderstaffed,
                            Date: date,
                            TimeSlot: slot,
                            Value: count,
                            Limit: requirement.Minimum,
                            Position: requirement.Position
                        )
                    );
                }
            }
        }
    }

    private static void EvaluateEmployeeRules(
        ScheduleOptimizationRequest request,
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster,
        IReadOnlyDictionary<Guid, List<WorkInterval>> workIntervals,
        IReadOnlyDictionary<Guid, HashSet<DateOnly>> workDays,
        IReadOnlyDictionary<Guid, int> workMinutes,
        IReadOnlyDictionary<Guid, int> nightMinutes,
        List<VerificationFinding> hard,
        List<SoftViolation> soft
    )
    {
        var rules = config.Rules;
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var context = request.Context;
        foreach (var employee in roster)
        {
            var id = employee.EmployeeId;
            var minutes = workMinutes[id];
            var days = workDays[id].Count;
            var priorTrailing = 0;
            if (context is not null && context.PriorConsecutiveWorkDays.TryGetValue(id, out var trailing))
            {
                priorTrailing = trailing;
            }

            if (rules.MinWorkMinutes is int minMinutes && minutes < minMinutes)
            {
                if (rules.HoursPriority == PriorityLevel.Mandatory)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.HoursBelowMin,
                            id,
                            Value: minutes,
                            Limit: minMinutes
                        )
                    );
                }
                else
                {
                    soft.Add(new SoftViolation(SoftViolationCode.HoursBelowMin, id, Value: minutes, Limit: minMinutes));
                }
            }

            if (rules.MaxWorkMinutes is int maxMinutes && minutes > maxMinutes)
            {
                if (rules.HoursPriority == PriorityLevel.Mandatory)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.HoursAboveMax,
                            id,
                            Value: minutes,
                            Limit: maxMinutes
                        )
                    );
                }
                else
                {
                    soft.Add(new SoftViolation(SoftViolationCode.HoursAboveMax, id, Value: minutes, Limit: maxMinutes));
                }
            }

            if (rules.MinDailyWorkMinutes is not null || rules.MaxDailyWorkMinutes is not null)
            {
                foreach (var interval in workIntervals[id])
                {
                    var shiftMinutes = (int)(interval.EndAbsolute - interval.StartAbsolute);
                    if (rules.MinDailyWorkMinutes is int dailyMin && shiftMinutes < dailyMin)
                    {
                        if (rules.DailyHoursPriority == PriorityLevel.Mandatory)
                        {
                            hard.Add(
                                new VerificationFinding(
                                    VerificationFindingCode.DailyHoursBelowMin,
                                    id,
                                    Date: interval.Date,
                                    Value: shiftMinutes,
                                    Limit: dailyMin
                                )
                            );
                        }
                        else
                        {
                            soft.Add(
                                new SoftViolation(
                                    SoftViolationCode.DailyHoursBelowMin,
                                    id,
                                    Date: interval.Date,
                                    Value: shiftMinutes,
                                    Limit: dailyMin
                                )
                            );
                        }
                    }

                    if (rules.MaxDailyWorkMinutes is int dailyMax && shiftMinutes > dailyMax)
                    {
                        if (rules.DailyHoursPriority == PriorityLevel.Mandatory)
                        {
                            hard.Add(
                                new VerificationFinding(
                                    VerificationFindingCode.DailyHoursAboveMax,
                                    id,
                                    Date: interval.Date,
                                    Value: shiftMinutes,
                                    Limit: dailyMax
                                )
                            );
                        }
                        else
                        {
                            soft.Add(
                                new SoftViolation(
                                    SoftViolationCode.DailyHoursAboveMax,
                                    id,
                                    Date: interval.Date,
                                    Value: shiftMinutes,
                                    Limit: dailyMax
                                )
                            );
                        }
                    }
                }
            }

            if (rules.MinWorkDays is int minDays && days < minDays)
            {
                if (rules.DaysPriority == PriorityLevel.Mandatory)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.WorkDaysBelowMin,
                            id,
                            Value: days,
                            Limit: minDays
                        )
                    );
                }
                else
                {
                    soft.Add(new SoftViolation(SoftViolationCode.WorkDaysBelowMin, id, Value: days, Limit: minDays));
                }
            }

            if (rules.MaxWorkDays is int maxDays && days > maxDays)
            {
                if (rules.DaysPriority == PriorityLevel.Mandatory)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.WorkDaysAboveMax,
                            id,
                            Value: days,
                            Limit: maxDays
                        )
                    );
                }
                else
                {
                    soft.Add(new SoftViolation(SoftViolationCode.WorkDaysAboveMax, id, Value: days, Limit: maxDays));
                }
            }

            if (rules.MaxConsecutiveDays is int maxConsecutive)
            {
                var (longest, endDate) = LongestRun(workDays[id]);
                var leading = LeadingRun(workDays[id], periodStart);
                if (priorTrailing > 0 && leading > 0)
                {
                    var contextRun = priorTrailing + leading;
                    if (contextRun > longest)
                    {
                        longest = contextRun;
                        endDate = periodStart.AddDays(leading - 1);
                    }
                }

                if (longest > maxConsecutive)
                {
                    if (rules.MaxConsecutivePriority == PriorityLevel.Mandatory)
                    {
                        hard.Add(
                            new VerificationFinding(
                                VerificationFindingCode.MaxConsecutiveExceeded,
                                id,
                                Date: endDate,
                                Value: longest,
                                Limit: maxConsecutive
                            )
                        );
                    }
                    else
                    {
                        soft.Add(
                            new SoftViolation(
                                SoftViolationCode.MaxConsecutiveExceeded,
                                id,
                                Date: endDate,
                                Value: longest,
                                Limit: maxConsecutive
                            )
                        );
                    }
                }
            }

            if (rules.MinRestMinutes > 0)
            {
                var intervals = workIntervals[id];
                if (
                    intervals.Count > 0
                    && context is not null
                    && context.PriorLastShiftEndAbsolute.TryGetValue(id, out var priorEndAbsolute)
                )
                {
                    var priorRest = (int)(intervals[0].StartAbsolute - priorEndAbsolute);
                    if (priorRest < rules.MinRestMinutes)
                    {
                        if (rules.MinRestPriority == PriorityLevel.Mandatory)
                        {
                            hard.Add(
                                new VerificationFinding(
                                    VerificationFindingCode.RestBelowMin,
                                    id,
                                    Date: intervals[0].Date,
                                    Value: priorRest,
                                    Limit: rules.MinRestMinutes
                                )
                            );
                        }
                        else
                        {
                            soft.Add(
                                new SoftViolation(
                                    SoftViolationCode.RestBelowMin,
                                    id,
                                    Date: intervals[0].Date,
                                    Value: priorRest,
                                    Limit: rules.MinRestMinutes
                                )
                            );
                        }
                    }
                }

                for (var index = 1; index < intervals.Count; index++)
                {
                    var rest = (int)(intervals[index].StartAbsolute - intervals[index - 1].EndAbsolute);
                    if (rest < rules.MinRestMinutes)
                    {
                        if (rules.MinRestPriority == PriorityLevel.Mandatory)
                        {
                            hard.Add(
                                new VerificationFinding(
                                    VerificationFindingCode.RestBelowMin,
                                    id,
                                    Date: intervals[index].Date,
                                    Value: rest,
                                    Limit: rules.MinRestMinutes
                                )
                            );
                        }
                        else
                        {
                            soft.Add(
                                new SoftViolation(
                                    SoftViolationCode.RestBelowMin,
                                    id,
                                    Date: intervals[index].Date,
                                    Value: rest,
                                    Limit: rules.MinRestMinutes
                                )
                            );
                        }
                    }
                }
            }
        }
    }

    private static VerificationFinding MapConflictFinding(ScheduleConflict conflict)
    {
        return conflict.Code switch
        {
            ScheduleConflictCode.UnavailableDate => new VerificationFinding(
                VerificationFindingCode.WorkOnUnavailableDate,
                conflict.EmployeeId,
                Date: conflict.OtherDate ?? conflict.Date
            ),
            ScheduleConflictCode.OverlapsAbsence => new VerificationFinding(
                VerificationFindingCode.WorkOnAbsence,
                conflict.EmployeeId,
                Date: conflict.OtherDate ?? conflict.Date
            ),
            ScheduleConflictCode.OverlappingShifts => new VerificationFinding(
                VerificationFindingCode.OverlappingShifts,
                conflict.EmployeeId,
                Date: conflict.Date
            ),
            _ => new VerificationFinding(
                VerificationFindingCode.InvalidAssignment,
                conflict.EmployeeId,
                Date: conflict.Date
            ),
        };
    }

    private static void EvaluateCycles(
        PlanningConfig config,
        DateOnly periodStart,
        DateOnly periodEnd,
        IReadOnlyDictionary<Guid, HashSet<DateOnly>> workDays,
        List<VerificationFinding> hard
    )
    {
        foreach (var cycle in config.Cycles)
        {
            var days = workDays[cycle.EmployeeId];
            var cycleLength = cycle.WorkDays + cycle.OffDays;
            for (var date = periodStart; date < periodEnd; date = date.AddDays(1))
            {
                if (date < cycle.AnchorDate)
                {
                    continue;
                }

                var offset = (date.DayNumber - cycle.AnchorDate.DayNumber) % cycleLength;
                var expected = offset < cycle.WorkDays;
                var actual = days.Contains(date);
                if (actual != expected)
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.CycleViolated,
                            cycle.EmployeeId,
                            Date: date,
                            Value: actual ? 1 : 0,
                            Limit: expected ? 1 : 0
                        )
                    );
                }
            }
        }
    }

    private static void EvaluateJointRules(
        PlanningConfig config,
        DateOnly periodStart,
        DateOnly periodEnd,
        IReadOnlyDictionary<Guid, HashSet<DateOnly>> workDays,
        List<VerificationFinding> hard,
        List<SoftViolation> soft
    )
    {
        foreach (var rule in config.JointRules)
        {
            var firstDays = workDays[rule.FirstEmployeeId];
            var secondDays = workDays[rule.SecondEmployeeId];
            for (var date = periodStart; date < periodEnd; date = date.AddDays(1))
            {
                var firstWorks = firstDays.Contains(date);
                var secondWorks = secondDays.Contains(date);
                var violated =
                    rule.Type == JointRuleType.Together ? firstWorks != secondWorks : firstWorks && secondWorks;
                if (!violated)
                {
                    continue;
                }

                if (rule.Priority == PriorityLevel.Mandatory)
                {
                    hard.Add(
                        new VerificationFinding(
                            rule.Type == JointRuleType.Together
                                ? VerificationFindingCode.JointTogetherViolated
                                : VerificationFindingCode.JointApartViolated,
                            rule.FirstEmployeeId,
                            rule.SecondEmployeeId,
                            date,
                            Value: firstWorks ? 1 : 0,
                            Limit: secondWorks ? 1 : 0
                        )
                    );
                }
                else
                {
                    soft.Add(
                        new SoftViolation(
                            rule.Type == JointRuleType.Together
                                ? SoftViolationCode.JointTogetherViolated
                                : SoftViolationCode.JointApartViolated,
                            rule.FirstEmployeeId,
                            rule.SecondEmployeeId,
                            date,
                            firstWorks ? 1 : 0,
                            secondWorks ? 1 : 0
                        )
                    );
                }
            }
        }
    }

    private static void EvaluatePreferences(
        PlanningConfig config,
        DateOnly periodStart,
        DateOnly periodEnd,
        IReadOnlyDictionary<Guid, List<WorkInterval>> workIntervals,
        IReadOnlyDictionary<Guid, HashSet<DateOnly>> workDays,
        IReadOnlyDictionary<Guid, int> nightMinutes,
        List<SoftViolation> soft
    )
    {
        foreach (var preference in config.Preferences)
        {
            switch (preference.Type)
            {
                case PreferenceType.DayOffOnDate when preference.Date is DateOnly date:
                    if (date >= periodStart && date < periodEnd && workDays[preference.EmployeeId].Contains(date))
                    {
                        soft.Add(
                            new SoftViolation(SoftViolationCode.PreferenceDayOff, preference.EmployeeId, Date: date)
                        );
                    }

                    break;
                case PreferenceType.LatestStart when preference.StartMinute is int latest:
                    foreach (var interval in workIntervals[preference.EmployeeId])
                    {
                        if (interval.StartMinute > latest)
                        {
                            soft.Add(
                                new SoftViolation(
                                    SoftViolationCode.PreferenceLatestStart,
                                    preference.EmployeeId,
                                    Date: interval.Date,
                                    Value: interval.StartMinute,
                                    Limit: latest
                                )
                            );
                        }
                    }

                    break;
                case PreferenceType.AvoidNight:
                    var nights = nightMinutes[preference.EmployeeId];
                    if (nights > 0)
                    {
                        soft.Add(
                            new SoftViolation(
                                SoftViolationCode.PreferenceAvoidNight,
                                preference.EmployeeId,
                                Value: nights,
                                Limit: 0
                            )
                        );
                    }

                    break;
            }
        }
    }

    private static IEnumerable<DateOnly> DatesTouched(DateOnly startDate, long endAbsolute)
    {
        var lastDate = DateOnly.FromDayNumber((int)((endAbsolute - 1) / 1440));
        for (var date = startDate; date <= lastDate; date = date.AddDays(1))
        {
            yield return date;
        }
    }

    private static (int Longest, DateOnly? EndDate) LongestRun(HashSet<DateOnly> days)
    {
        if (days.Count == 0)
        {
            return (0, null);
        }

        var longest = 0;
        var current = 0;
        DateOnly? previous = null;
        DateOnly? longestEnd = null;
        foreach (var date in days.OrderBy(item => item))
        {
            current = previous is DateOnly prev && date == prev.AddDays(1) ? current + 1 : 1;
            if (current > longest)
            {
                longest = current;
                longestEnd = date;
            }

            previous = date;
        }

        return (longest, longestEnd);
    }

    private static int LeadingRun(HashSet<DateOnly> days, DateOnly periodStart)
    {
        var count = 0;
        for (var date = periodStart; days.Contains(date); date = date.AddDays(1))
        {
            count++;
        }

        return count;
    }

    private static void EvaluateFixations(
        ScheduleOptimizationRequest request,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> fullAssignments,
        DateOnly periodStart,
        DateOnly periodEndExclusive,
        List<VerificationFinding> hard
    )
    {
        var area = request.Area;
        var source = request.SourceAssignments;
        if (area is null || source is null)
        {
            return;
        }

        var lastDate = periodEndExclusive.AddDays(-1);
        foreach (var employee in request.Roster)
        {
            for (var date = periodStart; date < periodEndExclusive; date = date.AddDays(1))
            {
                if (area.IsLoose(employee.EmployeeId, date))
                {
                    continue;
                }

                source.TryGetValue((employee.EmployeeId, date), out var expected);
                fullAssignments.TryGetValue((employee.EmployeeId, date), out var actual);
                if (!Equals(expected, actual))
                {
                    hard.Add(
                        new VerificationFinding(
                            VerificationFindingCode.FixationViolated,
                            employee.EmployeeId,
                            Date: date
                        )
                    );
                }
            }
        }

        foreach (var (key, assignment) in fullAssignments)
        {
            if (
                assignment.Status != AssignmentStatus.Work
                || !ScheduleTimeRules.IsValidAssignment(assignment)
                || key.Date >= lastDate
                || !area.IsLoose(key.EmployeeId, key.Date)
            )
            {
                continue;
            }

            var start = ScheduleValidator.ToAbsoluteMinutes(key.Date, assignment.StartMinute!.Value);
            var end = start + assignment.DurationMinutes!.Value;
            var nextDate = key.Date.AddDays(1);
            if (end > ScheduleValidator.ToAbsoluteMinutes(nextDate, 0) && !area.IsLoose(key.EmployeeId, nextDate))
            {
                hard.Add(
                    new VerificationFinding(VerificationFindingCode.FixationViolated, key.EmployeeId, Date: nextDate)
                );
            }
        }
    }

    private static int Spread(IEnumerable<int> values)
    {
        var list = values.ToList();
        return list.Count <= 1 ? 0 : list.Max() - list.Min();
    }

    internal sealed record WorkInterval(DateOnly Date, int StartMinute, long StartAbsolute, long EndAbsolute);
}
