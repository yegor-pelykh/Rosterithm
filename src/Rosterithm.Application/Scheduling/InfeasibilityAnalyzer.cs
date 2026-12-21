using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public static class InfeasibilityAnalyzer
{
    public static async Task<IReadOnlyList<InfeasibilityReason>> AnalyzeAsync(
        ScheduleOptimizationRequest request,
        IScheduleOptimizer optimizer,
        CancellationToken cancellationToken = default
    )
    {
        var reasons = Analyze(request).ToList();
        cancellationToken.ThrowIfCancellationRequested();
        if (reasons.Count > 0 || request.Roster.Count == 0)
        {
            return reasons;
        }

        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(TimeSpan.FromSeconds(12));
        var probes = ScheduleDiagnosticProbes.Build(request);
        foreach (var (relaxation, variant) in probes)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (budgetCts.IsCancellationRequested)
            {
                break;
            }

            OptimizationResult result;
            try
            {
                result = await optimizer.OptimizeAsync(variant, budgetCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (
                result.Status is not (OptimizationStatus.Optimal or OptimizationStatus.Feasible)
                || result.VerificationFindings.Count > 0
            )
            {
                continue;
            }

            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.RelaxationMakesFeasible,
                    Relaxation: relaxation,
                    Parameters: BuildRelaxationParameters(request, relaxation)
                )
            );
            if (reasons.Count >= 5)
            {
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return reasons;
    }

    private static IReadOnlyList<InfeasibilityParameter> BuildRelaxationParameters(
        ScheduleOptimizationRequest request,
        InfeasibilityRelaxation relaxation
    )
    {
        var config = request.Config;
        var rules = config.Rules;
        var parameters = new List<InfeasibilityParameter>();
        switch (relaxation)
        {
            case InfeasibilityRelaxation.MandatoryHoursRules:
                AddRuleParameters(
                    parameters,
                    rules.MinWorkMinutes,
                    rules.MaxWorkMinutes,
                    rules.HoursPriority,
                    InfeasibilityParameterCode.MinHoursPerEmployee,
                    InfeasibilityParameterCode.MaxHoursPerEmployee
                );
                break;
            case InfeasibilityRelaxation.MandatoryDailyHoursRules:
                AddRuleParameters(
                    parameters,
                    rules.MinDailyWorkMinutes,
                    rules.MaxDailyWorkMinutes,
                    rules.DailyHoursPriority,
                    InfeasibilityParameterCode.MinHoursPerDay,
                    InfeasibilityParameterCode.MaxHoursPerDay
                );
                break;
            case InfeasibilityRelaxation.MandatoryWorkDaysRules:
                if (rules.MinWorkDays is int minDays)
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.MinDaysPerEmployee,
                            First: minDays,
                            Priority: rules.DaysPriority
                        )
                    );
                }

                if (rules.MaxWorkDays is int maxDays)
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.MaxDaysPerEmployee,
                            First: maxDays,
                            Priority: rules.DaysPriority
                        )
                    );
                }

                break;
            case InfeasibilityRelaxation.MandatoryMaxConsecutiveRule:
                if (rules.MaxConsecutiveDays is int maxConsecutive)
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.MaxConsecutiveDays,
                            First: maxConsecutive,
                            Priority: rules.MaxConsecutivePriority
                        )
                    );
                }

                break;
            case InfeasibilityRelaxation.MandatoryRestRule:
                if (rules.MinRestMinutes > 0)
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.RuleLimit,
                            Subject: "minRest",
                            First: rules.MinRestMinutes,
                            Second: (int)rules.MinRestUnit
                        )
                    );
                }

                break;
            case InfeasibilityRelaxation.JointRules:
                foreach (var rule in config.JointRules.Where(rule => rule.Priority == PriorityLevel.Mandatory))
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.RuleLimit,
                            Subject: "jointRule",
                            First: (int)rule.Type,
                            Priority: rule.Priority
                        )
                    );
                }

                break;
            case InfeasibilityRelaxation.Cycles:
                parameters.AddRange(BuildCycleParameters(config, request.Roster));
                break;
            case InfeasibilityRelaxation.PositionRequirements:
                foreach (var requirement in config.Demand.Positions.Where(item => item.Minimum > 0))
                {
                    parameters.Add(
                        new InfeasibilityParameter(
                            InfeasibilityParameterCode.PositionRequirement,
                            Subject: requirement.Position,
                            First: requirement.Minimum
                        )
                    );
                }

                break;
            case InfeasibilityRelaxation.Availability:
                var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
                var periodEnd = ScheduleValidator.GetPeriodEndExclusive(request.Year, request.Month).AddDays(-1);
                parameters.AddRange(BuildRestrictedAvailabilityParameters(request.Roster, periodStart, periodEnd));
                break;
            case InfeasibilityRelaxation.DemandMaxStaff:
            case InfeasibilityRelaxation.DemandMinStaff:
            case InfeasibilityRelaxation.DemandHours:
                var days = ScheduleValidator.GetDaysInPeriod(request.Year, request.Month);
                parameters.AddRange(
                    BuildDemandGroupParameters(
                        config,
                        ScheduleValidator.GetPeriodStart(request.Year, request.Month),
                        days
                    )
                );
                break;
        }

        return parameters;
    }

    private static void AddRuleParameters(
        List<InfeasibilityParameter> parameters,
        int? minMinutes,
        int? maxMinutes,
        PriorityLevel priority,
        InfeasibilityParameterCode minCode,
        InfeasibilityParameterCode maxCode
    )
    {
        if (minMinutes is int min)
        {
            parameters.Add(new InfeasibilityParameter(minCode, First: min, Priority: priority));
        }

        if (maxMinutes is int max)
        {
            parameters.Add(new InfeasibilityParameter(maxCode, First: max, Priority: priority));
        }
    }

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

        AppendRuleAndDataDiagnostics(
            request,
            config,
            roster,
            days,
            periodStart,
            cycles,
            maxSlots,
            demandGroupParameters,
            reasons
        );

        return reasons;
    }

    private static void AppendRuleAndDataDiagnostics(
        ScheduleOptimizationRequest request,
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster,
        int days,
        DateOnly periodStart,
        IReadOnlyDictionary<Guid, CycleRule> cycles,
        int technicalMaxSlots,
        IReadOnlyList<InfeasibilityParameter> demandGroupParameters,
        List<InfeasibilityReason> reasons
    )
    {
        var rules = config.Rules;
        var minDailyMandatory = rules.DailyHoursPriority == PriorityLevel.Mandatory ? rules.MinDailyWorkMinutes : null;
        var maxDailyMandatory = rules.DailyHoursPriority == PriorityLevel.Mandatory ? rules.MaxDailyWorkMinutes : null;
        var minMonthlyMandatory = rules.HoursPriority == PriorityLevel.Mandatory ? rules.MinWorkMinutes : null;
        var maxMonthlyMandatory = rules.HoursPriority == PriorityLevel.Mandatory ? rules.MaxWorkMinutes : null;
        var minDaysMandatory = rules.DaysPriority == PriorityLevel.Mandatory ? rules.MinWorkDays : null;
        var maxDaysMandatory = rules.DaysPriority == PriorityLevel.Mandatory ? rules.MaxWorkDays : null;
        var maxConsecutiveMandatory =
            rules.MaxConsecutivePriority == PriorityLevel.Mandatory ? rules.MaxConsecutiveDays : null;

        var minDailySlots = minDailyMandatory is int minDailyValue ? minDailyValue / ScheduleTimeRules.StepMinutes : 0;
        var maxDailySlots = maxDailyMandatory is int maxDailyValue
            ? maxDailyValue / ScheduleTimeRules.StepMinutes
            : technicalMaxSlots;

        if (minDailyMandatory is int mandatoryMinDaily && minDailySlots > 0)
        {
            DateOnly? firstDate = null;
            var mismatchCount = 0;
            var firstIntervalMinutes = 0;
            for (var d = 0; d < days; d++)
            {
                var demandDate = periodStart.AddDays(d);
                var demand = config.Demand.Resolve(demandDate);
                if (!demand.IsWorking || demand.MinStaff <= 0)
                {
                    continue;
                }

                var intervalSlots = Math.Max(
                    0,
                    (demand.EndMinute - demand.StartMinute) / ScheduleTimeRules.StepMinutes
                );
                if (intervalSlots >= minDailySlots)
                {
                    continue;
                }

                var fixedWorkCover = roster.Count(employee =>
                    TryGetFixedWork(request, employee.EmployeeId, demandDate, out var assignment)
                    && (assignment.DurationMinutes ?? 0) >= mandatoryMinDaily
                );
                if (fixedWorkCover >= demand.MinStaff)
                {
                    continue;
                }

                mismatchCount++;
                if (firstDate is null)
                {
                    firstDate = demandDate;
                    firstIntervalMinutes = intervalSlots * ScheduleTimeRules.StepMinutes;
                }
            }

            if (firstDate is DateOnly demandDateValue)
            {
                var demandDay = config.Demand.Resolve(demandDateValue);
                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.MinDailyHoursExceedsDemandWindow,
                        Date: demandDateValue,
                        Required: mandatoryMinDaily,
                        Actual: firstIntervalMinutes,
                        Count: mismatchCount,
                        Parameters:
                        [
                            DemandDayParameter(demandDateValue, demandDay),
                            new InfeasibilityParameter(
                                InfeasibilityParameterCode.MinHoursPerDay,
                                First: mandatoryMinDaily,
                                Priority: rules.DailyHoursPriority
                            ),
                        ]
                    )
                );
            }
        }

        var fixedViolations = new List<FixedViolation>();
        foreach (var employee in roster)
        {
            var capacities = new List<int>(days);
            var possibleDays = 0;
            var fixedSlotsTotal = 0;
            DateOnly? firstFixedDate = null;
            ScheduleAssignment? firstFixedAssignment = null;

            for (var d = 0; d < days; d++)
            {
                var date = periodStart.AddDays(d);
                var profile = GetDayProfile(
                    request,
                    config,
                    cycles,
                    employee,
                    date,
                    minDailySlots,
                    maxDailySlots,
                    technicalMaxSlots
                );
                if (profile.HasFixedWork)
                {
                    TryGetFixedWork(request, employee.EmployeeId, date, out var assignment);
                    var fixedSlots = Math.Max(0, (assignment.DurationMinutes ?? 0) / ScheduleTimeRules.StepMinutes);
                    fixedSlotsTotal += fixedSlots;
                    firstFixedDate ??= date;
                    firstFixedAssignment ??= assignment;
                    if (minDailyMandatory is int minDailyLimit && fixedSlots * 30 < minDailyLimit)
                    {
                        fixedViolations.Add(
                            new FixedViolation(
                                employee.DisplayName,
                                date,
                                "minDaily",
                                fixedSlots * 30,
                                minDailyLimit,
                                assignment
                            )
                        );
                    }

                    if (maxDailyMandatory is int maxDailyLimit && fixedSlots * 30 > maxDailyLimit)
                    {
                        fixedViolations.Add(
                            new FixedViolation(
                                employee.DisplayName,
                                date,
                                "maxDaily",
                                fixedSlots * 30,
                                maxDailyLimit,
                                assignment
                            )
                        );
                    }
                }

                if (profile.CanWorkDay)
                {
                    possibleDays++;
                }

                if (profile.CapacitySlots > 0)
                {
                    capacities.Add(profile.CapacitySlots);
                }
            }

            if (maxMonthlyMandatory is int maxMonthlyLimit && fixedSlotsTotal * 30 > maxMonthlyLimit)
            {
                fixedViolations.Add(
                    new FixedViolation(
                        employee.DisplayName,
                        firstFixedDate,
                        "maxMonthly",
                        fixedSlotsTotal * 30,
                        maxMonthlyLimit,
                        firstFixedAssignment
                    )
                );
            }

            if (minMonthlyMandatory is int minMonthlyLimit)
            {
                var limitSlots = minMonthlyLimit / ScheduleTimeRules.StepMinutes;
                if (maxDaysMandatory is int maxDays)
                {
                    capacities = capacities.OrderByDescending(value => value).Take(maxDays).ToList();
                }

                var capacitySlots = capacities.Sum();
                if (capacitySlots < limitSlots)
                {
                    var parameters = new List<InfeasibilityParameter>
                    {
                        new(
                            InfeasibilityParameterCode.MinHoursPerEmployee,
                            First: minMonthlyLimit,
                            Priority: rules.HoursPriority
                        ),
                    };
                    if (maxDailyMandatory is int maxDaily)
                    {
                        parameters.Add(
                            new InfeasibilityParameter(
                                InfeasibilityParameterCode.MaxHoursPerDay,
                                First: maxDaily,
                                Priority: rules.DailyHoursPriority
                            )
                        );
                    }

                    if (maxDaysMandatory is int maxDaysLimit)
                    {
                        parameters.Add(
                            new InfeasibilityParameter(
                                InfeasibilityParameterCode.MaxDaysPerEmployee,
                                First: maxDaysLimit,
                                Priority: rules.DaysPriority
                            )
                        );
                    }

                    if (employee.AvailableFrom > periodStart || employee.AvailableTo < periodStart.AddDays(days - 1))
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

                    if (cycles.TryGetValue(employee.EmployeeId, out var employeeCycle))
                    {
                        parameters.Add(CycleRuleParameter(employee.DisplayName, employeeCycle));
                    }

                    reasons.Add(
                        new InfeasibilityReason(
                            InfeasibilityReasonCode.MandatoryMinHoursUnattainable,
                            Subject: employee.DisplayName,
                            Required: minMonthlyLimit,
                            Actual: capacitySlots * ScheduleTimeRules.StepMinutes,
                            Parameters: parameters
                        )
                    );
                }
            }

            if (minDaysMandatory is int minDaysLimit && possibleDays < minDaysLimit)
            {
                var parameters = new List<InfeasibilityParameter>
                {
                    new(
                        InfeasibilityParameterCode.MinDaysPerEmployee,
                        First: minDaysLimit,
                        Priority: rules.DaysPriority
                    ),
                };
                if (employee.AvailableFrom > periodStart || employee.AvailableTo < periodStart.AddDays(days - 1))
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

                if (cycles.TryGetValue(employee.EmployeeId, out var employeeCycle))
                {
                    parameters.Add(CycleRuleParameter(employee.DisplayName, employeeCycle));
                }

                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.MandatoryMinDaysUnattainable,
                        Subject: employee.DisplayName,
                        Required: minDaysLimit,
                        Actual: possibleDays,
                        Parameters: parameters
                    )
                );
            }
        }

        foreach (var group in fixedViolations.GroupBy(item => (item.Employee, item.Rule)))
        {
            var first = group.First();
            var ruleParameters = new List<InfeasibilityParameter>
            {
                new(
                    InfeasibilityParameterCode.FixedAssignment,
                    Date: first.Date,
                    Subject: first.Employee,
                    First: first.Assignment?.StartMinute,
                    Second: first.Assignment?.DurationMinutes
                ),
            };
            InfeasibilityParameter ruleParameter;
            if (first.Rule == "minDaily")
            {
                ruleParameter = new InfeasibilityParameter(
                    InfeasibilityParameterCode.MinHoursPerDay,
                    First: first.Limit,
                    Priority: rules.DailyHoursPriority
                );
            }
            else if (first.Rule == "maxDaily")
            {
                ruleParameter = new InfeasibilityParameter(
                    InfeasibilityParameterCode.MaxHoursPerDay,
                    First: first.Limit,
                    Priority: rules.DailyHoursPriority
                );
            }
            else
            {
                ruleParameter = new InfeasibilityParameter(
                    InfeasibilityParameterCode.MaxHoursPerEmployee,
                    First: first.Limit,
                    Priority: rules.HoursPriority
                );
            }

            ruleParameters.Add(ruleParameter);
            reasons.Add(
                new InfeasibilityReason(
                    InfeasibilityReasonCode.FixedAssignmentViolatesRule,
                    Date: first.Rule == "maxMonthly" ? null : first.Date,
                    Subject: first.Employee,
                    Required: first.Actual,
                    Limit: first.Limit,
                    Count: group.Count(),
                    Parameters: ruleParameters
                )
            );
        }

        var maxDemandHoursSlots = 0L;
        var maxDemandWorkDays = 0L;
        var totalDemandMinStaffDays = 0L;
        for (var d = 0; d < days; d++)
        {
            var date = periodStart.AddDays(d);
            var demand = config.Demand.Resolve(date);
            if (!demand.IsWorking)
            {
                continue;
            }

            var intervalSlots = Math.Max(0, (demand.EndMinute - demand.StartMinute) / ScheduleTimeRules.StepMinutes);
            maxDemandHoursSlots += (long)intervalSlots * Math.Max(0, demand.MaxStaff);
            totalDemandMinStaffDays += Math.Max(0, demand.MinStaff);

            var fixedWorkCount = 0;
            var looseCount = 0;
            foreach (var employee in roster)
            {
                var profile = GetDayProfile(
                    request,
                    config,
                    cycles,
                    employee,
                    date,
                    minDailySlots,
                    maxDailySlots,
                    technicalMaxSlots
                );
                if (profile.HasFixedWork && profile.CapacitySlots > 0)
                {
                    fixedWorkCount++;
                }
                else if (profile.CanWorkDay)
                {
                    looseCount++;
                }
            }

            maxDemandWorkDays += fixedWorkCount + Math.Min(Math.Max(0, demand.MaxStaff), looseCount);
        }

        if (minMonthlyMandatory is int requiredPerEmployee)
        {
            var requiredSlots = (long)roster.Count * (requiredPerEmployee / ScheduleTimeRules.StepMinutes);
            if (requiredSlots > maxDemandHoursSlots)
            {
                var parameters = new List<InfeasibilityParameter>();
                parameters.AddRange(demandGroupParameters);
                parameters.Add(new InfeasibilityParameter(InfeasibilityParameterCode.RosterCount, First: roster.Count));
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.MinHoursPerEmployee,
                        First: requiredPerEmployee,
                        Priority: rules.HoursPriority
                    )
                );
                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.MandatoryMinHoursExceedDemandCapacity,
                        Required: (int)Math.Min(int.MaxValue, requiredSlots * ScheduleTimeRules.StepMinutes),
                        Actual: (int)Math.Min(int.MaxValue, maxDemandHoursSlots * ScheduleTimeRules.StepMinutes),
                        Parameters: parameters
                    )
                );
            }
        }

        if (minDaysMandatory is int requiredMinDays && roster.Count > 0)
        {
            var requiredWorkDays = (long)roster.Count * requiredMinDays;
            if (requiredWorkDays > maxDemandWorkDays)
            {
                var parameters = new List<InfeasibilityParameter>();
                parameters.AddRange(demandGroupParameters);
                parameters.Add(new InfeasibilityParameter(InfeasibilityParameterCode.RosterCount, First: roster.Count));
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.MinDaysPerEmployee,
                        First: requiredMinDays,
                        Priority: rules.DaysPriority
                    )
                );
                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.MandatoryMinDaysExceedDemandCapacity,
                        Required: (int)Math.Min(int.MaxValue, requiredWorkDays),
                        Actual: (int)Math.Min(int.MaxValue, maxDemandWorkDays),
                        Parameters: parameters
                    )
                );
            }
        }

        if (maxDaysMandatory is int limitMaxDays && roster.Count > 0)
        {
            long possibleEmployeeDays = 0;
            foreach (var employee in roster)
            {
                var possibleDays = 0;
                for (var d = 0; d < days; d++)
                {
                    var date = periodStart.AddDays(d);
                    var profile = GetDayProfile(
                        request,
                        config,
                        cycles,
                        employee,
                        date,
                        minDailySlots,
                        maxDailySlots,
                        technicalMaxSlots
                    );
                    if (profile.CanWorkDay)
                    {
                        possibleDays++;
                    }
                }

                possibleEmployeeDays += Math.Min(limitMaxDays, possibleDays);
            }

            if (totalDemandMinStaffDays > possibleEmployeeDays)
            {
                var parameters = new List<InfeasibilityParameter>();
                parameters.AddRange(demandGroupParameters);
                parameters.Add(new InfeasibilityParameter(InfeasibilityParameterCode.RosterCount, First: roster.Count));
                parameters.Add(
                    new InfeasibilityParameter(
                        InfeasibilityParameterCode.MaxDaysPerEmployee,
                        First: limitMaxDays,
                        Priority: rules.DaysPriority
                    )
                );
                reasons.Add(
                    new InfeasibilityReason(
                        InfeasibilityReasonCode.MandatoryMaxDaysInsufficient,
                        Required: (int)Math.Min(int.MaxValue, totalDemandMinStaffDays),
                        Actual: (int)Math.Min(int.MaxValue, possibleEmployeeDays),
                        Limit: limitMaxDays,
                        Parameters: parameters
                    )
                );
            }
        }

        if (maxConsecutiveMandatory is int maxConsecutive && maxConsecutive > 0 && maxConsecutive < days)
        {
            InfeasibilityReason? worst = null;
            var worstDeficit = 0;
            for (var start = 0; start + maxConsecutive < days; start++)
            {
                var windowEnd = start + maxConsecutive;
                var requiredInWindow = 0;
                for (var d = start; d <= windowEnd; d++)
                {
                    var demand = config.Demand.Resolve(periodStart.AddDays(d));
                    if (demand.IsWorking)
                    {
                        requiredInWindow += Math.Max(0, demand.MinStaff);
                    }
                }

                if (requiredInWindow <= 0)
                {
                    continue;
                }

                var capacityInWindow = 0;
                foreach (var employee in roster)
                {
                    var possibleInWindow = 0;
                    for (var d = start; d <= windowEnd; d++)
                    {
                        var profile = GetDayProfile(
                            request,
                            config,
                            cycles,
                            employee,
                            periodStart.AddDays(d),
                            minDailySlots,
                            maxDailySlots,
                            technicalMaxSlots
                        );
                        if (profile.CanWorkDay)
                        {
                            possibleInWindow++;
                        }
                    }

                    capacityInWindow += Math.Min(maxConsecutive, possibleInWindow);
                }

                var deficit = requiredInWindow - capacityInWindow;
                if (deficit > worstDeficit)
                {
                    worstDeficit = deficit;
                    var startDate = periodStart.AddDays(start);
                    var endDate = periodStart.AddDays(windowEnd);
                    var parameters = new List<InfeasibilityParameter>
                    {
                        new(
                            InfeasibilityParameterCode.MaxConsecutiveDays,
                            First: maxConsecutive,
                            Priority: rules.MaxConsecutivePriority
                        ),
                        new(InfeasibilityParameterCode.RosterCount, First: roster.Count),
                    };
                    parameters.AddRange(demandGroupParameters);
                    worst = new InfeasibilityReason(
                        InfeasibilityReasonCode.MandatoryMaxConsecutiveConflict,
                        Date: startDate,
                        Date2: endDate,
                        Required: requiredInWindow,
                        Actual: capacityInWindow,
                        Limit: maxConsecutive,
                        Parameters: parameters
                    );
                }
            }

            if (worst is not null)
            {
                reasons.Add(worst);
            }
        }
    }

    private static (int CapacitySlots, bool CanWorkDay, bool HasFixedWork) GetDayProfile(
        ScheduleOptimizationRequest request,
        PlanningConfig config,
        IReadOnlyDictionary<Guid, CycleRule> cycles,
        VersionEmployee employee,
        DateOnly date,
        int minDailySlots,
        int maxDailySlots,
        int technicalMaxSlots
    )
    {
        if (IsFixedAbsence(request, employee.EmployeeId, date))
        {
            return (0, false, false);
        }

        var isLoose = request.Area is null || request.Area.IsLoose(employee.EmployeeId, date);
        if (!isLoose)
        {
            if (!TryGetFixedWork(request, employee.EmployeeId, date, out var assignment))
            {
                return (0, false, false);
            }

            var fixedSlots = Math.Max(0, (assignment.DurationMinutes ?? 0) / ScheduleTimeRules.StepMinutes);
            return (fixedSlots, fixedSlots > 0, true);
        }

        var demand = config.Demand.Resolve(date);
        if (!demand.IsWorking || date < employee.AvailableFrom || date > employee.AvailableTo)
        {
            return (0, false, false);
        }

        if (TryGetCycleDay(cycles, employee.EmployeeId, date, out var cycleWorks) && !cycleWorks)
        {
            return (0, false, false);
        }

        var intervalSlots = Math.Max(0, (demand.EndMinute - demand.StartMinute) / ScheduleTimeRules.StepMinutes);
        var capacitySlots = Math.Min(Math.Min(technicalMaxSlots, intervalSlots), maxDailySlots);
        if (capacitySlots <= 0 || capacitySlots < minDailySlots)
        {
            return (0, false, false);
        }

        return (capacitySlots, true, false);
    }

    private sealed record FixedViolation(
        string Employee,
        DateOnly? Date,
        string Rule,
        int Actual,
        int Limit,
        ScheduleAssignment? Assignment
    );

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
