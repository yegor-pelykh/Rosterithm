using System.Globalization;
using System.Text.Json;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public static class AiCommandParser
{
    private static readonly DemandDay NeutralNonWorkingDay = new(false, 9 * 60, 18 * 60, 1, 5);

    public static AiCommandResult Parse(
        AiCommandContext context,
        ScheduleVersionView version,
        AiRawCommand raw,
        string rawJson
    )
    {
        var clarifier = new Clarifier();
        var clarifications = clarifier.Items;
        var unsupported = new List<string>();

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
                if (question.Length > 0 || options.Length > 0)
                {
                    clarifier.Add("model", question, options);
                }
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

        var employees = context.Employees.Where(employee => !employee.IsArchived).ToList();
        if (employees.Count == 0)
        {
            clarifier.Add("no_employees");
            return new AiCommandResult(null, clarifications, unsupported, rawJson);
        }

        var periodStart = ScheduleValidator.GetPeriodStart(context.Year, context.Month);
        var periodEndExclusive = ScheduleValidator.GetPeriodEndExclusive(context.Year, context.Month);
        var periodEnd = periodEndExclusive.AddDays(-1);
        var rosterIds = employees.Select(employee => employee.Id).ToHashSet();

        // ----- Direct assignment edits ----------------------------------------
        var assignmentEdits = new List<AiAssignmentEdit>();
        if (raw.AssignmentEdits is not null)
        {
            foreach (var item in raw.AssignmentEdits)
            {
                if (item is null)
                {
                    continue;
                }

                var employee = ResolveEmployeeOrClarify(item.Employee, employees, clarifier);
                if (employee is null)
                {
                    continue;
                }

                if (!AiInterpretationParser.TryParseDate(item.Date, out var date))
                {
                    clarifier.Add("invalid_edit", "date");
                    continue;
                }

                var toDate = date;
                if (!string.IsNullOrWhiteSpace(item.ToDate))
                {
                    if (!AiInterpretationParser.TryParseDate(item.ToDate, out toDate) || toDate < date)
                    {
                        clarifier.Add("invalid_edit", "to_date");
                        continue;
                    }
                }

                if (date < periodStart || toDate > periodEnd)
                {
                    clarifier.Add("edit_outside_period", $"{date:yyyy-MM-dd}..{toDate:yyyy-MM-dd}");
                    continue;
                }

                var action = AiInterpretationParser.NormalizeText(item.Action);
                ScheduleAssignment? assignment;
                if (action == "clear")
                {
                    assignment = null;
                }
                else if (action == "set")
                {
                    var statusText = AiInterpretationParser.NormalizeText(item.Status);
                    if (statusText == "work")
                    {
                        if (
                            !AiInterpretationParser.TryParseTime(item.Start, out var startMinute)
                            || startMinute is < 0 or >= 1440
                            || !AiInterpretationParser.TryParseTime(item.End, out var endMinute)
                            || endMinute is < 0 or > 1440
                        )
                        {
                            clarifier.Add("invalid_edit", "time");
                            continue;
                        }

                        var duration = endMinute - startMinute;
                        if (duration <= 0)
                        {
                            duration += 1440;
                        }

                        if (
                            duration <= 0
                            || duration > ScheduleTimeRules.TechnicalMaxShiftMinutes
                            || !ScheduleTimeRules.IsAligned(startMinute)
                            || !ScheduleTimeRules.IsAligned(duration)
                            || startMinute == endMinute
                        )
                        {
                            clarifier.Add("invalid_edit", "time");
                            continue;
                        }

                        assignment = ScheduleAssignment.Work(startMinute, duration);
                    }
                    else
                    {
                        AssignmentStatus? status = statusText switch
                        {
                            "day_off" or "dayoff" or "выходной" or "вихідний" => AssignmentStatus.DayOff,
                            "vacation" or "отпуск" or "відпустка" => AssignmentStatus.Vacation,
                            "sick_leave" or "sick" or "больничный" or "лікарняний" => AssignmentStatus.SickLeave,
                            _ => null,
                        };
                        if (status is null)
                        {
                            clarifier.Add("invalid_edit", "status:" + (item.Status ?? string.Empty));
                            continue;
                        }

                        assignment = ScheduleAssignment.NonWorking(status.Value);
                    }
                }
                else
                {
                    clarifier.Add("invalid_edit", "action:" + (item.Action ?? string.Empty));
                    continue;
                }

                for (var current = date; current <= toDate; current = current.AddDays(1))
                {
                    assignmentEdits.Add(new AiAssignmentEdit(employee.Id, current, assignment));
                }
            }
        }

        // ----- Rules, demand and preferences ---------------------------------
        var currentConfig = version.Config;
        var newRules = currentConfig.Rules;
        var newFairness = currentConfig.FairnessWeights;
        var newDemand = currentConfig.Demand;
        var newPreferences = currentConfig.Preferences.ToList();

        if (raw.Rules is not null)
        {
            newRules = MergeRules(currentConfig.Rules, raw.Rules, clarifier);
            newFairness = MergeFairness(currentConfig.FairnessWeights, raw.Rules);
        }

        if (raw.Demand is not null)
        {
            newDemand = MergeDemand(currentConfig.Demand, raw.Demand, periodStart, periodEnd, clarifier);
        }

        if (raw.Preferences is not null)
        {
            foreach (var item in raw.Preferences)
            {
                var preference = TryBuildPreference(item, employees, periodStart, periodEnd, clarifier);
                if (preference is not null && !newPreferences.Contains(preference))
                {
                    newPreferences.Add(preference);
                }
            }
        }

        var candidateConfig = currentConfig with
        {
            Demand = newDemand,
            Rules = newRules,
            Preferences = newPreferences,
            FairnessWeights = newFairness,
        };

        if (!PlanningConfigValidator.TryValidate(candidateConfig, rosterIds, out var configError))
        {
            clarifier.Add("invalid_config", configError.ToString());
            candidateConfig = currentConfig;
        }

        var configChanged = !string.Equals(
            JsonSerializer.Serialize(candidateConfig),
            JsonSerializer.Serialize(currentConfig),
            StringComparison.Ordinal
        );

        // ----- Regeneration area ---------------------------------------------
        RegenerationArea? area = null;
        if (raw.Area is not null)
        {
            var employeeIds = new List<Guid>();
            var areaOk = true;
            if (raw.Area.Employees is not null)
            {
                foreach (var name in raw.Area.Employees)
                {
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var employee = ResolveEmployeeOrClarify(name, employees, clarifier);
                    if (employee is null)
                    {
                        areaOk = false;
                        continue;
                    }

                    if (!employeeIds.Contains(employee.Id))
                    {
                        employeeIds.Add(employee.Id);
                    }
                }
            }

            DateOnly? fromDate = null;
            DateOnly? toDate = null;
            if (!string.IsNullOrWhiteSpace(raw.Area.From))
            {
                if (!AiInterpretationParser.TryParseDate(raw.Area.From, out var parsedFrom))
                {
                    clarifier.Add("invalid_area", "from_date");
                    areaOk = false;
                }
                else
                {
                    fromDate = parsedFrom;
                }
            }

            if (!string.IsNullOrWhiteSpace(raw.Area.To))
            {
                if (!AiInterpretationParser.TryParseDate(raw.Area.To, out var parsedTo))
                {
                    clarifier.Add("invalid_area", "to_date");
                    areaOk = false;
                }
                else
                {
                    toDate = parsedTo;
                }
            }

            var effectiveFrom = fromDate ?? periodStart;
            var effectiveTo = toDate ?? periodEnd;
            if (effectiveFrom < periodStart || effectiveTo > periodEnd || effectiveFrom > effectiveTo)
            {
                clarifier.Add("area_outside_period", $"{effectiveFrom:yyyy-MM-dd}..{effectiveTo:yyyy-MM-dd}");
                areaOk = false;
            }

            if (areaOk)
            {
                area = new RegenerationArea(employeeIds, fromDate, toDate);
            }
        }

        var regenerate = raw.Regenerate == true;
        // Recalculation takes precedence over "clear cell" edits the model may emit to mark free cells;
        // area without recalculation or a rule change is not a meaningful standalone action.
        if (regenerate)
        {
            assignmentEdits.Clear();
        }

        if (!regenerate && !configChanged)
        {
            area = null;
        }

        if (assignmentEdits.Count == 0 && !configChanged && !regenerate && area is null)
        {
            clarifier.Add("nothing_to_apply");
        }

        var plan = new AiCommandPlan(
            context.PeriodId,
            context.VersionId,
            context.Year,
            context.Month,
            assignmentEdits,
            candidateConfig,
            configChanged,
            area,
            regenerate,
            employees
                .Select(employee => new AiEmployeeRef(employee.Id, employee.DisplayName, employee.Position))
                .ToArray()
        );
        return new AiCommandResult(plan, clarifications, unsupported, rawJson);
    }

    private static Employee? ResolveEmployeeOrClarify(
        string? name,
        IReadOnlyList<Employee> employees,
        Clarifier addClarification
    )
    {
        var employee = AiInterpretationParser.ResolveEmployee(name, employees, out var candidates);
        if (employee is not null)
        {
            return employee;
        }

        var text = (name ?? string.Empty).Trim();
        if (candidates.Count > 1)
        {
            addClarification.Add("ambiguous_employee", text, candidates);
        }
        else
        {
            addClarification.Add("unknown_employee", text, candidates);
        }

        return null;
    }

    private static NumericRules MergeRules(NumericRules current, AiRawRules raw, Clarifier addClarification)
    {
        var rules = current;

        if (raw.MaxConsecutiveDays is int maxConsecutive)
        {
            if (maxConsecutive is < 1 or > 60)
            {
                addClarification.Add("invalid_rule", "maxConsecutiveDays");
            }
            else
            {
                var priority = current.MaxConsecutivePriority;
                var parseCurrent = current.MaxConsecutiveDays is null ? PriorityLevel.High : priority;
                if (
                    !string.IsNullOrWhiteSpace(raw.MaxConsecutivePriority)
                    && !AiInterpretationParser.TryParsePriority(raw.MaxConsecutivePriority, parseCurrent, out priority)
                )
                {
                    addClarification.Add("invalid_rule", "priority:" + raw.MaxConsecutivePriority);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(raw.MaxConsecutivePriority))
                    {
                        priority = parseCurrent;
                    }

                    rules = rules with { MaxConsecutiveDays = maxConsecutive, MaxConsecutivePriority = priority };
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(raw.MaxConsecutivePriority))
        {
            var priority = current.MaxConsecutivePriority;
            if (!AiInterpretationParser.TryParsePriority(raw.MaxConsecutivePriority, priority, out priority))
            {
                addClarification.Add("invalid_rule", "priority:" + raw.MaxConsecutivePriority);
            }
            else
            {
                rules = rules with { MaxConsecutivePriority = priority };
            }
        }

        if (raw.MinRest is not null)
        {
            var rest = raw.MinRest;
            var restOk = true;
            if (rest.Value is not double restValue || !double.IsFinite(restValue) || restValue < 0)
            {
                addClarification.Add("invalid_rule", "minRest");
                restOk = false;
                restValue = 0;
            }

            var unit = current.MinRestMinutes > 0 ? current.MinRestUnit : MinRestUnit.Hours;
            if (!string.IsNullOrWhiteSpace(rest.Unit) && !AiInterpretationParser.TryParseRestUnit(rest.Unit, out unit))
            {
                addClarification.Add("invalid_rule", "minRestUnit:" + rest.Unit);
                restOk = false;
            }

            var priority = current.MinRestMinutes > 0 ? current.MinRestPriority : PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(rest.Priority)
                && !AiInterpretationParser.TryParsePriority(rest.Priority, priority, out priority)
            )
            {
                addClarification.Add("invalid_rule", "priority:" + rest.Priority);
                restOk = false;
            }

            if (restOk)
            {
                var minutes = unit == MinRestUnit.Days ? restValue * 1440d : restValue * 60d;
                if (
                    !AiInterpretationParser.TryRoundAligned(minutes, out var aligned)
                    || aligned < 0
                    || aligned > 7 * 1440
                )
                {
                    addClarification.Add("invalid_rule", "minRest");
                }
                else
                {
                    rules = rules with { MinRestMinutes = aligned, MinRestUnit = unit, MinRestPriority = priority };
                }
            }
        }

        var minHours = raw.MinHours is double rawMin ? rawMin : (double?)null;
        var maxHours = raw.MaxHours is double rawMax ? rawMax : (double?)null;
        if (minHours is not null || maxHours is not null || !string.IsNullOrWhiteSpace(raw.HoursPriority))
        {
            var candidateMin = current.MinWorkMinutes;
            var candidateMax = current.MaxWorkMinutes;
            var ok = true;
            if (minHours is double minValue)
            {
                if (!TryConvertHours(minValue, out var minutes))
                {
                    addClarification.Add("invalid_rule", "hours");
                    ok = false;
                }
                else
                {
                    candidateMin = minutes;
                }
            }

            if (maxHours is double maxValue)
            {
                if (!TryConvertHours(maxValue, out var minutes))
                {
                    addClarification.Add("invalid_rule", "hours");
                    ok = false;
                }
                else
                {
                    candidateMax = minutes;
                }
            }

            if (ok && candidateMin is int lower && candidateMax is int upper && lower > upper)
            {
                addClarification.Add("invalid_rule", "hours");
                ok = false;
            }

            var priority = current.HoursPriority;
            if (
                !string.IsNullOrWhiteSpace(raw.HoursPriority)
                && !AiInterpretationParser.TryParsePriority(raw.HoursPriority, priority, out priority)
            )
            {
                addClarification.Add("invalid_rule", "priority:" + raw.HoursPriority);
                ok = false;
            }

            if (ok)
            {
                rules = rules with
                {
                    MinWorkMinutes = candidateMin,
                    MaxWorkMinutes = candidateMax,
                    HoursPriority = priority,
                };
            }
        }

        if (raw.MinDays is not null || raw.MaxDays is not null || !string.IsNullOrWhiteSpace(raw.DaysPriority))
        {
            var candidateMin = current.MinWorkDays;
            var candidateMax = current.MaxWorkDays;
            var ok = true;
            if (raw.MinDays is int minDay)
            {
                if (minDay is < 1 or > 31)
                {
                    addClarification.Add("invalid_rule", "days");
                    ok = false;
                }
                else
                {
                    candidateMin = minDay;
                }
            }

            if (raw.MaxDays is int maxDay)
            {
                if (maxDay is < 1 or > 31)
                {
                    addClarification.Add("invalid_rule", "days");
                    ok = false;
                }
                else
                {
                    candidateMax = maxDay;
                }
            }

            if (ok && candidateMin is int lower && candidateMax is int upper && lower > upper)
            {
                addClarification.Add("invalid_rule", "days");
                ok = false;
            }

            var priority = current.DaysPriority;
            if (
                !string.IsNullOrWhiteSpace(raw.DaysPriority)
                && !AiInterpretationParser.TryParsePriority(raw.DaysPriority, priority, out priority)
            )
            {
                addClarification.Add("invalid_rule", "priority:" + raw.DaysPriority);
                ok = false;
            }

            if (ok)
            {
                rules = rules with { MinWorkDays = candidateMin, MaxWorkDays = candidateMax, DaysPriority = priority };
            }
        }

        return rules;
    }

    private static FairnessWeights MergeFairness(FairnessWeights current, AiRawRules raw)
    {
        var defaults = new FairnessWeights(10, 5, 5, 1, current.Changes);
        return new FairnessWeights(
            raw.DistributeLoad is bool load
                ? (load ? (current.Hours > 0 ? current.Hours : defaults.Hours) : 0)
                : current.Hours,
            raw.DistributeNight is bool night
                ? (night ? (current.Night > 0 ? current.Night : defaults.Night) : 0)
                : current.Night,
            raw.DistributeWeekend is bool weekend
                ? (weekend ? (current.Weekend > 0 ? current.Weekend : defaults.Weekend) : 0)
                : current.Weekend,
            raw.MinimizeHours is bool total
                ? (total ? (current.TotalHours > 0 ? current.TotalHours : defaults.TotalHours) : 0)
                : current.TotalHours,
            current.Changes
        );
    }

    private static DemandConfig MergeDemand(
        DemandConfig current,
        AiRawDemand raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        Clarifier addClarification
    )
    {
        var hasWorkingDays = raw.WorkingDays is { Count: > 0 };
        var hasExceptions = raw.Exceptions is { Count: > 0 };
        var hasAnyBaseField =
            !string.IsNullOrWhiteSpace(raw.Start)
            || !string.IsNullOrWhiteSpace(raw.End)
            || raw.MinStaff is not null
            || raw.MaxStaff is not null;

        if (!hasWorkingDays)
        {
            if (!hasExceptions)
            {
                if (hasAnyBaseField)
                {
                    addClarification.Add("demand_missing", "days");
                }

                return current;
            }

            return MergeDemandExceptions(current, raw, periodStart, periodEnd, addClarification);
        }

        var ok = true;
        var workingDays = new HashSet<DayOfWeek>();
        foreach (var dayText in raw.WorkingDays!)
        {
            if (!TryParseDay(dayText, out var day))
            {
                addClarification.Add("invalid_demand", "day:" + (dayText ?? string.Empty));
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

        var startOk = AiInterpretationParser.TryParseTime(raw.Start, out var startMinute);
        var endOk = AiInterpretationParser.TryParseTime(raw.End, out var endMinute);
        if (
            !startOk
            || !endOk
            || string.IsNullOrWhiteSpace(raw.Start)
            || string.IsNullOrWhiteSpace(raw.End)
            || endMinute <= startMinute
        )
        {
            addClarification.Add("demand_missing", "hours");
            ok = false;
        }

        var minStaff = raw.MinStaff.GetValueOrDefault();
        var maxStaff = raw.MaxStaff.GetValueOrDefault();
        if (
            raw.MinStaff is null
            || raw.MaxStaff is null
            || minStaff < 0
            || maxStaff < 1
            || maxStaff < minStaff
            || maxStaff > 1000
        )
        {
            addClarification.Add("demand_missing", "staff");
            ok = false;
        }

        if (!ok)
        {
            return current;
        }

        var weekdays = Enum.GetValues<DayOfWeek>()
            .Select(day => new WeekdayDemand(
                day,
                workingDays.Contains(day)
                    ? new DemandDay(true, startMinute, endMinute, minStaff, maxStaff)
                    : NeutralNonWorkingDay
            ))
            .ToArray();
        var exceptions = current.Exceptions.ToList();
        if (raw.Exceptions is not null)
        {
            if (!MergeExceptionList(exceptions, raw.Exceptions, raw, periodStart, periodEnd, addClarification))
            {
                return current;
            }
        }

        return new DemandConfig(weekdays, exceptions, current.Positions);
    }

    private static DemandConfig MergeDemandExceptions(
        DemandConfig current,
        AiRawDemand raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        Clarifier addClarification
    )
    {
        var exceptions = current.Exceptions.ToList();
        if (!MergeExceptionList(exceptions, raw.Exceptions!, raw, periodStart, periodEnd, addClarification))
        {
            return current;
        }

        return current with
        {
            Exceptions = exceptions,
        };
    }

    private static bool MergeExceptionList(
        List<DemandException> exceptions,
        IReadOnlyList<AiRawException> rawExceptions,
        AiRawDemand rawDemand,
        DateOnly periodStart,
        DateOnly periodEnd,
        Clarifier addClarification
    )
    {
        var ok = true;
        var updated = exceptions.ToList();
        foreach (var item in rawExceptions)
        {
            if (item is null)
            {
                continue;
            }

            if (!AiInterpretationParser.TryParseDate(item.Date, out var date))
            {
                addClarification.Add("invalid_demand", "exception_date:" + (item.Date ?? string.Empty));
                ok = false;
                continue;
            }

            if (date < periodStart || date > periodEnd)
            {
                addClarification.Add(
                    "exception_outside_period",
                    date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                );
                ok = false;
                continue;
            }

            if (item.Working is null)
            {
                addClarification.Add(
                    "demand_missing",
                    "exception_working:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                );
                ok = false;
                continue;
            }

            DemandDay demand;
            if (item.Working == false)
            {
                demand = NeutralNonWorkingDay;
            }
            else
            {
                var startText = string.IsNullOrWhiteSpace(item.Start) ? rawDemand.Start : item.Start;
                var endText = string.IsNullOrWhiteSpace(item.End) ? rawDemand.End : item.End;
                var minStaff = item.MinStaff ?? rawDemand.MinStaff;
                var maxStaff = item.MaxStaff ?? rawDemand.MaxStaff;
                var startOk = AiInterpretationParser.TryParseTime(startText, out var start);
                var endOk = AiInterpretationParser.TryParseTime(endText, out var end);
                if (
                    !startOk
                    || !endOk
                    || end <= start
                    || minStaff is not int min
                    || maxStaff is not int max
                    || min < 0
                    || max < 1
                    || max < min
                    || max > 1000
                )
                {
                    addClarification.Add(
                        "invalid_demand",
                        "exception:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    );
                    ok = false;
                    continue;
                }

                demand = new DemandDay(true, start, end, min, max);
            }

            updated.RemoveAll(existing => existing.Date == date);
            updated.Add(new DemandException(date, demand));
        }

        if (ok)
        {
            exceptions.Clear();
            exceptions.AddRange(updated.OrderBy(item => item.Date));
        }

        return ok;
    }

    private static EmployeePreference? TryBuildPreference(
        AiRawPreference? raw,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        DateOnly periodEnd,
        Clarifier addClarification
    )
    {
        if (raw is null)
        {
            return null;
        }

        var employee = ResolveEmployeeOrClarify(raw.Employee, employees, addClarification);
        if (employee is null)
        {
            return null;
        }

        if (!AiInterpretationParser.TryParsePreferenceType(raw.Type, out var type))
        {
            addClarification.Add("invalid_preference", "type:" + (raw.Type ?? string.Empty));
            return null;
        }

        var priority = PriorityLevel.Medium;
        if (
            !string.IsNullOrWhiteSpace(raw.Priority)
            && (
                !AiInterpretationParser.TryParsePriority(raw.Priority, PriorityLevel.Medium, out priority)
                || priority == PriorityLevel.Mandatory
            )
        )
        {
            addClarification.Add("invalid_preference", "priority:" + raw.Priority);
            return null;
        }

        DateOnly? date = null;
        int? startMinute = null;
        switch (type)
        {
            case PreferenceType.DayOffOnDate:
                if (
                    !AiInterpretationParser.TryParseDate(raw.Date, out var parsedDate)
                    || parsedDate < periodStart
                    || parsedDate > periodEnd
                )
                {
                    addClarification.Add("invalid_preference", "date");
                    return null;
                }

                date = parsedDate;
                break;
            case PreferenceType.LatestStart:
                if (!AiInterpretationParser.TryParseTime(raw.Time, out var minute) || minute >= 1440)
                {
                    addClarification.Add("invalid_preference", "time");
                    return null;
                }

                startMinute = minute;
                break;
        }

        return new EmployeePreference(employee.Id, type, date, startMinute, priority);
    }

    private static bool TryParseDay(string? text, out DayOfWeek day)
    {
        var normalized = AiInterpretationParser.NormalizeText(text);
        day = normalized switch
        {
            "mon" or "monday" or "пн" or "понедельник" or "понеділок" => DayOfWeek.Monday,
            "tue" or "tuesday" or "вт" or "вторник" or "вівторок" => DayOfWeek.Tuesday,
            "wed" or "wednesday" or "ср" or "среда" or "середа" => DayOfWeek.Wednesday,
            "thu" or "thursday" or "чт" or "четверг" or "четвер" => DayOfWeek.Thursday,
            "fri" or "friday" or "пт" or "пятница" or "п'ятниця" or "п’ятниця" => DayOfWeek.Friday,
            "sat" or "saturday" or "сб" or "суббота" or "субота" => DayOfWeek.Saturday,
            "sun" or "sunday" or "вс" or "нд" or "воскресенье" or "неделя" or "неділя" => DayOfWeek.Sunday,
            _ => (DayOfWeek)(-1),
        };
        return Enum.IsDefined(day);
    }

    private static bool TryConvertHours(double hours, out int minutes)
    {
        minutes = 0;
        if (!double.IsFinite(hours) || hours <= 0 || hours * 60 > 31 * 1440)
        {
            return false;
        }

        return AiInterpretationParser.TryRoundAligned(hours * 60, out minutes) && minutes > 0 && minutes <= 31 * 1440;
    }

    private sealed class Clarifier
    {
        public List<AiClarification> Items { get; } = [];

        public void Add(string code, string detail = "", IReadOnlyList<string>? options = null)
        {
            var item = new AiClarification(code, detail ?? string.Empty, options);
            if (
                !Items.Any(existing =>
                    existing.Code == item.Code
                    && string.Equals(existing.Detail, item.Detail, StringComparison.Ordinal)
                    && existing.ChoiceOptions.SequenceEqual(item.ChoiceOptions)
                )
            )
            {
                Items.Add(item);
            }
        }
    }
}
