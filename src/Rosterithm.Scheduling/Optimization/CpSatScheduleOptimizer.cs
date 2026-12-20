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
            return await Task.Run(() => SolveCore(request, cancellationToken), CancellationToken.None)
                .ConfigureAwait(false);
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

    private static OptimizationResult SolveCore(
        ScheduleOptimizationRequest request,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var model = new CpModel();
        var variables = BuildModel(model, request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var workers = Math.Min(8, Math.Max(1, Environment.ProcessorCount));
        var solver = new CpSolver
        {
            StringParameters =
                $"max_time_in_seconds:{request.Config.TimeLimitSeconds} num_search_workers:{workers} random_seed:1",
        };

        var cancelRequested = 0;
        using var registration = cancellationToken.Register(() =>
        {
            Interlocked.Exchange(ref cancelRequested, 1);
            solver.StopSearch();
        });
        if (Volatile.Read(ref cancelRequested) != 0 || cancellationToken.IsCancellationRequested)
        {
            return Cancelled();
        }

        var status = solver.Solve(model);
        if (cancellationToken.IsCancellationRequested || Volatile.Read(ref cancelRequested) != 0)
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
            var mapped = status == CpSolverStatus.Optimal ? OptimizationStatus.Optimal : OptimizationStatus.Feasible;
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

    private static ModelVariables BuildModel(
        CpModel model,
        ScheduleOptimizationRequest request,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var employees = request.Roster;
        var employeeCount = employees.Count;
        var days = ScheduleValidator.GetDaysInPeriod(request.Year, request.Month);
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var maxSlots = ScheduleTimeRules.TechnicalMaxShiftMinutes / ScheduleTimeRules.StepMinutes;
        var maxEndBoundary = 47 + maxSlots;
        var config = request.Config;

        var work = new BoolVar[employeeCount, days];
        var workDay = new BoolVar[employeeCount, days];
        var spillNextDay = new BoolVar[employeeCount, days];
        var started = new BoolVar[employeeCount, days][];
        var endedBy = new BoolVar[employeeCount, days][];
        var startMin = new int[employeeCount, days];
        var endMin = new int[employeeCount, days];
        var startLen = new int[employeeCount, days];
        var endLen = new int[employeeCount, days];
        var durationExpr = new LinearExpr[employeeCount, days];
        var active = new bool[employeeCount, days];
        var fullRange = new bool[employeeCount, days];
        var fixedEmpty = new bool[employeeCount, days];

        var dayDemand = new DemandDay[days];
        var firstSlotByDay = new int[days];
        var lastSlotByDay = new int[days];
        var workingSlot = new bool[days, 48];
        for (var d = 0; d < days; d++)
        {
            var demand = config.Demand.Resolve(periodStart.AddDays(d));
            dayDemand[d] = demand;
            if (demand.IsWorking)
            {
                var firstSlot = demand.StartMinute / ScheduleTimeRules.StepMinutes;
                var lastSlot = demand.EndMinute / ScheduleTimeRules.StepMinutes;
                firstSlotByDay[d] = firstSlot;
                lastSlotByDay[d] = lastSlot;
                for (var slot = firstSlot; slot < lastSlot; slot++)
                {
                    workingSlot[d, slot] = true;
                }
            }
        }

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
            cancellationToken.ThrowIfCancellationRequested();
            var employee = employees[e];
            for (var d = 0; d < days; d++)
            {
                var cellDate = periodStart.AddDays(d);
                var fixedAbsence =
                    request.ExistingAssignments.TryGetValue((employee.EmployeeId, cellDate), out var existing)
                    && existing.Status != AssignmentStatus.Work;
                if (fixedAbsence)
                {
                    loose[e, d] = false;
                    continue;
                }

                if (area is null || area.IsLoose(employee.EmployeeId, cellDate))
                {
                    loose[e, d] = true;
                    var demand = dayDemand[d];
                    if (demand.IsWorking && cellDate >= employee.AvailableFrom && cellDate <= employee.AvailableTo)
                    {
                        active[e, d] = true;
                        startMin[e, d] = firstSlotByDay[d];
                        startLen[e, d] = lastSlotByDay[d] - firstSlotByDay[d];
                        endMin[e, d] = firstSlotByDay[d] + 1;
                        var endMax = lastSlotByDay[d];
                        if (lastSlotByDay[d] == maxSlots && d + 1 < days)
                        {
                            var nextDate = cellDate.AddDays(1);
                            var nextDemand = dayDemand[d + 1];
                            var nextFixedAbsence =
                                request.ExistingAssignments.TryGetValue(
                                    (employee.EmployeeId, nextDate),
                                    out var nextExisting
                                )
                                && nextExisting.Status != AssignmentStatus.Work;
                            var nextLoose = area is null || area.IsLoose(employee.EmployeeId, nextDate);
                            if (
                                nextLoose
                                && !nextFixedAbsence
                                && nextDemand.IsWorking
                                && firstSlotByDay[d + 1] == 0
                                && nextDate >= employee.AvailableFrom
                                && nextDate <= employee.AvailableTo
                            )
                            {
                                endMax = Math.Min(maxSlots + lastSlotByDay[d + 1], maxEndBoundary);
                            }
                        }

                        endLen[e, d] = endMax - firstSlotByDay[d];
                    }

                    continue;
                }

                loose[e, d] = false;
                if (
                    sourceAssignments is not null
                    && sourceAssignments.TryGetValue((employee.EmployeeId, cellDate), out var original)
                    && original.Status == AssignmentStatus.Work
                    && ScheduleTimeRules.IsValidAssignment(original)
                )
                {
                    fixedWork[e, d] = original;
                    active[e, d] = true;
                    fullRange[e, d] = true;
                    startMin[e, d] = 0;
                    startLen[e, d] = maxSlots;
                    endMin[e, d] = 1;
                    endLen[e, d] = maxEndBoundary;
                }
                else
                {
                    fixedEmpty[e, d] = true;
                }
            }
        }

        for (var e = 0; e < employeeCount; e++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var d = 0; d < days; d++)
            {
                work[e, d] = model.NewBoolVar($"w_{e}_{d}");
                workDay[e, d] = model.NewBoolVar($"wd_{e}_{d}");
                spillNextDay[e, d] = model.NewBoolVar($"sp_{e}_{d}");
                if (!active[e, d])
                {
                    started[e, d] = [];
                    endedBy[e, d] = [];
                    durationExpr[e, d] = LinearExpr.Constant(0);
                    model.Add(work[e, d] == 0);
                    model.Add(spillNextDay[e, d] == 0);
                    if (fixedEmpty[e, d])
                    {
                        if (d == 0)
                        {
                            model.Add(workDay[e, d] == (priorSpill[e] > 0 ? 1 : 0));
                        }
                        else
                        {
                            model.Add(workDay[e, d] == spillNextDay[e, d - 1]);
                        }
                    }
                    else
                    {
                        model.Add(workDay[e, d] == 0);
                        if (d > 0)
                        {
                            model.Add(spillNextDay[e, d - 1] == 0);
                        }

                        if (d == 0 && priorSpill[e] > 0)
                        {
                            model.Add(workDay[e, d] == 1);
                        }
                    }

                    continue;
                }

                var startVars = new BoolVar[startLen[e, d]];
                for (var index = 0; index < startVars.Length; index++)
                {
                    startVars[index] = model.NewBoolVar($"st_{e}_{d}_{index}");
                }

                for (var index = 0; index < startVars.Length - 1; index++)
                {
                    model.Add(startVars[index] <= startVars[index + 1]);
                }

                model.Add(startVars[^1] == work[e, d]);
                started[e, d] = startVars;

                var endVars = new BoolVar[endLen[e, d]];
                for (var index = 0; index < endVars.Length; index++)
                {
                    endVars[index] = model.NewBoolVar($"en_{e}_{d}_{index}");
                }

                for (var index = 0; index < endVars.Length - 1; index++)
                {
                    model.Add(endVars[index] <= endVars[index + 1]);
                }

                model.Add(endVars[^1] == work[e, d]);
                endedBy[e, d] = endVars;

                var durationVars = new List<LinearExpr>(startVars.Length + endVars.Length);
                var durationCoeffs = new List<long>(startVars.Length + endVars.Length);
                for (var index = 0; index < startVars.Length; index++)
                {
                    durationVars.Add(startVars[index]);
                    durationCoeffs.Add(1);
                }

                for (var index = 0; index < endVars.Length; index++)
                {
                    durationVars.Add(endVars[index]);
                    durationCoeffs.Add(-1);
                }

                var durationBase = endMin[e, d] + endVars.Length - startMin[e, d] - startVars.Length;
                var duration = LinearExpr.Affine(LinearExpr.WeightedSum(durationVars, durationCoeffs), 1, durationBase);
                durationExpr[e, d] = duration;
                model.Add(duration >= 1);
                model.Add(duration <= maxSlots);

                var spillVars = new List<LinearExpr> { work[e, d] };
                var spillCoeffs = new List<long> { 1 };
                AppendEndedAtOrBefore(spillVars, spillCoeffs, work, endedBy, endMin, e, d, 48, -1);
                model.Add(spillNextDay[e, d] == LinearExpr.WeightedSum(spillVars, spillCoeffs));

                if (d == 0)
                {
                    if (priorSpill[e] > 0)
                    {
                        model.Add(workDay[e, d] == 1);
                        var startVarsBeforeSpill = new List<LinearExpr>();
                        var startCoeffsBeforeSpill = new List<long>();
                        AppendStartedAtOrBefore(
                            startVarsBeforeSpill,
                            startCoeffsBeforeSpill,
                            work,
                            started,
                            startMin,
                            e,
                            d,
                            Math.Min(47, priorSpill[e] - 1),
                            1
                        );
                        if (startVarsBeforeSpill.Count > 0)
                        {
                            model.Add(LinearExpr.WeightedSum(startVarsBeforeSpill, startCoeffsBeforeSpill) == 0);
                        }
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

        for (var e = 0; e < employeeCount; e++)
        {
            for (var d = 1; d < days; d++)
            {
                for (var slot = 0; slot <= 46; slot++)
                {
                    var variables = new List<LinearExpr>();
                    var coefficients = new List<long>();
                    if (started[e, d - 1].Length > 0)
                    {
                        variables.Add(work[e, d - 1]);
                        coefficients.Add(1);
                        AppendEndedAtOrBefore(variables, coefficients, work, endedBy, endMin, e, d - 1, 48 + slot, -1);
                    }

                    AppendStartedAtOrBefore(variables, coefficients, work, started, startMin, e, d, slot, 1);
                    if (slot > 0)
                    {
                        AppendEndedAtOrBefore(variables, coefficients, work, endedBy, endMin, e, d, slot, -1);
                    }

                    if (variables.Count > 0)
                    {
                        model.Add(LinearExpr.WeightedSum(variables, coefficients) <= 1);
                    }
                }
            }
        }

        for (var d = 0; d < days; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var date = periodStart.AddDays(d);
            for (var e = 0; e < employeeCount; e++)
            {
                if (!fullRange[e, d] || fixedWork[e, d] is not { } original)
                {
                    continue;
                }

                var employee = employees[e];
                if (date < employee.AvailableFrom || date > employee.AvailableTo)
                {
                    model.Add(work[e, d] == 0);
                }

                FixWorkAssignment(model, work, started, endedBy, startMin, endMin, e, d, original, maxEndBoundary);
            }
        }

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
                        startMin,
                        endMin,
                        e,
                        d,
                        slot,
                        maxSlots,
                        variables,
                        coefficients
                    );
                    if (variables.Count > 0)
                    {
                        model.Add(LinearExpr.WeightedSum(variables, coefficients) == 0);
                    }
                }
            }
        }

        for (var d = 0; d < days; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                        startMin,
                        endMin,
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
                            startMin,
                            endMin,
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

                var coverage =
                    coverageVars.Count == 0
                        ? LinearExpr.Constant(0)
                        : LinearExpr.WeightedSum(coverageVars, coverageCoeffs);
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
                        model.Add(LinearExpr.Constant(0) >= requirement.Minimum);
                    }
                }
            }
        }

        var workUnits = new IntVar[employeeCount];
        var nightUnits = new IntVar[employeeCount];
        var workDaysCount = new IntVar[employeeCount];
        var weekendDaysCount = new IntVar[employeeCount];
        var nightSlotByDay = BuildNightSlots(days, request.Config.NightWindow);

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
                    AppendActiveTerms(
                        work,
                        started,
                        endedBy,
                        startMin,
                        endMin,
                        e,
                        d,
                        s,
                        maxSlots,
                        variables,
                        coefficients
                    );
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

        AddSpread(model, objectiveTerms, workUnits, config.FairnessWeights.Hours, days * 48L, "fair_work");
        AddSpread(model, objectiveTerms, nightUnits, config.FairnessWeights.Night, days * 48L, "fair_night");
        AddSpread(model, objectiveTerms, weekendDaysCount, config.FairnessWeights.Weekend, days, "fair_weekend");
        if (config.FairnessWeights.TotalHours > 0 && employeeCount > 0)
        {
            var totalWorkExpr = LinearExpr.Sum(workUnits.Select(unit => (LinearExpr)unit).ToArray());
            objectiveTerms.Add(LinearExpr.Term(totalWorkExpr, config.FairnessWeights.TotalHours));
        }

        var weightHours = config.PriorityWeight(rules.HoursPriority);
        var weightDailyHours = config.PriorityWeight(rules.DailyHoursPriority);
        var weightDays = config.PriorityWeight(rules.DaysPriority);
        var weightConsecutive = config.PriorityWeight(rules.MaxConsecutivePriority);
        var weightRest = config.PriorityWeight(rules.MinRestPriority);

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

            var minDailySlots = rules.MinDailyWorkMinutes is int minDailyMinutes
                ? minDailyMinutes / ScheduleTimeRules.StepMinutes
                : (int?)null;
            var maxDailySlots = rules.MaxDailyWorkMinutes is int maxDailyMinutes
                ? maxDailyMinutes / ScheduleTimeRules.StepMinutes
                : (int?)null;
            if (minDailySlots is not null || maxDailySlots is not null)
            {
                for (var d = 0; d < days; d++)
                {
                    if (!active[e, d])
                    {
                        continue;
                    }

                    var duration = durationExpr[e, d];
                    if (minDailySlots is int minSlots)
                    {
                        if (rules.DailyHoursPriority == PriorityLevel.Mandatory)
                        {
                            model.Add(duration >= minSlots).OnlyEnforceIf(work[e, d]);
                        }
                        else
                        {
                            var shortfall = model.NewIntVar(0, minSlots, $"hdmin_{e}_{d}");
                            model.Add(duration + shortfall >= minSlots).OnlyEnforceIf(work[e, d]);
                            AddWeightedTerm(shortfall, weightDailyHours, objectiveTerms);
                        }
                    }

                    if (maxDailySlots is int maxSlotsPerDay)
                    {
                        if (rules.DailyHoursPriority == PriorityLevel.Mandatory)
                        {
                            model.Add(duration <= maxSlotsPerDay).OnlyEnforceIf(work[e, d]);
                        }
                        else
                        {
                            var excess = model.NewIntVar(0, maxSlots, $"hdmax_{e}_{d}");
                            model.Add(duration - excess <= maxSlotsPerDay).OnlyEnforceIf(work[e, d]);
                            AddWeightedTerm(excess, weightDailyHours, objectiveTerms);
                        }
                    }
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
                        var minimumPossibleGap = (secondDay - firstDay) * 48 - maxEndBoundary;
                        if (minimumPossibleGap >= restSlots)
                        {
                            break;
                        }

                        if (!active[e, firstDay] || !active[e, secondDay])
                        {
                            continue;
                        }

                        var restVariables = new List<LinearExpr>();
                        var restCoefficients = new List<long>();
                        foreach (var endedVar in endedBy[e, firstDay])
                        {
                            restVariables.Add(endedVar);
                            restCoefficients.Add(1);
                        }

                        foreach (var startedVar in started[e, secondDay])
                        {
                            restVariables.Add(startedVar);
                            restCoefficients.Add(-1);
                        }

                        var constant =
                            (secondDay - firstDay) * 48
                            + startMin[e, secondDay]
                            + started[e, secondDay].Length
                            - endMin[e, firstDay]
                            - endedBy[e, firstDay].Length;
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
                                var startTerms = new List<LinearExpr>();
                                var startCoeffs = new List<long>();
                                AppendStartedAtOrBefore(
                                    startTerms,
                                    startCoeffs,
                                    work,
                                    started,
                                    startMin,
                                    e,
                                    d,
                                    (int)threshold - 1,
                                    1
                                );
                                if (startTerms.Count > 0)
                                {
                                    model.Add(LinearExpr.WeightedSum(startTerms, startCoeffs) == 0);
                                }
                            }
                        }
                        else if (threshold > 47)
                        {
                            AddWeightedTerm(work[e, d], weightRest, objectiveTerms);
                        }
                        else
                        {
                            var startTerms = new List<LinearExpr>();
                            var startCoeffs = new List<long>();
                            AppendStartedAtOrBefore(
                                startTerms,
                                startCoeffs,
                                work,
                                started,
                                startMin,
                                e,
                                d,
                                (int)threshold - 1,
                                1
                            );
                            if (startTerms.Count > 0)
                            {
                                AddWeightedTerm(
                                    LinearExpr.WeightedSum(startTerms, startCoeffs),
                                    weightRest,
                                    objectiveTerms
                                );
                            }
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
                    if (!loose[e, d] || !active[e, d])
                    {
                        continue;
                    }

                    var date = periodStart.AddDays(d);
                    var hasOriginal =
                        sourceAssignments!.TryGetValue((employees[e].EmployeeId, date), out var original)
                        && original.Status == AssignmentStatus.Work
                        && ScheduleTimeRules.IsValidAssignment(original);
                    if (!hasOriginal)
                    {
                        var emptyChangeCost = model.NewIntVar(0, 48 + maxEndBoundary, $"cc_{e}_{d}");
                        model.Add(emptyChangeCost == work[e, d] * (48 + maxEndBoundary));
                        AddWeightedTerm(emptyChangeCost, changeWeight, objectiveTerms);
                        continue;
                    }

                    var originalStart = original!.StartMinute!.Value / 30;
                    var originalEndBoundary = originalStart + original.DurationMinutes!.Value / 30;
                    var deviations = new List<LinearExpr>(48 + maxEndBoundary);
                    for (var s = 0; s < 48; s++)
                    {
                        var startedExpr = GetStartedAtOrBefore(work, started, startMin, e, d, s);
                        deviations.Add(s >= originalStart ? LinearExpr.Constant(1) - startedExpr : startedExpr);
                    }

                    for (var b = 1; b <= maxEndBoundary; b++)
                    {
                        var endedExpr = GetEndedAtOrBefore(work, endedBy, endMin, e, d, b);
                        deviations.Add(b >= originalEndBoundary ? LinearExpr.Constant(1) - endedExpr : endedExpr);
                    }

                    var changeCost = model.NewIntVar(0, 48 + maxEndBoundary, $"cc_{e}_{d}");
                    model.Add(changeCost == LinearExpr.Sum(deviations.ToArray()));
                    AddWeightedTerm(changeCost, changeWeight, objectiveTerms);
                }
            }
        }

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
                            if (!active[e, d])
                            {
                                continue;
                            }

                            var late = model.NewBoolVar($"late_{e}_{d}");
                            model.Add(
                                late == work[e, d] - GetStartedAtOrBefore(work, started, startMin, e, d, allowedSlot)
                            );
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
            started,
            endedBy,
            startMin,
            endMin,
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

                var startVars = variables.Started[e, d];
                var endVars = variables.EndedBy[e, d];
                if (startVars.Length == 0 || endVars.Length == 0)
                {
                    continue;
                }

                var startedCount = startVars.Count(variable => solver.BooleanValue(variable));
                var endedCount = endVars.Count(variable => solver.BooleanValue(variable));
                var startSlot = variables.StartMin[e, d] + startVars.Length - startedCount;
                var endBoundary = variables.EndMin[e, d] + endVars.Length - endedCount;
                var durationSlots = endBoundary - startSlot;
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
        BoolVar[,][] started,
        BoolVar[,][] endedBy,
        int[,] startMin,
        int[,] endMin,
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

        var startVars = started[employee, day];
        var endVars = endedBy[employee, day];
        if (startVars.Length == 0 || endVars.Length == 0)
        {
            throw new InvalidOperationException("fixed_assignment_not_active");
        }

        model.Add(work[employee, day] == 1);
        for (var index = 0; index < startVars.Length; index++)
        {
            var slot = startMin[employee, day] + index;
            model.Add(startVars[index] == (slot >= startSlot ? 1 : 0));
        }

        for (var index = 0; index < endVars.Length; index++)
        {
            var boundary = endMin[employee, day] + index;
            model.Add(endVars[index] == (boundary >= endSlot ? 1 : 0));
        }
    }

    private static LinearExpr GetStartedAtOrBefore(
        BoolVar[,] work,
        BoolVar[,][] started,
        int[,] startMin,
        int employee,
        int day,
        int slot
    )
    {
        var startVars = started[employee, day];
        if (startVars.Length == 0)
        {
            return LinearExpr.Constant(0);
        }

        var min = startMin[employee, day];
        if (slot < min)
        {
            return LinearExpr.Constant(0);
        }

        var index = slot - min;
        return index >= startVars.Length ? work[employee, day] : startVars[index];
    }

    private static LinearExpr GetEndedAtOrBefore(
        BoolVar[,] work,
        BoolVar[,][] endedBy,
        int[,] endMin,
        int employee,
        int day,
        int boundary
    )
    {
        var endVars = endedBy[employee, day];
        if (endVars.Length == 0)
        {
            return LinearExpr.Constant(0);
        }

        var min = endMin[employee, day];
        if (boundary < min)
        {
            return LinearExpr.Constant(0);
        }

        var index = boundary - min;
        return index >= endVars.Length ? work[employee, day] : endVars[index];
    }

    private static void AppendStartedAtOrBefore(
        List<LinearExpr> variables,
        List<long> coefficients,
        BoolVar[,] work,
        BoolVar[,][] started,
        int[,] startMin,
        int employee,
        int day,
        int slot,
        long coefficient
    )
    {
        var startVars = started[employee, day];
        if (startVars.Length == 0)
        {
            return;
        }

        var min = startMin[employee, day];
        if (slot < min)
        {
            return;
        }

        var index = slot - min;
        variables.Add(index >= startVars.Length ? work[employee, day] : startVars[index]);
        coefficients.Add(coefficient);
    }

    private static void AppendEndedAtOrBefore(
        List<LinearExpr> variables,
        List<long> coefficients,
        BoolVar[,] work,
        BoolVar[,][] endedBy,
        int[,] endMin,
        int employee,
        int day,
        int boundary,
        long coefficient
    )
    {
        var endVars = endedBy[employee, day];
        if (endVars.Length == 0)
        {
            return;
        }

        var min = endMin[employee, day];
        if (boundary < min)
        {
            return;
        }

        var index = boundary - min;
        variables.Add(index >= endVars.Length ? work[employee, day] : endVars[index]);
        coefficients.Add(coefficient);
    }

    private static void AppendActiveTerms(
        BoolVar[,] work,
        BoolVar[,][] started,
        BoolVar[,][] endedBy,
        int[,] startMin,
        int[,] endMin,
        int employee,
        int day,
        int slot,
        int maxSlots,
        List<LinearExpr> variables,
        List<long> coefficients
    )
    {
        AppendStartedAtOrBefore(variables, coefficients, work, started, startMin, employee, day, slot, 1);
        if (slot > 0)
        {
            AppendEndedAtOrBefore(variables, coefficients, work, endedBy, endMin, employee, day, slot, -1);
        }

        if (day > 0 && slot <= maxSlots - 2 && started[employee, day - 1].Length > 0)
        {
            variables.Add(work[employee, day - 1]);
            coefficients.Add(1);
            AppendEndedAtOrBefore(variables, coefficients, work, endedBy, endMin, employee, day - 1, 48 + slot, -1);
        }
    }

    private static bool[,] BuildNightSlots(int days, NightWindow nightWindow)
    {
        var result = new bool[days, 48];
        for (var d = 0; d < days; d++)
        {
            for (var s = 0; s < 48; s++)
            {
                var minute = s * 30;
                result[d, s] =
                    nightWindow.StartMinute < nightWindow.EndMinute
                        ? minute >= nightWindow.StartMinute && minute < nightWindow.EndMinute
                        : minute >= nightWindow.StartMinute || minute < nightWindow.EndMinute;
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
        BoolVar[,][] Started,
        BoolVar[,][] EndedBy,
        int[,] StartMin,
        int[,] EndMin,
        int MaxSlots,
        int MaxEndBoundary,
        int EmployeeCount,
        int Days,
        DateOnly PeriodStart
    );
}
