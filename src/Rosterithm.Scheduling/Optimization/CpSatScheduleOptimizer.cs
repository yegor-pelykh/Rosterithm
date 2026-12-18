using Google.OrTools.Sat;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;
using Rosterithm.Scheduling.Evaluation;

namespace Rosterithm.Scheduling.Optimization;

public sealed class CpSatScheduleOptimizer : IScheduleOptimizer
{
    public async Task<OptimizationResult> OptimizeAsync(
        ScheduleOptimizationRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Cancelled();
        }

        try
        {
            var model = new CpModel();
            var variables = BuildModel(model, request);
            // Building the model can take noticeable time and is not cancellable itself;
            // never start the solver if cancellation was requested while building.
            if (cancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            var workers = Math.Min(8, Math.Max(1, Environment.ProcessorCount));
            var solver = new CpSolver
            {
                StringParameters =
                    $"max_time_in_seconds:{request.Config.TimeLimitSeconds} num_search_workers:{workers} random_seed:1",
            };

            var cancelRequested = false;
            using var registration = cancellationToken.Register(() =>
            {
                cancelRequested = true;
                solver.StopSearch();
            });
            if (cancelRequested || cancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            var status = await Task.Run(() => solver.Solve(model), CancellationToken.None).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || cancelRequested)
            {
                return Cancelled();
            }

            if (status == CpSolverStatus.ModelInvalid)
            {
                return Error("model_invalid");
            }

            if (status is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
            {
                var workAssignments = ExtractAssignments(solver, variables, request);
                var fullAssignments = PlanningEvaluator.CombineAssignments(request, workAssignments);
                var evaluation = PlanningEvaluator.Evaluate(request, fullAssignments);
                var mapped =
                    status == CpSolverStatus.Optimal ? OptimizationStatus.Optimal : OptimizationStatus.Feasible;
                return new OptimizationResult(
                    mapped,
                    workAssignments,
                    solver.ObjectiveValue,
                    solver.BestObjectiveBound,
                    solver.WallTime(),
                    evaluation.HardFindings,
                    evaluation.Fairness,
                    evaluation.SoftViolations
                );
            }

            if (status == CpSolverStatus.Infeasible)
            {
                return new OptimizationResult(
                    OptimizationStatus.Infeasible,
                    new Dictionary<(Guid, DateOnly), ScheduleAssignment>(),
                    0,
                    0,
                    solver.WallTime(),
                    [],
                    null,
                    []
                );
            }

            return new OptimizationResult(
                OptimizationStatus.Unknown,
                new Dictionary<(Guid, DateOnly), ScheduleAssignment>(),
                double.NaN,
                double.NaN,
                solver.WallTime(),
                [],
                null,
                []
            );
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    private static OptimizationResult Cancelled()
    {
        return new OptimizationResult(
            OptimizationStatus.Cancelled,
            new Dictionary<(Guid, DateOnly), ScheduleAssignment>(),
            0,
            0,
            0,
            [],
            null,
            []
        );
    }

    private static OptimizationResult Error(string message)
    {
        return new OptimizationResult(
            OptimizationStatus.Error,
            new Dictionary<(Guid, DateOnly), ScheduleAssignment>(),
            0,
            0,
            0,
            [],
            null,
            [],
            message
        );
    }

    private static ModelVariables BuildModel(CpModel model, ScheduleOptimizationRequest request)
    {
        var employees = request.Roster;
        var employeeCount = employees.Count;
        var days = ScheduleValidator.GetDaysInPeriod(request.Year, request.Month);
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var maxSlots = request.Parameters.MaxShiftMinutes / ScheduleTimeRules.StepMinutes;
        var maxEndBoundary = 47 + maxSlots;
        var config = request.Config;

        var work = new BoolVar[employeeCount, days];
        var workDay = new BoolVar[employeeCount, days];
        var spillNextDay = new BoolVar[employeeCount, days];
        var started = new BoolVar[employeeCount, days, 48];
        var endedBy = new BoolVar[employeeCount, days, maxEndBoundary + 1];

        var sourceAssignments = request.SourceAssignments;
        var area = request.Area;
        var loose = new bool[employeeCount, days];
        var fixedWork = new ScheduleAssignment?[employeeCount, days];
        var priorSpill = new int[employeeCount];
        if (request.Context is not null)
        {
            for (var e = 0; e < employeeCount; e++)
            {
                priorSpill[e] = Math.Clamp(
                    request.Context.PriorSpillSlots.GetValueOrDefault(employees[e].EmployeeId, 0),
                    0,
                    48
                );
            }
        }

        for (var e = 0; e < employeeCount; e++)
        {
            for (var d = 0; d < days; d++)
            {
                var cellDate = periodStart.AddDays(d);
                var fixedAbsence =
                    request.ExistingAssignments.TryGetValue((employees[e].EmployeeId, cellDate), out var existing)
                    && existing.Status != AssignmentStatus.Work;
                if (fixedAbsence)
                {
                    loose[e, d] = false;
                }
                else if (area is null || area.IsLoose(employees[e].EmployeeId, cellDate))
                {
                    loose[e, d] = true;
                }
                else
                {
                    loose[e, d] = false;
                    if (
                        sourceAssignments is not null
                        && sourceAssignments.TryGetValue((employees[e].EmployeeId, cellDate), out var original)
                        && original.Status == AssignmentStatus.Work
                        && ScheduleTimeRules.IsValidAssignment(original)
                    )
                    {
                        fixedWork[e, d] = original;
                    }
                }
            }
        }

        for (var e = 0; e < employeeCount; e++)
        {
            for (var d = 0; d < days; d++)
            {
                work[e, d] = model.NewBoolVar($"w_{e}_{d}");
                workDay[e, d] = model.NewBoolVar($"wd_{e}_{d}");
                spillNextDay[e, d] = model.NewBoolVar($"sp_{e}_{d}");

                for (var s = 0; s < 48; s++)
                {
                    started[e, d, s] = model.NewBoolVar($"st_{e}_{d}_{s}");
                }

                for (var b = 1; b <= maxEndBoundary; b++)
                {
                    endedBy[e, d, b] = model.NewBoolVar($"en_{e}_{d}_{b}");
                }

                for (var s = 0; s < 47; s++)
                {
                    model.Add(started[e, d, s] <= started[e, d, s + 1]);
                }

                model.Add(started[e, d, 47] == work[e, d]);

                for (var b = 1; b < maxEndBoundary; b++)
                {
                    model.Add(endedBy[e, d, b] <= endedBy[e, d, b + 1]);
                }

                model.Add(endedBy[e, d, maxEndBoundary] == work[e, d]);

                var startedVars = new List<LinearExpr>(48);
                var endedVars = new List<LinearExpr>(maxEndBoundary);
                for (var s = 0; s < 48; s++)
                    startedVars.Add(started[e, d, s]);
                for (var b = 1; b <= maxEndBoundary; b++)
                    endedVars.Add(endedBy[e, d, b]);

                var durationDiffVars = new List<LinearExpr>(endedVars.Count + startedVars.Count);
                var durationDiffCoeffs = new List<long>(endedVars.Count + startedVars.Count);
                durationDiffVars.AddRange(endedVars);
                durationDiffCoeffs.AddRange(Enumerable.Repeat(1L, endedVars.Count));
                durationDiffVars.AddRange(startedVars);
                durationDiffCoeffs.AddRange(Enumerable.Repeat(-1L, startedVars.Count));
                var durationDiff = LinearExpr.WeightedSum(durationDiffVars, durationDiffCoeffs);
                model.Add(durationDiff >= 0);
                model.Add(durationDiff <= maxSlots - 1);

                var diffSpillVars = new List<LinearExpr> { work[e, d], endedBy[e, d, 48] };
                var spillExpr = LinearExpr.WeightedSum(diffSpillVars, new long[] { 1, -1 });
                model.Add(spillNextDay[e, d] == spillExpr);

                if (d == 0)
                {
                    if (priorSpill[e] > 0)
                    {
                        model.Add(workDay[e, d] == 1);
                    }
                    else
                    {
                        model.Add(workDay[e, d] == work[e, d]);
                    }
                }
                else
                {
                    var spillPrevious = spillNextDay[e, d - 1];
                    model.Add(workDay[e, d] >= work[e, d]);
                    model.Add(workDay[e, d] >= spillPrevious);
                    model.Add(workDay[e, d] <= work[e, d] + spillPrevious);
                }
            }
        }

        // Dates on which no work may be performed for loose cells, and exact fixations outside the area.
        for (var d = 0; d < days; d++)
        {
            var date = periodStart.AddDays(d);
            var demand = config.Demand.Resolve(date);
            for (var e = 0; e < employeeCount; e++)
            {
                var employee = employees[e];
                var fixedAbsence =
                    request.ExistingAssignments.TryGetValue((employee.EmployeeId, date), out var existing)
                    && existing.Status != AssignmentStatus.Work;
                if (fixedAbsence)
                {
                    model.Add(workDay[e, d] == 0);
                    continue;
                }

                if (!loose[e, d])
                {
                    if (fixedWork[e, d] is { } original)
                    {
                        FixWorkAssignment(model, work, started, endedBy, e, d, original, maxEndBoundary);
                    }
                    else
                    {
                        model.Add(work[e, d] == 0);
                    }

                    continue;
                }

                var allowed = demand.IsWorking && date >= employee.AvailableFrom && date <= employee.AvailableTo;
                if (!allowed)
                {
                    model.Add(workDay[e, d] == 0);
                }
            }
        }

        // A new shift may not cross the boundary of the loose area into a fixed cell.
        for (var e = 0; e < employeeCount; e++)
        {
            for (var d = 0; d < days - 1; d++)
            {
                if (loose[e, d] && !loose[e, d + 1])
                {
                    model.Add(spillNextDay[e, d] == 0);
                }
            }
        }

        // Work is allowed only during configured working intervals of each date.
        var workingSlot = new bool[days, 48];
        for (var d = 0; d < days; d++)
        {
            var demand = config.Demand.Resolve(periodStart.AddDays(d));
            if (demand.IsWorking)
            {
                var firstSlot = demand.StartMinute / 30;
                var lastSlot = demand.EndMinute / 30;
                for (var slot = firstSlot; slot < lastSlot; slot++)
                {
                    workingSlot[d, slot] = true;
                }
            }
        }

        for (var d = 0; d < days; d++)
        {
            for (var slot = 0; slot < 48; slot++)
            {
                if (workingSlot[d, slot])
                {
                    continue;
                }

                for (var e = 0; e < employeeCount; e++)
                {
                    var variables = new List<LinearExpr>();
                    var coefficients = new List<long>();
                    AppendActiveTerms(
                        work,
                        started,
                        endedBy,
                        spillNextDay,
                        e,
                        d,
                        slot,
                        maxSlots,
                        variables,
                        coefficients
                    );
                    model.Add(LinearExpr.WeightedSum(variables, coefficients) == 0);
                }
            }
        }

        // Coverage and position requirements.
        for (var d = 0; d < days; d++)
        {
            var date = periodStart.AddDays(d);
            var demand = config.Demand.Resolve(date);
            if (!demand.IsWorking)
            {
                continue;
            }

            var firstSlot = demand.StartMinute / 30;
            var lastSlot = demand.EndMinute / 30;
            for (var slot = firstSlot; slot < lastSlot; slot++)
            {
                var coverageVars = new List<LinearExpr>();
                var coverageCoeffs = new List<long>();
                var positionCoverage = new Dictionary<string, (List<LinearExpr> Vars, List<long> Coeffs)>(
                    StringComparer.Ordinal
                );

                for (var e = 0; e < employeeCount; e++)
                {
                    AppendActiveTerms(
                        work,
                        started,
                        endedBy,
                        spillNextDay,
                        e,
                        d,
                        slot,
                        maxSlots,
                        coverageVars,
                        coverageCoeffs
                    );
                    if (d == 0 && slot < priorSpill[e])
                    {
                        coverageVars.Add(LinearExpr.Constant(1));
                        coverageCoeffs.Add(1);
                    }

                    if (config.Demand.Positions.Count > 0)
                    {
                        var position = employees[e].Position;
                        if (!positionCoverage.TryGetValue(position, out var positionTerms))
                        {
                            positionTerms = ([], []);
                            positionCoverage[position] = positionTerms;
                        }

                        AppendActiveTerms(
                            work,
                            started,
                            endedBy,
                            spillNextDay,
                            e,
                            d,
                            slot,
                            maxSlots,
                            positionTerms.Vars,
                            positionTerms.Coeffs
                        );
                        if (d == 0 && slot < priorSpill[e])
                        {
                            positionTerms.Vars.Add(LinearExpr.Constant(1));
                            positionTerms.Coeffs.Add(1);
                        }

                        positionCoverage[position] = positionTerms;
                    }
                }

                var coverage = LinearExpr.WeightedSum(coverageVars, coverageCoeffs);
                model.Add(coverage >= demand.MinStaff);
                model.Add(coverage <= demand.MaxStaff);

                foreach (var requirement in config.Demand.Positions.Where(item => item.Minimum > 0))
                {
                    if (
                        positionCoverage.TryGetValue(requirement.Position, out var positionTerms)
                        && positionTerms.Vars.Count > 0
                    )
                    {
                        model.Add(
                            LinearExpr.WeightedSum(positionTerms.Vars, positionTerms.Coeffs) >= requirement.Minimum
                        );
                    }
                    else
                    {
                        // Requirement cannot be satisfied by the current roster.
                        model.Add(LinearExpr.Constant(0) >= requirement.Minimum);
                    }
                }
            }
        }

        // Employee totals.
        var workUnits = new IntVar[employeeCount];
        var nightUnits = new IntVar[employeeCount];
        var workDaysCount = new IntVar[employeeCount];
        var weekendDaysCount = new IntVar[employeeCount];
        var nightSlotByDay = BuildNightSlots(days, periodStart, request.Parameters);

        for (var e = 0; e < employeeCount; e++)
        {
            var workAccumulator = new LinearAccumulator();
            var nightAccumulator = new LinearAccumulator();
            var priorWorkUnits = 0;
            var priorNightUnits = 0;
            var dayTerms = new List<LinearExpr>(days);
            var weekendTerms = new List<BoolVar>();

            for (var d = 0; d < days; d++)
            {
                dayTerms.Add(workDay[e, d]);
                var date = periodStart.AddDays(d);
                if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    weekendTerms.Add(workDay[e, d]);
                }

                for (var s = 0; s < 48; s++)
                {
                    var variables = new List<LinearExpr>();
                    var coefficients = new List<long>();
                    AppendActiveTerms(work, started, endedBy, spillNextDay, e, d, s, maxSlots, variables, coefficients);
                    workAccumulator.Add(variables, coefficients);
                    var isPriorSpill = d == 0 && s < priorSpill[e];
                    if (isPriorSpill)
                    {
                        priorWorkUnits++;
                    }

                    if (nightSlotByDay[d, s])
                    {
                        nightAccumulator.Add(variables, coefficients);
                        if (isPriorSpill)
                        {
                            priorNightUnits++;
                        }
                    }
                }
            }

            workUnits[e] = model.NewIntVar(0, days * 48, $"wu_{e}");
            model.Add(
                workUnits[e]
                    == LinearExpr.Sum(
                        new LinearExpr[] { workAccumulator.ToExpr(), LinearExpr.Constant(priorWorkUnits) }
                    )
            );
            nightUnits[e] = model.NewIntVar(0, days * 48, $"nu_{e}");
            model.Add(
                nightUnits[e]
                    == LinearExpr.Sum(
                        new LinearExpr[] { nightAccumulator.ToExpr(), LinearExpr.Constant(priorNightUnits) }
                    )
            );
            workDaysCount[e] = model.NewIntVar(0, days, $"dc_{e}");
            model.Add(workDaysCount[e] == LinearExpr.Sum(dayTerms));
            if (weekendTerms.Count > 0)
            {
                weekendDaysCount[e] = model.NewIntVar(0, weekendTerms.Count, $"we_{e}");
                model.Add(weekendDaysCount[e] == LinearExpr.Sum(weekendTerms));
            }
            else
            {
                weekendDaysCount[e] = model.NewConstant(0);
            }
        }

        var objectiveTerms = new List<LinearExpr>();
        var rules = config.Rules;

        // Criteria from user-defined weights.
        AddSpread(model, objectiveTerms, workUnits, config.FairnessWeights.Hours, days * 48L, "fair_work");
        AddSpread(model, objectiveTerms, nightUnits, config.FairnessWeights.Night, days * 48L, "fair_night");
        AddSpread(model, objectiveTerms, weekendDaysCount, config.FairnessWeights.Weekend, days, "fair_weekend");
        if (config.FairnessWeights.TotalHours > 0 && employeeCount > 0)
        {
            var totalWorkExpr = LinearExpr.Sum(workUnits.Select(unit => (LinearExpr)unit).ToArray());
            objectiveTerms.Add(LinearExpr.Term(totalWorkExpr, config.FairnessWeights.TotalHours));
        }

        // Hours and work-day rules.
        var weightHours = config.PriorityWeight(rules.HoursPriority);
        var weightDays = config.PriorityWeight(rules.DaysPriority);
        var weightConsecutive = config.PriorityWeight(rules.MaxConsecutivePriority);
        var weightRest = config.PriorityWeight(rules.MinRestPriority);
        var weightTogether = 0;
        _ = weightTogether;

        for (var e = 0; e < employeeCount; e++)
        {
            if (rules.MinWorkMinutes is int minMinutes)
            {
                var limit = minMinutes / 30;
                if (rules.HoursPriority == PriorityLevel.Mandatory)
                {
                    model.Add(workUnits[e] >= limit);
                }
                else
                {
                    var shortfall = model.NewIntVar(0, limit, $"hmin_{e}");
                    model.Add(shortfall >= limit - workUnits[e]);
                    AddWeightedTerm(shortfall, weightHours, objectiveTerms);
                }
            }

            if (rules.MaxWorkMinutes is int maxMinutes)
            {
                var limit = maxMinutes / 30;
                if (rules.HoursPriority == PriorityLevel.Mandatory)
                {
                    model.Add(workUnits[e] <= limit);
                }
                else
                {
                    var excess = model.NewIntVar(0, days * 48, $"hmax_{e}");
                    model.Add(excess >= workUnits[e] - limit);
                    AddWeightedTerm(excess, weightHours, objectiveTerms);
                }
            }

            if (rules.MinWorkDays is int minDays)
            {
                if (rules.DaysPriority == PriorityLevel.Mandatory)
                {
                    model.Add(workDaysCount[e] >= minDays);
                }
                else
                {
                    var shortfall = model.NewIntVar(0, minDays, $"dmin_{e}");
                    model.Add(shortfall >= minDays - workDaysCount[e]);
                    AddWeightedTerm(shortfall, weightDays, objectiveTerms);
                }
            }

            if (rules.MaxWorkDays is int maxDays)
            {
                if (rules.DaysPriority == PriorityLevel.Mandatory)
                {
                    model.Add(workDaysCount[e] <= maxDays);
                }
                else
                {
                    var excess = model.NewIntVar(0, days, $"dmax_{e}");
                    model.Add(excess >= workDaysCount[e] - maxDays);
                    AddWeightedTerm(excess, weightDays, objectiveTerms);
                }
            }

            if (rules.MaxConsecutiveDays is int maxConsecutive)
            {
                for (var start = 0; start + maxConsecutive < days; start++)
                {
                    var window = new List<BoolVar>(maxConsecutive + 1);
                    for (var offset = 0; offset <= maxConsecutive; offset++)
                    {
                        window.Add(workDay[e, start + offset]);
                    }

                    var windowSum = LinearExpr.Sum(window);
                    if (rules.MaxConsecutivePriority == PriorityLevel.Mandatory)
                    {
                        model.Add(windowSum <= maxConsecutive);
                    }
                    else
                    {
                        var violation = model.NewBoolVar($"mc_{e}_{start}");
                        model.Add(LinearExpr.Sum(new LinearExpr[] { windowSum, violation * -1 }) <= maxConsecutive);
                        AddWeightedTerm(violation, weightConsecutive, objectiveTerms);
                    }
                }
            }

            if (rules.MinRestMinutes > 0)
            {
                var restSlots = (rules.MinRestMinutes + 29) / 30;
                for (var firstDay = 0; firstDay < days; firstDay++)
                {
                    for (var secondDay = firstDay + 1; secondDay < days; secondDay++)
                    {
                        var minimumPossibleGap = (secondDay - firstDay) * 48 - maxSlots;
                        if (minimumPossibleGap >= restSlots)
                        {
                            break;
                        }

                        var restVariables = new List<LinearExpr>();
                        var restCoefficients = new List<long>();
                        for (var b = 1; b <= maxEndBoundary; b++)
                        {
                            restVariables.Add(endedBy[e, firstDay, b]);
                            restCoefficients.Add(1);
                        }

                        for (var s = 0; s < 48; s++)
                        {
                            restVariables.Add(started[e, secondDay, s]);
                            restCoefficients.Add(-1);
                        }

                        var constant = (secondDay - firstDay) * 48 - maxSlots;
                        var restExpr = LinearExpr.Affine(
                            LinearExpr.WeightedSum(restVariables, restCoefficients),
                            1,
                            constant
                        );
                        var bothWork = new[] { work[e, firstDay], work[e, secondDay] };

                        if (rules.MinRestPriority == PriorityLevel.Mandatory)
                        {
                            model.Add(restExpr >= restSlots).OnlyEnforceIf(bothWork);
                        }
                        else
                        {
                            var violation = model.NewIntVar(0, restSlots, $"rest_{e}_{firstDay}_{secondDay}");
                            var terms = LinearExpr.Sum(new LinearExpr[] { restExpr, violation });
                            model.Add(terms >= restSlots).OnlyEnforceIf(bothWork);
                            AddWeightedTerm(violation, weightRest, objectiveTerms);
                        }
                    }
                }
            }
        }

        // Cross-period context from the previous active schedule.
        if (request.Context is not null)
        {
            var context = request.Context;
            var restSlots = rules.MinRestMinutes > 0 ? (rules.MinRestMinutes + 29) / 30 : 0;
            var periodStartAbsolute = ScheduleValidator.ToAbsoluteMinutes(periodStart, 0);
            for (var e = 0; e < employeeCount; e++)
            {
                var employeeId = employees[e].EmployeeId;
                if (restSlots > 0 && context.PriorLastShiftEndAbsolute.TryGetValue(employeeId, out var lastEndAbsolute))
                {
                    var priorEndOffsetSlots = (lastEndAbsolute - periodStartAbsolute) / ScheduleTimeRules.StepMinutes;
                    for (var d = 0; d < days; d++)
                    {
                        var threshold = priorEndOffsetSlots + restSlots - d * 48;
                        if (threshold <= 0)
                        {
                            continue;
                        }

                        if (rules.MinRestPriority == PriorityLevel.Mandatory)
                        {
                            if (threshold > 47)
                            {
                                model.Add(work[e, d] == 0);
                            }
                            else
                            {
                                model.Add(started[e, d, (int)threshold - 1] == 0);
                            }
                        }
                        else if (threshold > 47)
                        {
                            AddWeightedTerm(work[e, d], weightRest, objectiveTerms);
                        }
                        else
                        {
                            AddWeightedTerm(started[e, d, (int)threshold - 1], weightRest, objectiveTerms);
                        }
                    }
                }

                if (
                    rules.MaxConsecutiveDays is int maxConsecutive
                    && context.PriorConsecutiveWorkDays.TryGetValue(employeeId, out var trailing)
                    && trailing > 0
                )
                {
                    var prefixLength = Math.Max(0, maxConsecutive - trailing);
                    if (prefixLength < days)
                    {
                        var prefix = new List<LinearExpr>(prefixLength + 1);
                        for (var d = 0; d <= prefixLength; d++)
                        {
                            prefix.Add(workDay[e, d]);
                        }

                        var prefixSum = LinearExpr.Sum(prefix.ToArray());
                        if (rules.MaxConsecutivePriority == PriorityLevel.Mandatory)
                        {
                            model.Add(prefixSum <= prefixLength);
                        }
                        else
                        {
                            var violation = model.NewBoolVar($"ctxmc_{e}");
                            model.Add(prefixSum <= prefixLength + violation);
                            AddWeightedTerm(violation, weightConsecutive, objectiveTerms);
                        }
                    }
                }
            }
        }

        // Minimise unnecessary changes relative to the source schedule (slot/boolean pattern deviations).
        var changeWeight = config.FairnessWeights.Changes;
        var useChangePenalty =
            changeWeight > 0
            && sourceAssignments is not null
            && sourceAssignments.Values.Any(value =>
                value.Status == AssignmentStatus.Work && ScheduleTimeRules.IsValidAssignment(value)
            );
        if (useChangePenalty)
        {
            for (var e = 0; e < employeeCount; e++)
            {
                for (var d = 0; d < days; d++)
                {
                    if (!loose[e, d])
                    {
                        continue;
                    }

                    var date = periodStart.AddDays(d);
                    var hasOriginal =
                        sourceAssignments!.TryGetValue((employees[e].EmployeeId, date), out var original)
                        && original.Status == AssignmentStatus.Work
                        && ScheduleTimeRules.IsValidAssignment(original);
                    var originalStart = 0;
                    var originalEndBoundary = 0;
                    if (hasOriginal)
                    {
                        originalStart = original!.StartMinute!.Value / 30;
                        originalEndBoundary = originalStart + original.DurationMinutes!.Value / 30;
                    }

                    var deviations = new List<LinearExpr>(48 + maxEndBoundary);
                    for (var s = 0; s < 48; s++)
                    {
                        if (hasOriginal && s >= originalStart)
                        {
                            var dev = model.NewBoolVar($"cds_{e}_{d}_{s}");
                            model.Add(dev == 1 - started[e, d, s]);
                            deviations.Add(dev);
                        }
                        else
                        {
                            deviations.Add(started[e, d, s]);
                        }
                    }

                    for (var b = 1; b <= maxEndBoundary; b++)
                    {
                        if (hasOriginal && b >= originalEndBoundary)
                        {
                            var dev = model.NewBoolVar($"cde_{e}_{d}_{b}");
                            model.Add(dev == 1 - endedBy[e, d, b]);
                            deviations.Add(dev);
                        }
                        else
                        {
                            deviations.Add(endedBy[e, d, b]);
                        }
                    }

                    var changeCost = model.NewIntVar(0, 48 + maxEndBoundary, $"cc_{e}_{d}");
                    model.Add(changeCost == LinearExpr.Sum(deviations.ToArray()));
                    AddWeightedTerm(changeCost, changeWeight, objectiveTerms);
                }
            }
        }

        // Cycles (mandatory).
        for (var e = 0; e < employeeCount; e++)
        {
            var employeeId = employees[e].EmployeeId;
            foreach (var cycle in config.Cycles.Where(item => item.EmployeeId == employeeId))
            {
                var cycleLength = cycle.WorkDays + cycle.OffDays;
                for (var d = 0; d < days; d++)
                {
                    var date = periodStart.AddDays(d);
                    if (date < cycle.AnchorDate)
                    {
                        continue;
                    }

                    var offset = (date.DayNumber - cycle.AnchorDate.DayNumber) % cycleLength;
                    model.Add(workDay[e, d] == (offset < cycle.WorkDays ? 1 : 0));
                }
            }
        }

        // Joint work rules.
        var indexByEmployee = employees
            .Select((employee, index) => (employee.EmployeeId, index))
            .ToDictionary(pair => pair.EmployeeId, pair => pair.index);
        foreach (var rule in config.JointRules)
        {
            var first = indexByEmployee[rule.FirstEmployeeId];
            var second = indexByEmployee[rule.SecondEmployeeId];
            var weight = config.PriorityWeight(rule.Priority);
            for (var d = 0; d < days; d++)
            {
                var firstWorks = workDay[first, d];
                var secondWorks = workDay[second, d];
                if (rule.Type == JointRuleType.Together)
                {
                    if (rule.Priority == PriorityLevel.Mandatory)
                    {
                        model.Add(firstWorks == secondWorks);
                    }
                    else
                    {
                        var diff = model.NewBoolVar($"jt_{first}_{second}_{d}");
                        model.Add(diff >= firstWorks - secondWorks);
                        model.Add(diff >= secondWorks - firstWorks);
                        model.Add(diff <= firstWorks + secondWorks);
                        model.Add(diff <= LinearExpr.Constant(2) - firstWorks - secondWorks);
                        AddWeightedTerm(diff, weight, objectiveTerms);
                    }
                }
                else
                {
                    if (rule.Priority == PriorityLevel.Mandatory)
                    {
                        model.Add(firstWorks + secondWorks <= 1);
                    }
                    else
                    {
                        var violation = model.NewBoolVar($"ja_{first}_{second}_{d}");
                        model.Add(violation >= firstWorks + secondWorks - 1);
                        AddWeightedTerm(violation, weight, objectiveTerms);
                    }
                }
            }
        }

        // Individual preferences (soft).
        foreach (var preference in config.Preferences)
        {
            if (!indexByEmployee.TryGetValue(preference.EmployeeId, out var e))
            {
                continue;
            }

            var weight = config.PriorityWeight(preference.Priority);
            switch (preference.Type)
            {
                case PreferenceType.DayOffOnDate when preference.Date is DateOnly date:
                    var dayIndex = date.DayNumber - periodStart.DayNumber;
                    if (dayIndex >= 0 && dayIndex < days)
                    {
                        AddWeightedTerm(workDay[e, dayIndex], weight, objectiveTerms);
                    }

                    break;
                case PreferenceType.LatestStart when preference.StartMinute is int latestStart:
                    var allowedSlot = latestStart / 30;
                    if (allowedSlot < 47)
                    {
                        var lateVars = new List<BoolVar>(days);
                        for (var d = 0; d < days; d++)
                        {
                            var late = model.NewBoolVar($"late_{e}_{d}");
                            model.Add(late == work[e, d] - started[e, d, allowedSlot]);
                            lateVars.Add(late);
                        }

                        AddWeightedTerm(LinearExpr.Sum(lateVars), weight, objectiveTerms);
                    }

                    break;
                case PreferenceType.AvoidNight:
                    AddWeightedTerm(nightUnits[e], weight, objectiveTerms);
                    break;
            }
        }

        if (objectiveTerms.Count > 0)
        {
            model.Minimize(LinearExpr.Sum(objectiveTerms));
        }

        return new ModelVariables(
            work,
            workDay,
            spillNextDay,
            started,
            endedBy,
            maxSlots,
            maxEndBoundary,
            employeeCount,
            days,
            periodStart
        );
    }

    private static Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> ExtractAssignments(
        CpSolver solver,
        ModelVariables variables,
        ScheduleOptimizationRequest request
    )
    {
        var assignments = new Dictionary<(Guid, DateOnly), ScheduleAssignment>();
        for (var e = 0; e < variables.EmployeeCount; e++)
        {
            var employeeId = request.Roster[e].EmployeeId;
            for (var d = 0; d < variables.Days; d++)
            {
                if (!solver.BooleanValue(variables.Work[e, d]))
                {
                    continue;
                }

                var startedCount = 0;
                for (var s = 0; s < 48; s++)
                {
                    if (solver.BooleanValue(variables.Started[e, d, s]))
                    {
                        startedCount++;
                    }
                }

                var endedCount = 0;
                for (var b = 1; b <= variables.MaxEndBoundary; b++)
                {
                    if (solver.BooleanValue(variables.EndedBy[e, d, b]))
                    {
                        endedCount++;
                    }
                }

                var startSlot = 48 - startedCount;
                var durationSlots = variables.MaxSlots + startedCount - endedCount;
                if (startSlot is < 0 or > 47 || durationSlots < 1 || durationSlots > variables.MaxSlots)
                {
                    continue;
                }

                var date = variables.PeriodStart.AddDays(d);
                assignments[(employeeId, date)] = ScheduleAssignment.Work(startSlot * 30, durationSlots * 30);
            }
        }

        return assignments;
    }

    private static void FixWorkAssignment(
        CpModel model,
        BoolVar[,] work,
        BoolVar[,,] started,
        BoolVar[,,] endedBy,
        int employee,
        int day,
        ScheduleAssignment assignment,
        int maxEndBoundary
    )
    {
        var startSlot = assignment.StartMinute!.Value / ScheduleTimeRules.StepMinutes;
        var endSlot = startSlot + assignment.DurationMinutes!.Value / ScheduleTimeRules.StepMinutes;
        if (startSlot is < 0 or > 47 || endSlot <= startSlot || endSlot > maxEndBoundary)
        {
            throw new InvalidOperationException("fixed_assignment_out_of_range");
        }

        model.Add(work[employee, day] == 1);
        for (var s = 0; s < 48; s++)
        {
            if (s >= startSlot)
            {
                model.Add(started[employee, day, s] == 1);
            }
            else
            {
                model.Add(started[employee, day, s] == 0);
            }
        }

        for (var b = 1; b <= maxEndBoundary; b++)
        {
            if (b >= endSlot)
            {
                model.Add(endedBy[employee, day, b] == 1);
            }
            else
            {
                model.Add(endedBy[employee, day, b] == 0);
            }
        }
    }

    private static void AppendActiveTerms(
        BoolVar[,] work,
        BoolVar[,,] started,
        BoolVar[,,] endedBy,
        BoolVar[,] spillNextDay,
        int employee,
        int day,
        int slot,
        int maxSlots,
        List<LinearExpr> variables,
        List<long> coefficients
    )
    {
        variables.Add(started[employee, day, slot]);
        coefficients.Add(1);
        if (slot > 0)
        {
            variables.Add(endedBy[employee, day, slot]);
            coefficients.Add(-1);
        }

        if (day > 0 && slot <= maxSlots - 2)
        {
            variables.Add(work[employee, day - 1]);
            coefficients.Add(1);
            variables.Add(endedBy[employee, day - 1, 48 + slot]);
            coefficients.Add(-1);
        }
    }

    private static bool[,] BuildNightSlots(int days, DateOnly periodStart, PeriodParameters parameters)
    {
        var result = new bool[days, 48];
        for (var d = 0; d < days; d++)
        {
            for (var s = 0; s < 48; s++)
            {
                var minute = s * 30;
                result[d, s] =
                    parameters.NightStartMinute < parameters.NightEndMinute
                        ? minute >= parameters.NightStartMinute && minute < parameters.NightEndMinute
                        : minute >= parameters.NightStartMinute || minute < parameters.NightEndMinute;
            }
        }

        return result;
    }

    private static void AddSpread(
        CpModel model,
        List<LinearExpr> objectiveTerms,
        IntVar[] values,
        int weight,
        long domainMax,
        string prefix
    )
    {
        if (weight <= 0 || values.Length <= 1)
        {
            return;
        }

        var max = model.NewIntVar(0, domainMax, prefix + "_max");
        var min = model.NewIntVar(0, domainMax, prefix + "_min");
        foreach (var value in values)
        {
            model.Add(max >= value);
            model.Add(min <= value);
        }

        objectiveTerms.Add(LinearExpr.WeightedSum(new LinearExpr[] { max, min }, new long[] { weight, -weight }));
    }

    private static void AddWeightedTerm(LinearExpr expression, int weight, List<LinearExpr> objectiveTerms)
    {
        if (weight <= 0)
        {
            return;
        }

        objectiveTerms.Add(LinearExpr.Term(expression, weight));
    }

    private sealed class LinearAccumulator
    {
        private readonly Dictionary<BoolVar, long> _coefficients = new();

        public void Add(IReadOnlyList<LinearExpr> variables, IReadOnlyList<long> coefficients)
        {
            for (var index = 0; index < variables.Count; index++)
            {
                if (variables[index] is BoolVar boolVar)
                {
                    _coefficients[boolVar] = _coefficients.GetValueOrDefault(boolVar) + coefficients[index];
                }
            }
        }

        public LinearExpr ToExpr()
        {
            if (_coefficients.Count == 0)
            {
                return LinearExpr.Constant(0);
            }

            var variables = new List<LinearExpr>(_coefficients.Count);
            var coefficients = new List<long>(_coefficients.Count);
            foreach (var (variable, coefficient) in _coefficients)
            {
                if (coefficient == 0)
                {
                    continue;
                }

                variables.Add(variable);
                coefficients.Add(coefficient);
            }

            return variables.Count == 0 ? LinearExpr.Constant(0) : LinearExpr.WeightedSum(variables, coefficients);
        }
    }

    private sealed record ModelVariables(
        BoolVar[,] Work,
        BoolVar[,] WorkDay,
        BoolVar[,] SpillNextDay,
        BoolVar[,,] Started,
        BoolVar[,,] EndedBy,
        int MaxSlots,
        int MaxEndBoundary,
        int EmployeeCount,
        int Days,
        DateOnly PeriodStart
    );
}
