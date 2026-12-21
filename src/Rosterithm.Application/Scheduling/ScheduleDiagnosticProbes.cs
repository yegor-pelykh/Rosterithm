using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

internal static class ScheduleDiagnosticProbes
{
    internal const int ProbeTimeLimitSeconds = 2;

    internal static IReadOnlyList<(InfeasibilityRelaxation Relaxation, ScheduleOptimizationRequest Request)> Build(
        ScheduleOptimizationRequest request
    )
    {
        var variants = new List<(InfeasibilityRelaxation, ScheduleOptimizationRequest)>();
        var config = request.Config;
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(request.Year, request.Month).AddDays(-1);

        void AddConfigVariant(InfeasibilityRelaxation relaxation, PlanningConfig relaxedConfig)
        {
            if (!ReferenceEquals(relaxedConfig, config))
            {
                variants.Add((relaxation, WithDiagnosticTimeLimit(request with { Config = relaxedConfig })));
            }
        }

        var rules = config.Rules;
        if (
            rules.HoursPriority == PriorityLevel.Mandatory
            && (rules.MinWorkMinutes is not null || rules.MaxWorkMinutes is not null)
        )
        {
            AddConfigVariant(
                InfeasibilityRelaxation.MandatoryHoursRules,
                config with
                {
                    Rules = rules with { HoursPriority = PriorityLevel.High },
                }
            );
        }

        if (
            rules.DailyHoursPriority == PriorityLevel.Mandatory
            && (rules.MinDailyWorkMinutes is not null || rules.MaxDailyWorkMinutes is not null)
        )
        {
            AddConfigVariant(
                InfeasibilityRelaxation.MandatoryDailyHoursRules,
                config with
                {
                    Rules = rules with { DailyHoursPriority = PriorityLevel.High },
                }
            );
        }

        if (
            rules.DaysPriority == PriorityLevel.Mandatory
            && (rules.MinWorkDays is not null || rules.MaxWorkDays is not null)
        )
        {
            AddConfigVariant(
                InfeasibilityRelaxation.MandatoryWorkDaysRules,
                config with
                {
                    Rules = rules with { DaysPriority = PriorityLevel.High },
                }
            );
        }

        if (rules.MaxConsecutivePriority == PriorityLevel.Mandatory && rules.MaxConsecutiveDays is not null)
        {
            AddConfigVariant(
                InfeasibilityRelaxation.MandatoryMaxConsecutiveRule,
                config with
                {
                    Rules = rules with { MaxConsecutivePriority = PriorityLevel.High },
                }
            );
        }

        if (rules.MinRestPriority == PriorityLevel.Mandatory && rules.MinRestMinutes > 0)
        {
            AddConfigVariant(
                InfeasibilityRelaxation.MandatoryRestRule,
                config with
                {
                    Rules = rules with { MinRestPriority = PriorityLevel.High },
                }
            );
        }

        if (config.JointRules.Any(rule => rule.Priority == PriorityLevel.Mandatory))
        {
            AddConfigVariant(
                InfeasibilityRelaxation.JointRules,
                config with
                {
                    JointRules = config
                        .JointRules.Select(rule =>
                            rule.Priority == PriorityLevel.Mandatory
                                ? rule with
                                {
                                    Priority = PriorityLevel.High,
                                }
                                : rule
                        )
                        .ToArray(),
                }
            );
        }

        if (request.Roster.Any(employee => employee.AvailableFrom > periodStart || employee.AvailableTo < periodEnd))
        {
            variants.Add(
                (
                    InfeasibilityRelaxation.Availability,
                    WithDiagnosticTimeLimit(
                        request with
                        {
                            Roster = request
                                .Roster.Select(employee =>
                                    employee with
                                    {
                                        AvailableFrom =
                                            periodStart < employee.AvailableFrom ? periodStart : employee.AvailableFrom,
                                        AvailableTo =
                                            periodEnd > employee.AvailableTo ? periodEnd : employee.AvailableTo,
                                    }
                                )
                                .ToArray(),
                        }
                    )
                )
            );
        }

        if (config.Cycles.Count > 0)
        {
            AddConfigVariant(InfeasibilityRelaxation.Cycles, config with { Cycles = [] });
        }

        if (config.Demand.Positions.Any(position => position.Minimum > 0))
        {
            AddConfigVariant(
                InfeasibilityRelaxation.PositionRequirements,
                config with
                {
                    Demand = config.Demand with { Positions = [] },
                }
            );
        }

        if (
            config
                .Demand.Weekdays.Where(item => item.Demand.IsWorking)
                .Any(item => item.Demand.MaxStaff < request.Roster.Count)
            || config.Demand.Exceptions.Any(item =>
                item.Demand.IsWorking && item.Demand.MaxStaff < request.Roster.Count
            )
        )
        {
            var maxStaff = Math.Max(1, request.Roster.Count);
            var relaxedDemand = RelaxDemand(config.Demand, day =>
                day with
                {
                    MaxStaff = Math.Max(day.MaxStaff, maxStaff),
                }
            );
            AddConfigVariant(InfeasibilityRelaxation.DemandMaxStaff, config with { Demand = relaxedDemand });
        }

        if (
            config.Demand.Weekdays.Where(item => item.Demand.IsWorking).Any(item => item.Demand.MinStaff > 0)
            || config.Demand.Exceptions.Any(item => item.Demand.IsWorking && item.Demand.MinStaff > 0)
        )
        {
            var relaxedDemand = RelaxDemand(config.Demand, day => day with { MinStaff = 0 });
            AddConfigVariant(InfeasibilityRelaxation.DemandMinStaff, config with { Demand = relaxedDemand });
        }

        if (
            config
                .Demand.Weekdays.Where(item => item.Demand.IsWorking)
                .Any(item => item.Demand.StartMinute != 0 || item.Demand.EndMinute != 1440)
            || config.Demand.Exceptions.Any(item =>
                item.Demand.IsWorking && (item.Demand.StartMinute != 0 || item.Demand.EndMinute != 1440)
            )
        )
        {
            var relaxedDemand = RelaxDemand(config.Demand, day => day with { StartMinute = 0, EndMinute = 1440 });
            AddConfigVariant(InfeasibilityRelaxation.DemandHours, config with { Demand = relaxedDemand });
        }

        if (request.Area is not null)
        {
            variants.Add(
                (
                    InfeasibilityRelaxation.FixedArea,
                    WithDiagnosticTimeLimit(request with { Area = null, SourceAssignments = null })
                )
            );
        }

        if (request.ExistingAssignments.Count > 0)
        {
            variants.Add(
                (
                    InfeasibilityRelaxation.FixedAbsences,
                    WithDiagnosticTimeLimit(
                        request with
                        {
                            ExistingAssignments =
                                new Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment>(),
                        }
                    )
                )
            );
        }

        if (request.Context is not null && request.Context.HasSource)
        {
            variants.Add(
                (
                    InfeasibilityRelaxation.PreviousContext,
                    WithDiagnosticTimeLimit(request with { Context = ScheduleContext.Empty })
                )
            );
        }

        return variants;
    }

    internal static bool TryApplyProbe(
        ScheduleOptimizationRequest request,
        Func<PlanningConfig, PlanningConfig?>? configChange,
        Func<ScheduleOptimizationRequest, ScheduleOptimizationRequest?>? requestChange,
        out ScheduleOptimizationRequest variant
    )
    {
        if (requestChange is not null)
        {
            var changed = requestChange(request);
            if (changed is null)
            {
                variant = request;
                return false;
            }

            variant = WithDiagnosticTimeLimit(changed);
            return true;
        }

        if (configChange is null)
        {
            variant = request;
            return false;
        }

        var config = configChange(request.Config);
        if (config is null)
        {
            variant = request;
            return false;
        }

        variant = WithDiagnosticTimeLimit(request with { Config = config });
        return true;
    }

    private static ScheduleOptimizationRequest WithDiagnosticTimeLimit(ScheduleOptimizationRequest request)
    {
        var limit = Math.Clamp(Math.Min(request.Config.TimeLimitSeconds, ProbeTimeLimitSeconds), 1, 600);
        return request with { Config = request.Config with { TimeLimitSeconds = limit } };
    }

    private static DemandConfig RelaxDemand(DemandConfig demand, Func<DemandDay, DemandDay> change)
    {
        return demand with
        {
            Weekdays = demand
                .Weekdays.Select(item => item.Demand.IsWorking ? item with { Demand = change(item.Demand) } : item)
                .ToArray(),
            Exceptions = demand
                .Exceptions.Select(item => item.Demand.IsWorking ? item with { Demand = change(item.Demand) } : item)
                .ToArray(),
        };
    }
}
