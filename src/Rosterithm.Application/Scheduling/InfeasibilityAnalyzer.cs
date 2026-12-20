using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public static class InfeasibilityAnalyzer
{
    public static IReadOnlyList<InfeasibilityReason> Analyze(ScheduleOptimizationRequest request)
    {
        var reasons = new List<InfeasibilityReason>();
        var roster = request.Roster;
        if (roster.Count == 0)
        {
            reasons.Add(new InfeasibilityReason(InfeasibilityReasonCode.EmptyRoster));
            return reasons;
        }

        var config = request.Config;
        var days = ScheduleValidator.GetDaysInPeriod(request.Year, request.Month);
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var periodEnd = periodStart.AddDays(days - 1);
        var maxSlots = ScheduleTimeRules.TechnicalMaxShiftMinutes / ScheduleTimeRules.StepMinutes;
        var demandGroupParameters = BuildDemandGroupParameters(config, periodStart, days);
        var restrictedAvailabilityParameters = BuildRestrictedAvailabilityParameters(roster, periodStart, periodEnd);
        var cycles = new Dictionary<Guid, CycleRule>();
        foreach (var cycle in config.Cycles)
        {
            cycles[cycle.EmployeeId] = cycle;
        }

        var positionRequirements = config.Demand.Positions.Where(item => item.Minimum > 0).ToArray();
        var globallyShortPositions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in positionRequirements)
        {
            var count = roster.Count(employee =>
                string.Equals(employee.Position, requirement.Position, StringComparison.Ordinal)
            );
            if (count < requirement.Minimum)
            {
                globallyShortPositions.Add(requirement.Position);
                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.PositionRequirementExceedsRoster,
                        Subject: requirement.Position,
                        Required: requirement.Minimum,
                        Actual: count,
                        Parameters:
                        [
                            new InfeasibilityParameter(
                                InfeasibilityParameterCode.PositionRequirement,
                                Subject: requirement.Position,
                                First: requirement.Minimum
                            ),
                            new InfeasibilityParameter(
                                InfeasibilityParameterCode.PositionStaffCount,
                                Subject: requirement.Position,
                                First: count
                            ),
                        ]
                    )
                );
            }
        }

        var cycleUnavailableDates = new Dictionary<Guid, List<DateOnly>>();
        var cycleAboveMaxDates = new List<(DateOnly Date, int Required, int Limit)>();
        var cycleBelowMinDates = new List<(DateOnly Date, int Actual, int Required)>();
        var availableBelowMinDates = new List<(DateOnly Date, int Actual, int Required)>();
        var positionAvailableShortages = new Dictionary<string, List<(DateOnly Date, int Actual)>>(
            StringComparer.Ordinal
        );
        long requiredSlots = 0;

        for (var d = 0; d < days; d++)
        {
            var date = periodStart.AddDays(d);
            var demand = config.Demand.Resolve(date);
            if (!demand.IsWorking)
            {
                foreach (var employee in roster)
                {
                    if (TryGetCycleDay(cycles, employee.EmployeeId, date, out var cycleWorks) && cycleWorks)
                    {
                        AddDate(cycleUnavailableDates, employee.EmployeeId, date);
                    }
                }

                continue;
            }

            var intervalSlots = Math.Max(0, (demand.EndMinute - demand.StartMinute) / ScheduleTimeRules.StepMinutes);
            requiredSlots += (long)intervalSlots * Math.Max(0, demand.MinStaff);

            var cycleForcedWorkCount = 0;
            var cycleOffCount = 0;
            var availableCount = 0;
            var positionCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var employee in roster)
            {
                var fixedAbsence = IsFixedAbsence(request, employee.EmployeeId, date);
                var fixedWork = !fixedAbsence && TryGetFixedWork(request, employee.EmployeeId, date, out _);
                var isLoose = request.Area is null || request.Area.IsLoose(employee.EmployeeId, date);
                var withinAvailability = date >= employee.AvailableFrom && date <= employee.AvailableTo;
                var hasCycle = TryGetCycleDay(cycles, employee.EmployeeId, date, out var cycleWorks);

                if (hasCycle && cycleWorks)
                {
                    cycleForcedWorkCount++;
                    if (!fixedWork && isLoose && (fixedAbsence || !withinAvailability))
                    {
                        AddDate(cycleUnavailableDates, employee.EmployeeId, date);
                    }
                }
                else if (hasCycle)
                {
                    cycleOffCount++;
                }

                var canWork =
                    fixedWork || (isLoose && !fixedAbsence && withinAvailability && (!hasCycle || cycleWorks));
                if (!canWork)
                {
                    continue;
                }

                availableCount++;
                foreach (var requirement in positionRequirements)
                {
                    if (
                        !globallyShortPositions.Contains(requirement.Position)
                        && string.Equals(employee.Position, requirement.Position, StringComparison.Ordinal)
                    )
                    {
                        positionCounts[requirement.Position] =
                            positionCounts.GetValueOrDefault(requirement.Position) + 1;
                    }
                }
            }

            if (cycleForcedWorkCount > demand.MaxStaff)
            {
                cycleAboveMaxDates.Add((date, cycleForcedWorkCount, demand.MaxStaff));
            }

            if (availableCount < demand.MinStaff)
            {
                if (cycleOffCount > 0)
                {
                    cycleBelowMinDates.Add((date, availableCount, demand.MinStaff));
                }
                else
                {
                    availableBelowMinDates.Add((date, availableCount, demand.MinStaff));
                }
            }

            foreach (var requirement in positionRequirements)
            {
                if (globallyShortPositions.Contains(requirement.Position))
                {
                    continue;
                }

                var count = positionCounts.GetValueOrDefault(requirement.Position);
                if (count < requirement.Minimum)
                {
                    if (!positionAvailableShortages.TryGetValue(requirement.Position, out var dates))
                    {
                        dates = [];
                        positionAvailableShortages[requirement.Position] = dates;
                    }

                    dates.Add((date, count));
                }
            }
        }

        foreach (var (employeeId, dates) in cycleUnavailableDates)
        {
            var employee = roster.First(item => item.EmployeeId == employeeId);
            var parameters = new List<InfeasibilityParameter>();
            if (cycles.TryGetValue(employeeId, out var cycle))
            {
                parameters.Add(CycleRuleParameter(employee.DisplayName, cycle));
            }

            parameters.Add(
                new InfeasibilityParameter(
                    InfeasibilityParameterCode.AvailabilityRange,
                    Date: employee.AvailableFrom,
                    Date2: employee.AvailableTo,
                    Subject: employee.DisplayName
                )
            );
            var firstDate = dates[0];
            var firstDemand = config.Demand.Resolve(firstDate);
            if (firstDemand.IsWorking)
            {
                parameters.Add(DemandDayParameter(firstDate, firstDemand));
            }

            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.CycleRequiresUnavailableWork,
                    Date: firstDate,
                    Subject: employee.DisplayName,
                    Count: dates.Count,
                    Parameters: parameters
                )
            );
        }

        if (cycleAboveMaxDates.Count > 0)
        {
            var first = cycleAboveMaxDates[0];
            var parameters = new List<InfeasibilityParameter>
            {
                DemandDayParameter(first.Date, config.Demand.Resolve(first.Date)),
            };
            parameters.AddRange(BuildCycleParameters(config, roster));
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.CycleForcesWorkAboveMaxStaff,
                    Date: first.Date,
                    Required: first.Required,
                    Limit: first.Limit,
                    Count: cycleAboveMaxDates.Count,
                    Parameters: parameters
                )
            );
        }

        if (cycleBelowMinDates.Count > 0)
        {
            var first = cycleBelowMinDates[0];
            var parameters = new List<InfeasibilityParameter>
            {
                DemandDayParameter(first.Date, config.Demand.Resolve(first.Date)),
            };
            parameters.AddRange(BuildCycleParameters(config, roster));
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.CycleLeavesBelowMinStaff,
                    Date: first.Date,
                    Actual: first.Actual,
                    Required: first.Required,
                    Count: cycleBelowMinDates.Count,
                    Parameters: parameters
                )
            );
        }

        if (availableBelowMinDates.Count > 0)
        {
            var first = availableBelowMinDates[0];
            var parameters = new List<InfeasibilityParameter>
            {
                DemandDayParameter(first.Date, config.Demand.Resolve(first.Date)),
                new(InfeasibilityParameterCode.RosterCount, First: roster.Count),
            };
            parameters.AddRange(restrictedAvailabilityParameters);
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.AvailableBelowDemand,
                    Date: first.Date,
                    Actual: first.Actual,
                    Required: first.Required,
                    Count: availableBelowMinDates.Count,
                    Parameters: parameters
                )
            );
        }

        foreach (var requirement in positionRequirements)
        {
            if (
                globallyShortPositions.Contains(requirement.Position)
                || !positionAvailableShortages.TryGetValue(requirement.Position, out var dates)
                || dates.Count == 0
            )
            {
                continue;
            }

            var positionStaffCount = roster.Count(employee =>
                string.Equals(employee.Position, requirement.Position, StringComparison.Ordinal)
            );
            var parameters = new List<InfeasibilityParameter>
            {
                DemandDayParameter(dates[0].Date, config.Demand.Resolve(dates[0].Date)),
                new(
                    InfeasibilityParameterCode.PositionRequirement,
                    Subject: requirement.Position,
                    First: requirement.Minimum
                ),
                new(
                    InfeasibilityParameterCode.PositionStaffCount,
                    Subject: requirement.Position,
                    First: positionStaffCount
                ),
            };
            parameters.AddRange(restrictedAvailabilityParameters);
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.PositionRequirementExceedsRoster,
                    Date: dates[0].Date,
                    Subject: requirement.Position,
                    Required: requirement.Minimum,
                    Actual: dates.Min(item => item.Actual),
                    Count: dates.Count,
                    Parameters: parameters
                )
            );
        }

        long totalCapacitySlots = 0;
        var maxWorkMinutes = config.Rules.MaxWorkMinutes;
        var maxDailyWorkMinutes =
            config.Rules.DailyHoursPriority == PriorityLevel.Mandatory ? config.Rules.MaxDailyWorkMinutes : null;
        foreach (var employee in roster)
        {
            long employeeDayCapacity = 0;
            for (var d = 0; d < days; d++)
            {
                var date = periodStart.AddDays(d);
                if (IsFixedAbsence(request, employee.EmployeeId, date))
                {
                    continue;
                }

                if (TryGetFixedWork(request, employee.EmployeeId, date, out var fixedAssignment))
                {
                    employeeDayCapacity += Math.Max(
                        0,
                        (fixedAssignment.DurationMinutes ?? 0) / ScheduleTimeRules.StepMinutes
                    );
                    continue;
                }

                if (request.Area is not null && !request.Area.IsLoose(employee.EmployeeId, date))
                {
                    continue;
                }

                var demand = config.Demand.Resolve(date);
                if (!demand.IsWorking || date < employee.AvailableFrom || date > employee.AvailableTo)
                {
                    continue;
                }

                if (TryGetCycleDay(cycles, employee.EmployeeId, date, out var cycleWorks) && !cycleWorks)
                {
                    continue;
                }

                var intervalSlots = Math.Max(
                    0,
                    (demand.EndMinute - demand.StartMinute) / ScheduleTimeRules.StepMinutes
                );
                var dayCapacity = Math.Min(maxSlots, intervalSlots);
                if (maxDailyWorkMinutes is int maxDaily)
                {
                    dayCapacity = Math.Min(dayCapacity, maxDaily / ScheduleTimeRules.StepMinutes);
                }

                employeeDayCapacity += dayCapacity;
            }

            var employeeCapacity = employeeDayCapacity;
            if (config.Rules.HoursPriority == PriorityLevel.Mandatory && maxWorkMinutes is int maxMinutes)
            {
                employeeCapacity = Math.Min(employeeCapacity, Math.Max(0, maxMinutes / ScheduleTimeRules.StepMinutes));
            }

            totalCapacitySlots += Math.Max(0, employeeCapacity);
        }

        if (totalCapacitySlots < requiredSlots)
        {
            var parameters = new List<InfeasibilityParameter>();
            parameters.AddRange(demandGroupParameters);
            parameters.Add(new InfeasibilityParameter(InfeasibilityParameterCode.RosterCount, First: roster.Count));
            if (config.Rules.HoursPriority == PriorityLevel.Mandatory && maxWorkMinutes is int maxMinutes)
            {
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.MaxHoursPerEmployee,
                        First: maxMinutes,
                        Priority: config.Rules.HoursPriority
                    )
                );
            }

            if (maxDailyWorkMinutes is int maxDaily)
            {
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.MaxHoursPerDay,
                        First: maxDaily,
                        Priority: config.Rules.DailyHoursPriority
                    )
                );
            }

            parameters.AddRange(restrictedAvailabilityParameters);
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.TotalWorkCapacityExceeded,
                    Required: (int)Math.Min(int.MaxValue, requiredSlots * ScheduleTimeRules.StepMinutes),
                    Actual: (int)Math.Min(int.MaxValue, totalCapacitySlots * ScheduleTimeRules.StepMinutes),
                    Parameters: parameters
                )
            );
        }

        return reasons;
    }

    private static InfeasibilityParameter DemandDayParameter(DateOnly date, DemandDay demand)
    {
        return new InfeasibilityParameter(
            InfeasibilityParameterCode.DemandDay,
            Date: date,
            First: demand.StartMinute,
            Second: demand.EndMinute,
            Third: demand.MinStaff,
            Fourth: demand.MaxStaff
        );
    }

    private static List<InfeasibilityParameter> BuildDemandGroupParameters(
        PlanningConfig config,
        DateOnly periodStart,
        int days
    )
    {
        var groups = new List<(int Start, int End, int Min, int Max, int Days)>();
        for (var d = 0; d < days; d++)
        {
            var demand = config.Demand.Resolve(periodStart.AddDays(d));
            if (!demand.IsWorking)
            {
                continue;
            }

            var index = groups.FindIndex(group =>
                group.Start == demand.StartMinute
                && group.End == demand.EndMinute
                && group.Min == demand.MinStaff
                && group.Max == demand.MaxStaff
            );
            if (index >= 0)
            {
                var group = groups[index];
                groups[index] = group with { Days = group.Days + 1 };
            }
            else
            {
                groups.Add((demand.StartMinute, demand.EndMinute, demand.MinStaff, demand.MaxStaff, 1));
            }
        }

        return groups
            .Select(group => new InfeasibilityParameter(
                InfeasibilityParameterCode.DemandGroup,
                First: group.Days,
                Second: group.Start,
                Third: group.End,
                Fourth: group.Min,
                Fifth: group.Max
            ))
            .ToList();
    }

    private static InfeasibilityParameter CycleRuleParameter(string employeeName, CycleRule cycle)
    {
        return new InfeasibilityParameter(
            InfeasibilityParameterCode.CycleRule,
            Date: cycle.AnchorDate,
            Subject: employeeName,
            First: cycle.WorkDays,
            Second: cycle.OffDays
        );
    }

    private static List<InfeasibilityParameter> BuildCycleParameters(
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster
    )
    {
        var cyclesByEmployee = config.Cycles.ToDictionary(cycle => cycle.EmployeeId);
        var parameters = new List<InfeasibilityParameter>();
        foreach (var employee in roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            if (cyclesByEmployee.TryGetValue(employee.EmployeeId, out var cycle))
            {
                parameters.Add(CycleRuleParameter(employee.DisplayName, cycle));
            }
        }

        return parameters;
    }

    private static List<InfeasibilityParameter> BuildRestrictedAvailabilityParameters(
        IReadOnlyList<VersionEmployee> roster,
        DateOnly periodStart,
        DateOnly periodEnd
    )
    {
        var parameters = new List<InfeasibilityParameter>();
        foreach (var employee in roster)
        {
            if (employee.AvailableFrom > periodStart || employee.AvailableTo < periodEnd)
            {
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.AvailabilityRange,
                        Date: employee.AvailableFrom,
                        Date2: employee.AvailableTo,
                        Subject: employee.DisplayName
                    )
                );
            }
        }

        return parameters;
    }

    private static void AddDate(Dictionary<Guid, List<DateOnly>> datesByEmployee, Guid employeeId, DateOnly date)
    {
        if (!datesByEmployee.TryGetValue(employeeId, out var dates))
        {
            dates = [];
            datesByEmployee[employeeId] = dates;
        }

        dates.Add(date);
    }

    private static bool TryGetCycleDay(
        IReadOnlyDictionary<Guid, CycleRule> cycles,
        Guid employeeId,
        DateOnly date,
        out bool isWork
    )
    {
        if (cycles.TryGetValue(employeeId, out var cycle) && date >= cycle.AnchorDate)
        {
            var cycleLength = cycle.WorkDays + cycle.OffDays;
            var offset = (date.DayNumber - cycle.AnchorDate.DayNumber) % cycleLength;
            isWork = offset < cycle.WorkDays;
            return true;
        }

        isWork = false;
        return false;
    }

    private static bool IsFixedAbsence(ScheduleOptimizationRequest request, Guid employeeId, DateOnly date)
    {
        return request.ExistingAssignments.TryGetValue((employeeId, date), out var assignment)
            && assignment.Status != AssignmentStatus.Work;
    }

    private static bool TryGetFixedWork(
        ScheduleOptimizationRequest request,
        Guid employeeId,
        DateOnly date,
        out ScheduleAssignment assignment
    )
    {
        assignment = null!;
        if (request.Area is null || request.Area.IsLoose(employeeId, date) || request.SourceAssignments is null)
        {
            return false;
        }

        if (
            !request.SourceAssignments.TryGetValue((employeeId, date), out var original)
            || original.Status != AssignmentStatus.Work
            || !ScheduleTimeRules.IsValidAssignment(original)
        )
        {
            return false;
        }

        assignment = original;
        return true;
    }
}
