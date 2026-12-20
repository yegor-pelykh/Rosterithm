using System.Globalization;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public static class AiInterpretationParser
{
    internal static readonly DemandDay NeutralNonWorkingDay = new(false, 9 * 60, 18 * 60, 1, 5);

    private static readonly Dictionary<string, DayOfWeek> DayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mon"] = DayOfWeek.Monday,
        ["monday"] = DayOfWeek.Monday,
        ["пн"] = DayOfWeek.Monday,
        ["понедельник"] = DayOfWeek.Monday,
        ["понеділок"] = DayOfWeek.Monday,
        ["tue"] = DayOfWeek.Tuesday,
        ["tuesday"] = DayOfWeek.Tuesday,
        ["вт"] = DayOfWeek.Tuesday,
        ["вторник"] = DayOfWeek.Tuesday,
        ["вівторок"] = DayOfWeek.Tuesday,
        ["wed"] = DayOfWeek.Wednesday,
        ["wednesday"] = DayOfWeek.Wednesday,
        ["ср"] = DayOfWeek.Wednesday,
        ["среда"] = DayOfWeek.Wednesday,
        ["середа"] = DayOfWeek.Wednesday,
        ["thu"] = DayOfWeek.Thursday,
        ["thursday"] = DayOfWeek.Thursday,
        ["чт"] = DayOfWeek.Thursday,
        ["четверг"] = DayOfWeek.Thursday,
        ["четвер"] = DayOfWeek.Thursday,
        ["fri"] = DayOfWeek.Friday,
        ["friday"] = DayOfWeek.Friday,
        ["пт"] = DayOfWeek.Friday,
        ["пятница"] = DayOfWeek.Friday,
        ["п'ятниця"] = DayOfWeek.Friday,
        ["п’ятниця"] = DayOfWeek.Friday,
        ["sat"] = DayOfWeek.Saturday,
        ["saturday"] = DayOfWeek.Saturday,
        ["сб"] = DayOfWeek.Saturday,
        ["суббота"] = DayOfWeek.Saturday,
        ["субота"] = DayOfWeek.Saturday,
        ["sun"] = DayOfWeek.Sunday,
        ["sunday"] = DayOfWeek.Sunday,
        ["вс"] = DayOfWeek.Sunday,
        ["нд"] = DayOfWeek.Sunday,
        ["воскресенье"] = DayOfWeek.Sunday,
        ["неделя"] = DayOfWeek.Sunday,
        ["неділя"] = DayOfWeek.Sunday,
    };

    public static AiInterpretationResult Parse(AiInterpretationContext context, AiRawProposal raw, string rawJson)
    {
        var clarifications = new List<AiClarification>();
        var unsupported = new List<string>();

        void AddClarification(string code, string detail = "", IReadOnlyList<string>? options = null)
        {
            var item = new AiClarification(code, detail ?? string.Empty, options);
            if (
                !clarifications.Any(existing =>
                    existing.Code == item.Code
                    && string.Equals(existing.Detail, item.Detail, StringComparison.Ordinal)
                    && existing.ChoiceOptions.SequenceEqual(item.ChoiceOptions)
                )
            )
            {
                clarifications.Add(item);
            }
        }

        if (raw.Clarifications is not null)
        {
            foreach (var item in raw.Clarifications)
            {
                if (item is null)
                {
                    continue;
                }

                var question = (item.Question ?? string.Empty).Trim();
                var options = (item.Options ?? [])
                    .Where(option => !string.IsNullOrWhiteSpace(option))
                    .Select(option => option.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (question.Length == 0 && options.Length == 0)
                {
                    continue;
                }

                AddClarification("model", question, options);
            }
        }

        if (raw.Unsupported is not null)
        {
            foreach (var item in raw.Unsupported)
            {
                var text = (item ?? string.Empty).Trim();
                if (text.Length > 0 && !unsupported.Contains(text, StringComparer.Ordinal))
                {
                    unsupported.Add(text);
                }
            }
        }

        var activeEmployees = context.Employees.Where(employee => !employee.IsArchived).ToList();
        if (activeEmployees.Count == 0)
        {
            AddClarification("no_employees");
            return new AiInterpretationResult(null, clarifications, unsupported, rawJson);
        }

        var periodStart = ScheduleValidator.GetPeriodStart(context.Year, context.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(context.Year, context.Month).AddDays(-1);
        var rosterIds = activeEmployees.Select(employee => employee.Id).ToHashSet();
        var defaults = PlanningConfig.CreateDefault();
        var nightWindow = defaults.NightWindow;
        var nightWindowOk = true;
        if (raw.NightWindow is not null && !IsEmptyNightWindow(raw.NightWindow))
        {
            if (TryParseNightWindow(raw.NightWindow, out var parsedNightWindow))
            {
                nightWindow = parsedNightWindow;
            }
            else
            {
                AddClarification("invalid_night_window");
                nightWindowOk = false;
            }
        }

        var demandOk = TryBuildDemand(
            raw.Demand,
            periodStart,
            periodEnd,
            activeEmployees,
            AddClarification,
            out var demand
        );
        if (raw.Demand is null)
        {
            AddClarification("demand_missing");
            demandOk = false;
        }

        var positions = new List<PositionRequirement>();
        if (raw.Positions is not null)
        {
            foreach (var item in raw.Positions)
            {
                if (item is null)
                {
                    continue;
                }

                var requested = (item.Position ?? string.Empty).Trim();
                var normalizedPosition = NormalizeText(requested);
                var canonical =
                    normalizedPosition.Length == 0
                        ? null
                        : activeEmployees
                            .Select(employee => employee.Position)
                            .FirstOrDefault(position =>
                                string.Equals(NormalizeText(position), normalizedPosition, StringComparison.Ordinal)
                            );
                if (canonical is null)
                {
                    AddClarification("unknown_position", requested);
                    continue;
                }

                if (item.Minimum is not int minimum || minimum < 0 || minimum > 1000)
                {
                    AddClarification("invalid_demand", "position_minimum:" + canonical);
                    continue;
                }

                if (minimum == 0)
                {
                    continue;
                }

                if (positions.Any(existing => string.Equals(existing.Position, canonical, StringComparison.Ordinal)))
                {
                    AddClarification("invalid_demand", "duplicate_position:" + canonical);
                    continue;
                }

                positions.Add(new PositionRequirement(canonical, minimum));
            }
        }

        if (demand is not null)
        {
            demand = demand with { Positions = positions };
        }

        var rules = defaults.Rules;
        var fairness = defaults.FairnessWeights;
        if (raw.Rules is not null)
        {
            rules = BuildRules(raw.Rules, defaults.Rules, AddClarification);
            fairness = BuildFairness(raw.Rules, defaults.FairnessWeights);
        }

        var preferences = new List<EmployeePreference>();
        if (raw.Preferences is not null)
        {
            foreach (var item in raw.Preferences)
            {
                TryAddPreference(item, activeEmployees, periodStart, periodEnd, AddClarification, preferences);
            }
        }

        var cycles = new List<CycleRule>();
        if (raw.Cycles is not null)
        {
            foreach (var item in raw.Cycles)
            {
                TryAddCycle(item, activeEmployees, periodStart, periodEnd, AddClarification, cycles);
            }
        }

        var jointRules = new List<JointRule>();
        if (raw.JointRules is not null)
        {
            foreach (var item in raw.JointRules)
            {
                TryAddJointRule(item, activeEmployees, AddClarification, jointRules);
            }
        }

        var absences = new List<AiPlanAbsence>();
        if (raw.Absences is not null)
        {
            foreach (var item in raw.Absences)
            {
                TryAddAbsence(item, activeEmployees, periodStart, periodEnd, AddClarification, absences);
            }
        }

        PlanningConfig? config = null;
        if (demandOk && demand is not null && nightWindowOk)
        {
            config = new PlanningConfig(
                demand,
                rules,
                cycles,
                jointRules,
                preferences,
                defaults.PriorityWeights,
                fairness,
                defaults.TimeLimitSeconds
            )
            {
                NightWindow = nightWindow,
            };

            if (
                !PlanningConfigValidator.TryValidate(
                    config,
                    context.Year,
                    context.Month,
                    rosterIds,
                    out var configError
                )
            )
            {
                AddClarification("invalid_config", configError.ToString());
                config = null;
            }
        }

        var plan = config is null
            ? null
            : new AiInterpretedPlan(
                context.Year,
                context.Month,
                config,
                absences,
                activeEmployees
                    .Select(employee => new AiEmployeeRef(employee.Id, employee.DisplayName, employee.Position))
                    .ToArray()
            );
        return new AiInterpretationResult(plan, clarifications, unsupported, rawJson);
    }

    private static bool TryBuildDemand(
        AiRawDemand? raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        out DemandConfig? demand
    )
    {
        demand = null;
        if (raw is null)
        {
            return false;
        }

        var ok = true;
        var workingDays = new HashSet<DayOfWeek>();
        if (raw.WorkingDays is null || raw.WorkingDays.Count == 0)
        {
            addClarification("demand_missing", "days", null);
            ok = false;
        }
        else
        {
            foreach (var dayText in raw.WorkingDays)
            {
                if (!TryParseDay(dayText, out var day))
                {
                    addClarification("invalid_demand", "day:" + (dayText ?? string.Empty), null);
                    ok = false;
                }
                else
                {
                    workingDays.Add(day);
                }
            }

            if (workingDays.Count == 0)
            {
                ok = false;
            }
        }

        var hasStart = TryParseTime(raw.Start, out var startMinute);
        var hasEnd = TryParseTime(raw.End, out var endMinute);
        if (string.IsNullOrWhiteSpace(raw.Start) || string.IsNullOrWhiteSpace(raw.End))
        {
            addClarification("demand_missing", "hours", null);
            ok = false;
        }
        else if (!hasStart || !hasEnd || endMinute <= startMinute)
        {
            addClarification("invalid_demand", "hours", null);
            ok = false;
        }

        var staffOk =
            raw.MinStaff is int minStaff
            && raw.MaxStaff is int maxStaff
            && minStaff >= 0
            && maxStaff >= 1
            && maxStaff >= minStaff
            && maxStaff <= 1000;
        if (raw.MinStaff is null || raw.MaxStaff is null)
        {
            addClarification("demand_missing", "staff", null);
            ok = false;
        }
        else if (!staffOk)
        {
            addClarification("invalid_demand", "staff", null);
            ok = false;
        }

        var exceptions = new List<DemandException>();
        if (raw.Exceptions is not null)
        {
            var usedDates = new HashSet<DateOnly>();
            foreach (var item in raw.Exceptions)
            {
                if (item is null)
                {
                    continue;
                }

                if (!TryParseDate(item.Date, out var date))
                {
                    addClarification("invalid_demand", "exception_date:" + (item.Date ?? string.Empty), null);
                    ok = false;
                    continue;
                }

                if (date < periodStart || date > periodEnd)
                {
                    addClarification(
                        "exception_outside_period",
                        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    continue;
                }

                if (!usedDates.Add(date))
                {
                    addClarification(
                        "invalid_demand",
                        "duplicate_date:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    ok = false;
                    continue;
                }

                if (item.Working is null)
                {
                    addClarification(
                        "demand_missing",
                        "exception_working:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    ok = false;
                    continue;
                }

                if (item.Working == false)
                {
                    exceptions.Add(new DemandException(date, NeutralNonWorkingDay));
                    continue;
                }

                var exStartText = string.IsNullOrWhiteSpace(item.Start) ? raw.Start : item.Start;
                var exEndText = string.IsNullOrWhiteSpace(item.End) ? raw.End : item.End;
                var exMin = item.MinStaff ?? raw.MinStaff;
                var exMax = item.MaxStaff ?? raw.MaxStaff;
                var exStartOk = TryParseTime(exStartText, out var exStart);
                var exEndOk = TryParseTime(exEndText, out var exEnd);
                if (!exStartOk || !exEndOk || exEnd <= exStart)
                {
                    addClarification(
                        "invalid_demand",
                        "exception_hours:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    ok = false;
                    continue;
                }

                if (
                    exMin is not int exMinValue
                    || exMax is not int exMaxValue
                    || exMinValue < 0
                    || exMaxValue < 1
                    || exMaxValue < exMinValue
                    || exMaxValue > 1000
                )
                {
                    addClarification(
                        "invalid_demand",
                        "exception_staff:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    ok = false;
                    continue;
                }

                exceptions.Add(new DemandException(date, new DemandDay(true, exStart, exEnd, exMinValue, exMaxValue)));
            }
        }

        if (!ok || !hasStart || !hasEnd || !staffOk)
        {
            return false;
        }

        var weekdays = Enum.GetValues<DayOfWeek>()
            .Select(day => new WeekdayDemand(
                day,
                workingDays.Contains(day)
                    ? new DemandDay(true, startMinute, endMinute, raw.MinStaff!.Value, raw.MaxStaff!.Value)
                    : NeutralNonWorkingDay
            ))
            .ToArray();

        demand = new DemandConfig(weekdays, exceptions, []);
        return true;
    }

    private static NumericRules BuildRules(
        AiRawRules raw,
        NumericRules defaults,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        var result = defaults;
        if (raw.MaxConsecutiveDays is int maxConsecutive)
        {
            if (maxConsecutive is < 1 or > 60)
            {
                addClarification("invalid_rule", "maxConsecutiveDays", null);
            }
            else if (!TryParsePriority(raw.MaxConsecutivePriority, PriorityLevel.High, out var priority))
            {
                addClarification("invalid_rule", "priority:" + raw.MaxConsecutivePriority, null);
            }
            else
            {
                result = result with { MaxConsecutiveDays = maxConsecutive, MaxConsecutivePriority = priority };
            }
        }
        else if (
            !string.IsNullOrWhiteSpace(raw.MaxConsecutivePriority)
            && !TryParsePriority(raw.MaxConsecutivePriority, PriorityLevel.High, out _)
        )
        {
            addClarification("invalid_rule", "priority:" + raw.MaxConsecutivePriority, null);
        }

        if (raw.MinRest is not null)
        {
            var restOk = true;
            if (raw.MinRest.Value is not double restValue || !double.IsFinite(restValue) || restValue < 0)
            {
                addClarification("invalid_rule", "minRest", null);
                restOk = false;
            }

            var unit = MinRestUnit.Hours;
            if (!string.IsNullOrWhiteSpace(raw.MinRest.Unit))
            {
                if (!TryParseRestUnit(raw.MinRest.Unit, out unit))
                {
                    addClarification("invalid_rule", "minRestUnit:" + raw.MinRest.Unit, null);
                    restOk = false;
                }
            }

            var priority = PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(raw.MinRest.Priority)
                && !TryParsePriority(raw.MinRest.Priority, PriorityLevel.High, out priority)
            )
            {
                addClarification("invalid_rule", "priority:" + raw.MinRest.Priority, null);
                restOk = false;
            }

            if (restOk && raw.MinRest.Value is double value)
            {
                var minutes = unit == MinRestUnit.Days ? value * 1440d : value * 60d;
                if (!TryRoundAligned(minutes, out var aligned) || aligned < 0 || aligned > 7 * 1440)
                {
                    addClarification("invalid_rule", "minRest", null);
                }
                else
                {
                    result = result with { MinRestMinutes = aligned, MinRestUnit = unit, MinRestPriority = priority };
                }
            }
        }

        var minHours = raw.MinHours is double rawMinHours ? rawMinHours : (double?)null;
        var maxHours = raw.MaxHours is double rawMaxHours ? rawMaxHours : (double?)null;
        if (minHours is not null || maxHours is not null)
        {
            var hoursOk = true;
            int? minMinutes = null;
            int? maxMinutes = null;
            if (minHours is double minValue)
            {
                if (!TryConvertHours(minValue, allowZeroOrNegative: false, 31 * 1440, out var minutes))
                {
                    addClarification("invalid_rule", "hours", null);
                    hoursOk = false;
                }
                else
                {
                    minMinutes = minutes;
                }
            }

            if (maxHours is double maxValue)
            {
                if (!TryConvertHours(maxValue, allowZeroOrNegative: false, 31 * 1440, out var minutes))
                {
                    addClarification("invalid_rule", "hours", null);
                    hoursOk = false;
                }
                else
                {
                    maxMinutes = minutes;
                }
            }

            if (hoursOk && minMinutes is int lower && maxMinutes is int upper && lower > upper)
            {
                addClarification("invalid_rule", "hours", null);
                hoursOk = false;
            }

            var priority = PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(raw.HoursPriority)
                && !TryParsePriority(raw.HoursPriority, PriorityLevel.High, out priority)
            )
            {
                addClarification("invalid_rule", "priority:" + raw.HoursPriority, null);
                hoursOk = false;
            }

            if (hoursOk)
            {
                result = result with
                {
                    MinWorkMinutes = minMinutes,
                    MaxWorkMinutes = maxMinutes,
                    HoursPriority = priority,
                };
            }
        }

        var minDailyHours = raw.MinDailyHours is double rawMinDaily ? rawMinDaily : (double?)null;
        var maxDailyHours = raw.MaxDailyHours is double rawMaxDaily ? rawMaxDaily : (double?)null;
        if (minDailyHours is not null || maxDailyHours is not null)
        {
            var dailyHoursOk = true;
            int? minMinutes = null;
            int? maxMinutes = null;
            if (minDailyHours is double minValue)
            {
                if (!TryConvertHours(minValue, allowZeroOrNegative: false, 1440, out var minutes))
                {
                    addClarification("invalid_rule", "dailyHours", null);
                    dailyHoursOk = false;
                }
                else
                {
                    minMinutes = minutes;
                }
            }

            if (maxDailyHours is double maxValue)
            {
                if (!TryConvertHours(maxValue, allowZeroOrNegative: false, 1440, out var minutes))
                {
                    addClarification("invalid_rule", "dailyHours", null);
                    dailyHoursOk = false;
                }
                else
                {
                    maxMinutes = minutes;
                }
            }

            if (dailyHoursOk && minMinutes is int lower && maxMinutes is int upper && lower > upper)
            {
                addClarification("invalid_rule", "dailyHours", null);
                dailyHoursOk = false;
            }

            var priority = PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(raw.DailyHoursPriority)
                && !TryParsePriority(raw.DailyHoursPriority, PriorityLevel.High, out priority)
            )
            {
                addClarification("invalid_rule", "priority:" + raw.DailyHoursPriority, null);
                dailyHoursOk = false;
            }

            if (dailyHoursOk)
            {
                result = result with
                {
                    MinDailyWorkMinutes = minMinutes,
                    MaxDailyWorkMinutes = maxMinutes,
                    DailyHoursPriority = priority,
                };
            }
        }

        if (raw.MinDays is not null || raw.MaxDays is not null)
        {
            var daysOk = true;
            if (raw.MinDays is int minDay && minDay is < 1 or > 31)
            {
                addClarification("invalid_rule", "days", null);
                daysOk = false;
            }

            if (raw.MaxDays is int maxDay && maxDay is < 1 or > 31)
            {
                addClarification("invalid_rule", "days", null);
                daysOk = false;
            }

            if (daysOk && raw.MinDays is int lower && raw.MaxDays is int upper && lower > upper)
            {
                addClarification("invalid_rule", "days", null);
                daysOk = false;
            }

            var priority = PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(raw.DaysPriority)
                && !TryParsePriority(raw.DaysPriority, PriorityLevel.High, out priority)
            )
            {
                addClarification("invalid_rule", "priority:" + raw.DaysPriority, null);
                daysOk = false;
            }

            if (daysOk)
            {
                result = result with { MinWorkDays = raw.MinDays, MaxWorkDays = raw.MaxDays, DaysPriority = priority };
            }
        }

        return result;
    }

    private static FairnessWeights BuildFairness(AiRawRules raw, FairnessWeights defaults)
    {
        return new FairnessWeights(
            raw.DistributeLoad == false ? 0 : defaults.Hours,
            raw.DistributeNight == false ? 0 : defaults.Night,
            raw.DistributeWeekend == false ? 0 : defaults.Weekend,
            raw.MinimizeHours == false ? 0 : defaults.TotalHours
        );
    }

    private static void TryAddPreference(
        AiRawPreference? raw,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        DateOnly periodEnd,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        List<EmployeePreference> preferences
    )
    {
        if (raw is null)
        {
            return;
        }

        var employee = ResolveEmployee(raw.Employee, employees, out var candidates);
        if (employee is null)
        {
            AddEmployeeClarification(raw.Employee, candidates, addClarification);
            return;
        }

        if (!TryParsePreferenceType(raw.Type, out var type))
        {
            addClarification("invalid_preference", "type:" + (raw.Type ?? string.Empty), null);
            return;
        }

        var priority = PriorityLevel.Medium;
        if (
            !string.IsNullOrWhiteSpace(raw.Priority)
            && (
                !TryParsePriority(raw.Priority, PriorityLevel.Medium, out priority)
                || priority == PriorityLevel.Mandatory
            )
        )
        {
            addClarification("invalid_preference", "priority:" + raw.Priority, null);
            return;
        }

        DateOnly? date = null;
        int? startMinute = null;
        switch (type)
        {
            case PreferenceType.DayOffOnDate:
                if (!TryParseDate(raw.Date, out var parsedDate))
                {
                    addClarification("invalid_preference", "date", null);
                    return;
                }

                if (parsedDate < periodStart || parsedDate > periodEnd)
                {
                    addClarification(
                        "preference_outside_period",
                        employee.DisplayName + ": " + parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        null
                    );
                    return;
                }

                date = parsedDate;
                break;
            case PreferenceType.LatestStart:
                if (!TryParseTime(raw.Time, out var minute) || minute >= 1440)
                {
                    addClarification("invalid_preference", "time", null);
                    return;
                }

                startMinute = minute;
                break;
            case PreferenceType.AvoidNight:
                break;
        }

        preferences.Add(new EmployeePreference(employee.Id, type, date, startMinute, priority));
    }

    private static void TryAddCycle(
        AiRawCycle? raw,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        DateOnly periodEnd,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        List<CycleRule> cycles
    )
    {
        if (raw is null)
        {
            return;
        }

        var employee = ResolveEmployee(raw.Employee, employees, out var candidates);
        if (employee is null)
        {
            AddEmployeeClarification(raw.Employee, candidates, addClarification);
            return;
        }

        if (
            raw.WorkDays is not int workDays
            || raw.OffDays is not int offDays
            || workDays is < 1 or > 14
            || offDays is < 1 or > 14
        )
        {
            addClarification("invalid_cycle", "days:" + employee.DisplayName, null);
            return;
        }

        if (!TryParseDate(raw.AnchorDate, out var anchor) || anchor < periodStart || anchor > periodEnd)
        {
            addClarification("invalid_cycle", "anchor:" + employee.DisplayName, null);
            return;
        }

        if (cycles.Any(cycle => cycle.EmployeeId == employee.Id))
        {
            addClarification("invalid_cycle", "duplicate:" + employee.DisplayName, null);
            return;
        }

        cycles.Add(new CycleRule(employee.Id, workDays, offDays, anchor));
    }

    private static void TryAddJointRule(
        AiRawJointRule? raw,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        List<JointRule> jointRules
    )
    {
        if (raw is null)
        {
            return;
        }

        var first = ResolveEmployee(raw.FirstEmployee, employees, out var firstCandidates);
        if (first is null)
        {
            AddEmployeeClarification(raw.FirstEmployee, firstCandidates, addClarification);
        }

        var second = ResolveEmployee(raw.SecondEmployee, employees, out var secondCandidates);
        if (second is null)
        {
            AddEmployeeClarification(raw.SecondEmployee, secondCandidates, addClarification);
        }

        if (first is null || second is null)
        {
            return;
        }

        if (first.Id == second.Id)
        {
            addClarification("invalid_joint", "same_employee", null);
            return;
        }

        JointRuleType? type = NormalizeText(raw.Type) switch
        {
            "together" => JointRuleType.Together,
            "apart" => JointRuleType.Apart,
            _ => null,
        };
        if (type is null)
        {
            addClarification("invalid_joint", "type:" + (raw.Type ?? string.Empty), null);
            return;
        }

        var priority = PriorityLevel.High;
        if (
            !string.IsNullOrWhiteSpace(raw.Priority)
            && !TryParsePriority(raw.Priority, PriorityLevel.High, out priority)
        )
        {
            addClarification("invalid_joint", "priority:" + raw.Priority, null);
            return;
        }

        if (
            jointRules.Any(rule =>
                (rule.FirstEmployeeId == first.Id && rule.SecondEmployeeId == second.Id)
                || (rule.FirstEmployeeId == second.Id && rule.SecondEmployeeId == first.Id)
            )
        )
        {
            addClarification("invalid_joint", "duplicate:" + first.DisplayName + " / " + second.DisplayName, null);
            return;
        }

        jointRules.Add(new JointRule(first.Id, second.Id, type.Value, priority));
    }

    private static void TryAddAbsence(
        AiRawAbsence? raw,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        DateOnly periodEnd,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        List<AiPlanAbsence> absences
    )
    {
        if (raw is null)
        {
            return;
        }

        var employee = ResolveEmployee(raw.Employee, employees, out var candidates);
        if (employee is null)
        {
            AddEmployeeClarification(raw.Employee, candidates, addClarification);
        }

        AssignmentStatus? status = NormalizeText(raw.Status) switch
        {
            "vacation" or "отпуск" or "відпустка" or "отпускной" => AssignmentStatus.Vacation,
            "sick_leave" or "sick" or "sickleave" or "больничный" or "лікарняний" => AssignmentStatus.SickLeave,
            "day_off" or "dayoff" or "выходной" or "вихідний" => AssignmentStatus.DayOff,
            _ => null,
        };
        if (status is null)
        {
            addClarification("invalid_absence", "status:" + (raw.Status ?? string.Empty), null);
        }

        var fromOk = TryParseDate(raw.From, out var from);
        var toOk = TryParseDate(raw.To, out var to);
        if (!fromOk || !toOk)
        {
            addClarification(
                "invalid_absence",
                "dates:" + (employee?.DisplayName ?? raw.Employee ?? string.Empty),
                null
            );
            return;
        }

        if (to < from)
        {
            addClarification(
                "invalid_absence",
                "reversed_dates:" + (employee?.DisplayName ?? raw.Employee ?? string.Empty),
                null
            );
            return;
        }

        if (employee is null || status is null)
        {
            return;
        }

        if (absences.Any(existing => existing.EmployeeId == employee.Id && from <= existing.To && to >= existing.From))
        {
            addClarification("invalid_absence", "overlap:" + employee.DisplayName, null);
            return;
        }

        if (to < periodStart || from > periodEnd)
        {
            addClarification(
                "absence_outside_period",
                $"{employee.DisplayName}: {from:yyyy-MM-dd}..{to:yyyy-MM-dd}",
                null
            );
            return;
        }

        absences.Add(new AiPlanAbsence(employee.Id, employee.DisplayName, status.Value, from, to));
    }

    internal static Employee? ResolveEmployee(
        string? text,
        IReadOnlyList<Employee> employees,
        out IReadOnlyList<string> candidates
    )
    {
        var query = NormalizeText(text);
        candidates = [];
        if (query.Length == 0)
        {
            return null;
        }

        var matches = new List<Employee>();
        foreach (var employee in employees)
        {
            var keys = new[]
            {
                NormalizeText(employee.LastName),
                NormalizeText(employee.FirstName),
                NormalizeText(employee.LastName + " " + employee.FirstName),
                NormalizeText(employee.FirstName + " " + employee.LastName),
            };
            if (keys.Any(key => key.Length > 0 && string.Equals(key, query, StringComparison.Ordinal)))
            {
                matches.Add(employee);
            }
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (matches.Count > 1)
        {
            candidates = matches.Select(employee => employee.DisplayName).Distinct().ToArray();
            return null;
        }

        var suggestions = employees
            .Where(employee =>
            {
                var keys = new[]
                {
                    NormalizeText(employee.LastName),
                    NormalizeText(employee.LastName + " " + employee.FirstName),
                };
                return keys.Any(key =>
                    key.Length >= 3
                    && (key.Contains(query, StringComparison.Ordinal) || query.Contains(key, StringComparison.Ordinal))
                );
            })
            .Select(employee => employee.DisplayName)
            .Distinct()
            .Take(5)
            .ToArray();
        candidates = suggestions;
        return null;
    }

    private static void AddEmployeeClarification(
        string? name,
        IReadOnlyList<string> candidates,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        var text = (name ?? string.Empty).Trim();
        if (candidates.Count > 1)
        {
            addClarification("ambiguous_employee", text, candidates);
        }
        else
        {
            addClarification("unknown_employee", text, candidates);
        }
    }

    internal static bool TryParseDay(string? text, out DayOfWeek day)
    {
        day = default;
        var normalized = NormalizeText(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        normalized = normalized.TrimEnd('.');
        if (DayNames.TryGetValue(normalized, out day))
        {
            return true;
        }

        if (normalized.Length > 3 && DayNames.TryGetValue(normalized[..3], out day))
        {
            return true;
        }

        return false;
    }

    internal static bool TryParseDate(string? text, out DateOnly date)
    {
        date = default;
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        var spaceIndex = value.IndexOfAny([' ', 'T']);
        if (spaceIndex > 0)
        {
            value = value[..spaceIndex];
        }

        string[] formats =
        [
            "yyyy-MM-dd",
            "yyyy-M-d",
            "yyyy.MM.dd",
            "yyyy/M/d",
            "dd.MM.yyyy",
            "d.M.yyyy",
            "dd/MM/yyyy",
            "d/M/yyyy",
        ];
        if (DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        return DateOnly.TryParse(value, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out date)
            || DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    internal static bool IsEmptyNightWindow(AiRawNightWindow raw)
    {
        return string.IsNullOrWhiteSpace(raw.Start) && string.IsNullOrWhiteSpace(raw.End);
    }

    internal static bool TryParseNightWindow(AiRawNightWindow? raw, out NightWindow window)
    {
        window = NightWindow.Default;
        if (raw is null)
        {
            return false;
        }

        if (!TryParseTime(raw.Start, out var start) || !TryParseTime(raw.End, out var end))
        {
            return false;
        }

        return NightWindow.TryValidate(new NightWindow(start, end), out window);
    }

    internal static bool TryParseTime(string? text, out int minute)
    {
        minute = 0;
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (!value.Contains(':'))
        {
            if (
                !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
                || hours is < 0 or > 24
            )
            {
                return false;
            }

            minute = hours * 60;
            return hours != 24 || value == "24";
        }

        var parts = value.Split(':');
        if (
            parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
        )
        {
            return false;
        }

        if (h == 24 && m == 0)
        {
            minute = 1440;
            return true;
        }

        if (h is < 0 or > 23 || m is < 0 or > 59)
        {
            return false;
        }

        minute = h * 60 + m;
        return minute % 30 == 0;
    }

    internal static bool TryParseRestUnit(string? text, out MinRestUnit unit)
    {
        unit = NormalizeText(text) switch
        {
            "hours" or "hour" or "h" or "часы" or "час" or "часа" or "часов" or "години" or "година" or "годин" =>
                MinRestUnit.Hours,
            "days" or "day" or "d" or "дни" or "день" or "дня" or "дней" or "дні" or "день" or "днів" =>
                MinRestUnit.Days,
            _ => (MinRestUnit)(-1),
        };
        return unit is MinRestUnit.Hours or MinRestUnit.Days;
    }

    internal static bool TryParsePreferenceType(string? text, out PreferenceType type)
    {
        type = NormalizeText(text) switch
        {
            "day_off_on_date" or "dayoffondate" => PreferenceType.DayOffOnDate,
            "latest_start" or "lateststart" => PreferenceType.LatestStart,
            "avoid_night" or "avoidnight" => PreferenceType.AvoidNight,
            _ => (PreferenceType)(-1),
        };
        return Enum.IsDefined(type);
    }

    internal static bool TryParsePriority(string? text, PriorityLevel defaultPriority, out PriorityLevel priority)
    {
        priority = defaultPriority;
        var normalized = NormalizeText(text);
        if (normalized.Length == 0)
        {
            return true;
        }

        switch (normalized)
        {
            case "mandatory":
            case "required":
            case "обязательный":
            case "обязательно":
            case "обов'язковий":
            case "обов’язковий":
            case "обов'язково":
            case "обов’язково":
                priority = PriorityLevel.Mandatory;
                return true;
            case "high":
            case "высокий":
            case "високий":
                priority = PriorityLevel.High;
                return true;
            case "medium":
            case "normal":
            case "средний":
            case "середній":
                priority = PriorityLevel.Medium;
                return true;
            case "low":
            case "низкий":
            case "низький":
                priority = PriorityLevel.Low;
                return true;
            default:
                return false;
        }
    }

    private static bool TryConvertHours(double hours, bool allowZeroOrNegative, int maxMinutes, out int minutes)
    {
        minutes = 0;
        if (!double.IsFinite(hours) || (allowZeroOrNegative ? hours < 0 : hours <= 0))
        {
            return false;
        }

        return TryRoundAligned(hours * 60d, out minutes) && minutes <= maxMinutes;
    }

    internal static bool TryRoundAligned(double minutes, out int aligned)
    {
        aligned = 0;
        if (!double.IsFinite(minutes) || minutes < 0 || minutes > int.MaxValue / 2d)
        {
            return false;
        }

        var rounded = Math.Round(minutes);
        if (Math.Abs(minutes - rounded) > 1e-6 || ((int)rounded) % 30 != 0)
        {
            return false;
        }

        aligned = (int)rounded;
        return true;
    }

    internal static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(
            ' ',
            text.Trim()
                .ToLowerInvariant()
                .Replace('ё', 'е')
                .Replace('ґ', 'г')
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
    }
}
