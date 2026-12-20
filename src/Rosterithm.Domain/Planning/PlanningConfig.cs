namespace Rosterithm.Domain.Planning;

public enum PriorityLevel
{
    Mandatory,
    High,
    Medium,
    Low,
}

public enum MinRestUnit
{
    Hours,
    Days,
}

public enum JointRuleType
{
    Together,
    Apart,
}

public enum PreferenceType
{
    DayOffOnDate,
    LatestStart,
    AvoidNight,
}

public sealed record DemandDay(bool IsWorking, int StartMinute, int EndMinute, int MinStaff, int MaxStaff);

public sealed record WeekdayDemand(DayOfWeek Day, DemandDay Demand);

public sealed record DemandException(DateOnly Date, DemandDay Demand);

public sealed record PositionRequirement(string Position, int Minimum);

public sealed record DemandConfig(
    IReadOnlyList<WeekdayDemand> Weekdays,
    IReadOnlyList<DemandException> Exceptions,
    IReadOnlyList<PositionRequirement> Positions
)
{
    public bool IsConfigured =>
        Weekdays.Any(item => item.Demand.IsWorking) || Exceptions.Any(item => item.Demand.IsWorking);

    public DemandDay Resolve(DateOnly date)
    {
        var exception = Exceptions.FirstOrDefault(item => item.Date == date);
        if (exception is not null)
        {
            return exception.Demand;
        }

        var weekday = Weekdays.FirstOrDefault(item => item.Day == date.DayOfWeek);
        return weekday?.Demand ?? new DemandDay(false, 9 * 60, 18 * 60, 1, 1);
    }
}

public sealed record CycleRule(Guid EmployeeId, int WorkDays, int OffDays, DateOnly AnchorDate);

public sealed record JointRule(Guid FirstEmployeeId, Guid SecondEmployeeId, JointRuleType Type, PriorityLevel Priority);

public sealed record EmployeePreference(
    Guid EmployeeId,
    PreferenceType Type,
    DateOnly? Date,
    int? StartMinute,
    PriorityLevel Priority
);

public sealed record PriorityWeights(int High, int Medium, int Low);

public sealed record FairnessWeights(int Hours, int Night, int Weekend, int TotalHours = 1, int Changes = 1);

public sealed record NumericRules(
    int? MaxConsecutiveDays,
    PriorityLevel MaxConsecutivePriority,
    int MinRestMinutes,
    MinRestUnit MinRestUnit,
    PriorityLevel MinRestPriority,
    int? MinWorkMinutes,
    int? MaxWorkMinutes,
    PriorityLevel HoursPriority,
    int? MinWorkDays,
    int? MaxWorkDays,
    PriorityLevel DaysPriority,
    int? MinDailyWorkMinutes = null,
    int? MaxDailyWorkMinutes = null,
    PriorityLevel DailyHoursPriority = PriorityLevel.Mandatory
);

public sealed record PlanningConfig(
    DemandConfig Demand,
    NumericRules Rules,
    IReadOnlyList<CycleRule> Cycles,
    IReadOnlyList<JointRule> JointRules,
    IReadOnlyList<EmployeePreference> Preferences,
    PriorityWeights PriorityWeights,
    FairnessWeights FairnessWeights,
    int TimeLimitSeconds
)
{
    public NightWindow NightWindow { get; init; } = NightWindow.Default;

    public static PlanningConfig CreateDefault()
    {
        var weekdays = Enum.GetValues<DayOfWeek>()
            .Select(day => new WeekdayDemand(day, new DemandDay(false, 9 * 60, 18 * 60, 1, 5)))
            .ToArray();
        return new PlanningConfig(
            new DemandConfig(weekdays, [], []),
            new NumericRules(
                null,
                PriorityLevel.Mandatory,
                0,
                MinRestUnit.Hours,
                PriorityLevel.Mandatory,
                null,
                null,
                PriorityLevel.Mandatory,
                null,
                null,
                PriorityLevel.Mandatory
            ),
            [],
            [],
            [],
            new PriorityWeights(100, 10, 1),
            new FairnessWeights(10, 5, 5, 1, 1),
            30
        );
    }

    public int PriorityWeight(PriorityLevel priority) =>
        priority switch
        {
            PriorityLevel.High => PriorityWeights.High,
            PriorityLevel.Medium => PriorityWeights.Medium,
            PriorityLevel.Low => PriorityWeights.Low,
            _ => 0,
        };
}

public enum PlanningConfigErrorCode
{
    DemandNotConfigured,
    InvalidDemandDay,
    InvalidPositionRequirement,
    InvalidPriorityWeights,
    InvalidFairnessWeights,
    InvalidTimeLimit,
    InvalidNumericRules,
    InvalidNightWindow,
    InvalidCycle,
    InvalidJointRule,
    InvalidPreference,
}

public static class PlanningConfigValidator
{
    public static bool TryValidate(
        PlanningConfig? config,
        int year,
        int month,
        IReadOnlyCollection<Guid> rosterEmployeeIds,
        out PlanningConfigErrorCode error
    )
    {
        error = default;
        if (year is < 1900 or > 2200 || month is < 1 or > 12)
        {
            error = PlanningConfigErrorCode.InvalidDemandDay;
            return false;
        }

        var periodStart = new DateOnly(year, month, 1);
        var periodEnd = periodStart.AddMonths(1).AddDays(-1);
        if (config is null)
        {
            error = PlanningConfigErrorCode.DemandNotConfigured;
            return false;
        }

        var demand = config.Demand;
        if (demand is null || !demand.IsConfigured)
        {
            error = PlanningConfigErrorCode.DemandNotConfigured;
            return false;
        }

        foreach (var day in demand.Weekdays)
        {
            if (!IsValidDemandDay(day.Demand))
            {
                error = PlanningConfigErrorCode.InvalidDemandDay;
                return false;
            }
        }

        if (
            demand.Exceptions.Select(item => item.Date).Distinct().Count() != demand.Exceptions.Count
            || demand.Exceptions.Any(item =>
                !IsValidDemandDay(item.Demand) || item.Date < periodStart || item.Date > periodEnd
            )
        )
        {
            error = PlanningConfigErrorCode.InvalidDemandDay;
            return false;
        }

        if (
            demand.Positions.Any(item =>
                string.IsNullOrWhiteSpace(item.Position) || item.Minimum < 0 || item.Minimum > 1000
            )
            || demand.Positions.Select(item => item.Position.Trim()).Distinct(StringComparer.Ordinal).Count()
                != demand.Positions.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidPositionRequirement;
            return false;
        }

        var rules = config.Rules;
        if (rules is null || !IsValidRules(rules))
        {
            error = PlanningConfigErrorCode.InvalidNumericRules;
            return false;
        }

        if (!NightWindow.TryValidate(config.NightWindow, out _))
        {
            error = PlanningConfigErrorCode.InvalidNightWindow;
            return false;
        }

        if (
            config.Cycles.Any(cycle =>
                !rosterEmployeeIds.Contains(cycle.EmployeeId)
                || cycle.WorkDays is < 1 or > 14
                || cycle.OffDays is < 1 or > 14
                || cycle.AnchorDate < periodStart
                || cycle.AnchorDate > periodEnd
            )
            || config.Cycles.Select(cycle => cycle.EmployeeId).Distinct().Count() != config.Cycles.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidCycle;
            return false;
        }

        if (
            config.JointRules.Any(rule =>
                rule.FirstEmployeeId == rule.SecondEmployeeId
                || !rosterEmployeeIds.Contains(rule.FirstEmployeeId)
                || !rosterEmployeeIds.Contains(rule.SecondEmployeeId)
                || !Enum.IsDefined(rule.Type)
                || !Enum.IsDefined(rule.Priority)
            )
            || config.JointRules.Select(rule => PairKey(rule.FirstEmployeeId, rule.SecondEmployeeId)).Distinct().Count()
                != config.JointRules.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidJointRule;
            return false;
        }

        foreach (var preference in config.Preferences)
        {
            if (
                !rosterEmployeeIds.Contains(preference.EmployeeId)
                || !Enum.IsDefined(preference.Priority)
                || preference.Priority == PriorityLevel.Mandatory
            )
            {
                error = PlanningConfigErrorCode.InvalidPreference;
                return false;
            }

            var valid = preference.Type switch
            {
                PreferenceType.DayOffOnDate => preference.Date is DateOnly date
                    && date >= periodStart
                    && date <= periodEnd,
                PreferenceType.LatestStart => preference.StartMinute is int minute
                    && minute >= 0
                    && minute < 1440
                    && minute % 30 == 0,
                PreferenceType.AvoidNight => true,
                _ => false,
            };
            if (!valid)
            {
                error = PlanningConfigErrorCode.InvalidPreference;
                return false;
            }
        }

        if (
            config.PriorityWeights is null
            || config.PriorityWeights.High is < 1 or > 1000
            || config.PriorityWeights.Medium is < 1 or > 1000
            || config.PriorityWeights.Low is < 1 or > 1000
        )
        {
            error = PlanningConfigErrorCode.InvalidPriorityWeights;
            return false;
        }

        if (
            config.FairnessWeights is null
            || config.FairnessWeights.Hours is < 0 or > 1000
            || config.FairnessWeights.Night is < 0 or > 1000
            || config.FairnessWeights.Weekend is < 0 or > 1000
            || config.FairnessWeights.TotalHours is < 0 or > 1000
            || config.FairnessWeights.Changes is < 0 or > 1000
        )
        {
            error = PlanningConfigErrorCode.InvalidFairnessWeights;
            return false;
        }

        if (config.TimeLimitSeconds is < 5 or > 600)
        {
            error = PlanningConfigErrorCode.InvalidTimeLimit;
            return false;
        }

        return true;
    }

    public static bool TryValidateStored(
        PlanningConfig? config,
        int? year,
        int? month,
        IReadOnlyCollection<Guid>? rosterEmployeeIds,
        out PlanningConfigErrorCode error
    )
    {
        error = default;
        if (config is null)
        {
            error = PlanningConfigErrorCode.DemandNotConfigured;
            return false;
        }

        DateOnly? periodStart = null;
        DateOnly? periodEnd = null;
        if (year is not null || month is not null)
        {
            if (
                year is not int checkedYear
                || month is not int checkedMonth
                || checkedYear is < 1900 or > 2200
                || checkedMonth is < 1 or > 12
            )
            {
                error = PlanningConfigErrorCode.InvalidDemandDay;
                return false;
            }

            periodStart = new DateOnly(checkedYear, checkedMonth, 1);
            periodEnd = periodStart.Value.AddMonths(1).AddDays(-1);
        }

        var demand = config.Demand;
        if (demand is null || demand.Weekdays is null || demand.Exceptions is null || demand.Positions is null)
        {
            error = PlanningConfigErrorCode.InvalidDemandDay;
            return false;
        }

        foreach (var day in demand.Weekdays)
        {
            if (day is null || day.Demand is null || !Enum.IsDefined(day.Day) || !IsValidDemandDay(day.Demand))
            {
                error = PlanningConfigErrorCode.InvalidDemandDay;
                return false;
            }
        }

        if (
            demand.Exceptions.Any(item =>
                item is null
                || item.Demand is null
                || !IsValidDemandDay(item.Demand)
                || (periodStart is DateOnly start && (item.Date < start || item.Date > periodEnd!.Value))
            )
            || demand.Exceptions.Select(item => item?.Date).Distinct().Count() != demand.Exceptions.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidDemandDay;
            return false;
        }

        if (
            demand.Positions.Any(item =>
                item is null
                || item.Position is null
                || string.IsNullOrWhiteSpace(item.Position)
                || item.Minimum < 0
                || item.Minimum > 1000
            )
            || demand.Positions.Select(item => item?.Position?.Trim()).Distinct(StringComparer.Ordinal).Count()
                != demand.Positions.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidPositionRequirement;
            return false;
        }

        if (config.Rules is null || !IsValidRules(config.Rules))
        {
            error = PlanningConfigErrorCode.InvalidNumericRules;
            return false;
        }

        if (!NightWindow.TryValidate(config.NightWindow, out _))
        {
            error = PlanningConfigErrorCode.InvalidNightWindow;
            return false;
        }

        if (
            config.Cycles is null
            || config.Cycles.Any(cycle =>
                cycle is null
                || cycle.WorkDays is < 1 or > 14
                || cycle.OffDays is < 1 or > 14
                || (periodStart is DateOnly start && (cycle.AnchorDate < start || cycle.AnchorDate > periodEnd!.Value))
                || (rosterEmployeeIds is not null && !rosterEmployeeIds.Contains(cycle.EmployeeId))
            )
            || config.Cycles.Select(cycle => cycle?.EmployeeId).Distinct().Count() != config.Cycles.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidCycle;
            return false;
        }

        if (
            config.JointRules is null
            || config.JointRules.Any(rule =>
                rule is null
                || rule.FirstEmployeeId == rule.SecondEmployeeId
                || !Enum.IsDefined(rule.Type)
                || !Enum.IsDefined(rule.Priority)
                || (
                    rosterEmployeeIds is not null
                    && (
                        !rosterEmployeeIds.Contains(rule.FirstEmployeeId)
                        || !rosterEmployeeIds.Contains(rule.SecondEmployeeId)
                    )
                )
            )
            || config
                .JointRules.Select(rule => rule is null ? null : PairKey(rule.FirstEmployeeId, rule.SecondEmployeeId))
                .Distinct()
                .Count() != config.JointRules.Count
        )
        {
            error = PlanningConfigErrorCode.InvalidJointRule;
            return false;
        }

        if (config.Preferences is null)
        {
            error = PlanningConfigErrorCode.InvalidPreference;
            return false;
        }

        foreach (var preference in config.Preferences)
        {
            if (
                preference is null
                || !Enum.IsDefined(preference.Priority)
                || preference.Priority == PriorityLevel.Mandatory
                || (rosterEmployeeIds is not null && !rosterEmployeeIds.Contains(preference.EmployeeId))
            )
            {
                error = PlanningConfigErrorCode.InvalidPreference;
                return false;
            }

            var valid = preference.Type switch
            {
                PreferenceType.DayOffOnDate => preference.Date is DateOnly date
                    && (periodStart is null || (date >= periodStart.Value && date <= periodEnd!.Value)),
                PreferenceType.LatestStart => preference.StartMinute is int minute
                    && minute >= 0
                    && minute < 1440
                    && minute % 30 == 0,
                PreferenceType.AvoidNight => true,
                _ => false,
            };
            if (!valid)
            {
                error = PlanningConfigErrorCode.InvalidPreference;
                return false;
            }
        }

        if (
            config.PriorityWeights is null
            || config.PriorityWeights.High is < 1 or > 1000
            || config.PriorityWeights.Medium is < 1 or > 1000
            || config.PriorityWeights.Low is < 1 or > 1000
        )
        {
            error = PlanningConfigErrorCode.InvalidPriorityWeights;
            return false;
        }

        if (
            config.FairnessWeights is null
            || config.FairnessWeights.Hours is < 0 or > 1000
            || config.FairnessWeights.Night is < 0 or > 1000
            || config.FairnessWeights.Weekend is < 0 or > 1000
            || config.FairnessWeights.TotalHours is < 0 or > 1000
            || config.FairnessWeights.Changes is < 0 or > 1000
        )
        {
            error = PlanningConfigErrorCode.InvalidFairnessWeights;
            return false;
        }

        if (config.TimeLimitSeconds is < 5 or > 600)
        {
            error = PlanningConfigErrorCode.InvalidTimeLimit;
            return false;
        }

        return true;
    }

    public static bool IsValidDemandDay(DemandDay demand)
    {
        if (
            demand.StartMinute < 0
            || demand.StartMinute >= 1440
            || demand.StartMinute % 30 != 0
            || demand.EndMinute < 30
            || demand.EndMinute > 1440
            || demand.EndMinute % 30 != 0
        )
        {
            return false;
        }

        if (!demand.IsWorking)
        {
            return true;
        }

        return demand.EndMinute > demand.StartMinute
            && demand.MinStaff >= 0
            && demand.MaxStaff >= 1
            && demand.MaxStaff >= demand.MinStaff
            && demand.MaxStaff <= 1000;
    }

    private static bool IsValidRules(NumericRules rules)
    {
        if (
            !Enum.IsDefined(rules.MaxConsecutivePriority)
            || !Enum.IsDefined(rules.MinRestPriority)
            || !Enum.IsDefined(rules.HoursPriority)
            || !Enum.IsDefined(rules.DaysPriority)
        )
        {
            return false;
        }

        if (rules.MaxConsecutiveDays is int maxConsecutive && maxConsecutive is < 1 or > 60)
        {
            return false;
        }

        if (rules.MinRestMinutes < 0 || rules.MinRestMinutes > 7 * 1440 || rules.MinRestMinutes % 30 != 0)
        {
            return false;
        }

        if (
            !Enum.IsDefined(rules.MinRestUnit)
            || (
                rules.MinWorkMinutes is int minMinutes
                && (minMinutes <= 0 || minMinutes % 30 != 0 || minMinutes > 31 * 1440)
            )
            || (
                rules.MaxWorkMinutes is int maxMinutes
                && (maxMinutes <= 0 || maxMinutes % 30 != 0 || maxMinutes > 31 * 1440)
            )
            || (
                rules.MinWorkMinutes is int lowerHours
                && rules.MaxWorkMinutes is int upperHours
                && lowerHours > upperHours
            )
        )
        {
            return false;
        }

        if (
            (rules.MinWorkDays is int minDays && minDays is < 1 or > 31)
            || (rules.MaxWorkDays is int maxDays && maxDays is < 1 or > 31)
            || (rules.MinWorkDays is int lowerDays && rules.MaxWorkDays is int upperDays && lowerDays > upperDays)
        )
        {
            return false;
        }

        if (
            !Enum.IsDefined(rules.DailyHoursPriority)
            || (
                rules.MinDailyWorkMinutes is int minDailyMinutes
                && (minDailyMinutes <= 0 || minDailyMinutes % 30 != 0 || minDailyMinutes > 1440)
            )
            || (
                rules.MaxDailyWorkMinutes is int maxDailyMinutes
                && (maxDailyMinutes <= 0 || maxDailyMinutes % 30 != 0 || maxDailyMinutes > 1440)
            )
            || (
                rules.MinDailyWorkMinutes is int lowerDailyHours
                && rules.MaxDailyWorkMinutes is int upperDailyHours
                && lowerDailyHours > upperDailyHours
            )
        )
        {
            return false;
        }

        return true;
    }

    private static string PairKey(Guid first, Guid second)
    {
        return string.CompareOrdinal(first.ToString("N"), second.ToString("N")) <= 0
            ? first.ToString("N") + ":" + second.ToString("N")
            : second.ToString("N") + ":" + first.ToString("N");
    }
}
