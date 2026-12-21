using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public static class AiCommandParser
{
    public static AiCommandResult Parse(
        AiCommandContext context,
        ScheduleVersionView version,
        AiRawCommand raw,
        string rawJson,
        string? userText = null
    )
    {
        var clarifier = new AiClarificationCollector();
        var clarifications = clarifier.Items;
        var unsupported = new List<string>();
        var instruction = (userText ?? string.Empty).Trim();
        var hasInstruction = instruction.Length > 0;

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
        var availabilityByEmployee = context.Version.Roster.ToDictionary(employee => employee.EmployeeId);
        var currentConfig = version.Config;

        if (hasInstruction)
        {
            SanitizeRawByInstruction(raw, instruction);
            ApplyCommandInstructionGuards(
                raw,
                instruction,
                employees,
                currentConfig,
                periodStart,
                periodEnd,
                context.Year,
                context.Month,
                clarifier
            );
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

        if (unsupported.Count == 0 && raw.Clarifications is not null)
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

        var assignmentEdits = new List<AiAssignmentEdit>();
        if (raw.AssignmentEdits is not null)
        {
            foreach (var item in raw.AssignmentEdits)
            {
                if (item is null)
                {
                    continue;
                }

                if (hasInstruction && !AiTextIntent.HasDateExpression(instruction))
                {
                    clarifier.Add("invalid_edit", "date");
                    continue;
                }

                var requestedName = AiScheduleParsing.NormalizeText(item.Employee);
                if (
                    requestedName
                    is "все сотрудники"
                        or "все"
                        or "all employees"
                        or "all"
                        or "everyone"
                        or "всі співробітники"
                )
                {
                    continue;
                }

                var employee = ResolveEmployeeOrClarify(item.Employee, employees, clarifier);
                if (employee is null)
                {
                    continue;
                }

                if (
                    hasInstruction && !AiTextIntent.MentionsEmployee(instruction, employee.LastName, employee.FirstName)
                )
                {
                    clarifier.Add("unknown_employee", (item.Employee ?? string.Empty).Trim());
                    continue;
                }

                if (!AiScheduleParsing.TryParseDate(item.Date, out var date))
                {
                    clarifier.Add("invalid_edit", "date");
                    continue;
                }

                var toDate = date;
                if (!string.IsNullOrWhiteSpace(item.ToDate))
                {
                    if (!AiScheduleParsing.TryParseDate(item.ToDate, out toDate) || toDate < date)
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

                var action = AiScheduleParsing.NormalizeText(item.Action);
                ScheduleAssignment? assignment;
                if (action == "clear")
                {
                    assignment = null;
                }
                else if (action == "set")
                {
                    var statusText = AiScheduleParsing.NormalizeText(item.Status);
                    if (statusText == "work")
                    {
                        if (hasInstruction && !AiTextIntent.HasTimeRangeExpression(instruction))
                        {
                            clarifier.Add("invalid_edit", "time");
                            continue;
                        }

                        if (
                            !AiScheduleParsing.TryParseTime(item.Start, out var startMinute)
                            || startMinute is < 0 or >= 1440
                            || !AiScheduleParsing.TryParseTime(item.End, out var endMinute)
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

                if (
                    assignment is { Status: AssignmentStatus.Work }
                    && availabilityByEmployee.TryGetValue(employee.Id, out var available)
                )
                {
                    var outsideAvailability = false;
                    for (var current = date; current <= toDate; current = current.AddDays(1))
                    {
                        var touchedUntil = current;
                        if (
                            assignment.StartMinute is int startMinute
                            && assignment.DurationMinutes is int durationMinutes
                        )
                        {
                            touchedUntil = current.AddDays((startMinute + durationMinutes - 1) / 1440);
                        }

                        var effectiveTouchedUntil = touchedUntil > periodEnd ? periodEnd : touchedUntil;
                        if (current < available.AvailableFrom || effectiveTouchedUntil > available.AvailableTo)
                        {
                            outsideAvailability = true;
                            break;
                        }
                    }

                    if (outsideAvailability)
                    {
                        clarifier.Add(
                            "edit_outside_availability",
                            $"{employee.DisplayName}:{available.AvailableFrom:yyyy-MM-dd}..{available.AvailableTo:yyyy-MM-dd}"
                        );
                        continue;
                    }
                }

                for (var current = date; current <= toDate; current = current.AddDays(1))
                {
                    assignmentEdits.Add(new AiAssignmentEdit(employee.Id, current, assignment));
                }
            }
        }

        if (assignmentEdits.Count > 1)
        {
            assignmentEdits = assignmentEdits.Distinct().ToList();
        }

        var newRules = currentConfig.Rules;
        var newFairness = currentConfig.FairnessWeights;
        var newDemand = currentConfig.Demand;
        var newPreferences = currentConfig.Preferences.ToList();
        var newCycles = currentConfig.Cycles.ToList();
        var newJointRules = currentConfig.JointRules.ToList();
        var newNightWindow = currentConfig.NightWindow;

        if (raw.Rules is not null)
        {
            newRules = MergeRules(
                currentConfig.Rules,
                raw.Rules,
                DateTime.DaysInMonth(context.Year, context.Month),
                clarifier
            );
            newFairness = AiScheduleParsing.MergeFairness(currentConfig.FairnessWeights, raw.Rules);
        }

        if (raw.Demand is not null)
        {
            newDemand = MergeDemand(currentConfig.Demand, raw.Demand, periodStart, periodEnd, clarifier);
        }

        if (raw.Positions is not null)
        {
            var positions = newDemand.Positions.ToList();
            var knownPositions = employees
                .Select(employee => employee.Position)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(position => position, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var seenPositions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in raw.Positions)
            {
                if (item is null)
                {
                    continue;
                }

                var requested = (item.Position ?? string.Empty).Trim();
                var normalized = AiScheduleParsing.NormalizeText(requested);
                var canonical =
                    normalized.Length == 0
                        ? null
                        : knownPositions.FirstOrDefault(position =>
                            string.Equals(
                                AiScheduleParsing.NormalizeText(position),
                                normalized,
                                StringComparison.Ordinal
                            )
                        );
                if (canonical is null)
                {
                    clarifier.Add("unknown_position", requested, knownPositions);
                    continue;
                }

                if (item.Minimum is not int minimum || minimum < 0 || minimum > 1000)
                {
                    clarifier.Add("invalid_demand", "position_minimum:" + canonical);
                    continue;
                }

                if (!seenPositions.Add(canonical))
                {
                    clarifier.Add("invalid_demand", "duplicate_position:" + canonical);
                    continue;
                }

                positions.RemoveAll(existing => string.Equals(existing.Position, canonical, StringComparison.Ordinal));
                if (minimum > 0)
                {
                    positions.Add(new PositionRequirement(canonical, minimum));
                }
            }

            newDemand = newDemand with { Positions = positions };
        }

        if (raw.Preferences is not null)
        {
            foreach (var item in raw.Preferences)
            {
                var preference = TryBuildPreference(item, employees, periodStart, periodEnd, clarifier);
                if (preference is null)
                {
                    continue;
                }

                var existing = newPreferences.FirstOrDefault(candidate =>
                    candidate.EmployeeId == preference.EmployeeId
                    && candidate.Type == preference.Type
                    && candidate.Date == preference.Date
                    && candidate.StartMinute == preference.StartMinute
                );
                if (existing is not null)
                {
                    if (!string.IsNullOrWhiteSpace(item?.Priority) && existing.Priority != preference.Priority)
                    {
                        clarifier.Add("invalid_preference", "duplicate");
                    }

                    continue;
                }

                newPreferences.Add(preference);
            }
        }

        if (newPreferences.Count > 0 && assignmentEdits.Count > 0)
        {
            if (!hasInstruction || AiTextIntent.HasWishKeyword(instruction))
            {
                assignmentEdits.RemoveAll(edit =>
                    edit.Assignment is { Status: AssignmentStatus.DayOff }
                    && newPreferences.Any(preference =>
                        preference.EmployeeId == edit.EmployeeId
                        && preference.Type == PreferenceType.DayOffOnDate
                        && preference.Date == edit.Date
                    )
                );
            }
            else
            {
                var initialPreferences = currentConfig.Preferences.ToHashSet();
                newPreferences.RemoveAll(preference =>
                    !initialPreferences.Contains(preference)
                    && preference.Type == PreferenceType.DayOffOnDate
                    && assignmentEdits.Any(edit =>
                        edit.EmployeeId == preference.EmployeeId
                        && edit.Date == preference.Date
                        && edit.Assignment is { Status: AssignmentStatus.DayOff }
                    )
                );
            }
        }

        if (raw.Cycles is not null)
        {
            var seenCycles = new HashSet<Guid>();
            foreach (var item in raw.Cycles)
            {
                if (item is null)
                {
                    continue;
                }

                var allEmployees = AiScheduleParsing.IsAllEmployeesReference(item.Employee);
                IReadOnlyList<Employee> targets;
                if (allEmployees)
                {
                    targets = employees;
                }
                else
                {
                    var employee = ResolveEmployeeOrClarify(item.Employee, employees, clarifier);
                    if (employee is null)
                    {
                        continue;
                    }

                    targets = [employee];
                }

                if (targets.Count == 0)
                {
                    continue;
                }

                var targetLabel = allEmployees
                    ? item.Employee?.Trim() is { Length: > 0 } label
                        ? label
                        : AiScheduleParsing.AllEmployeesCycleReference
                    : targets[0].DisplayName;
                if (
                    item.WorkDays is not int workDays
                    || item.OffDays is not int offDays
                    || workDays is < 1 or > 14
                    || offDays is < 1 or > 14
                )
                {
                    clarifier.Add("invalid_cycle", "days:" + targetLabel);
                    continue;
                }

                var anchor = periodStart;
                if (!string.IsNullOrWhiteSpace(item.AnchorDate))
                {
                    if (
                        !AiScheduleParsing.TryParseDate(item.AnchorDate, out anchor)
                        || anchor < periodStart
                        || anchor > periodEnd
                    )
                    {
                        clarifier.Add("invalid_cycle", "anchor:" + targetLabel);
                        continue;
                    }
                }

                foreach (var employee in targets)
                {
                    if (!seenCycles.Add(employee.Id))
                    {
                        clarifier.Add("invalid_cycle", "duplicate:" + employee.DisplayName);
                        continue;
                    }

                    newCycles.RemoveAll(cycle => cycle.EmployeeId == employee.Id);
                    newCycles.Add(new CycleRule(employee.Id, workDays, offDays, anchor));
                }
            }
        }

        if (raw.JointRules is not null)
        {
            var seenPairs = new HashSet<(Guid First, Guid Second)>();
            foreach (var item in raw.JointRules)
            {
                if (item is null)
                {
                    continue;
                }

                var first = ResolveEmployeeOrClarify(item.FirstEmployee, employees, clarifier);
                var second = ResolveEmployeeOrClarify(item.SecondEmployee, employees, clarifier);
                if (first is null || second is null)
                {
                    continue;
                }

                if (first.Id == second.Id)
                {
                    clarifier.Add("invalid_joint", "same_employee");
                    continue;
                }

                var type = AiScheduleParsing.NormalizeText(item.Type) switch
                {
                    "together" => JointRuleType.Together,
                    "apart" => JointRuleType.Apart,
                    _ => (JointRuleType?)null,
                };
                if (type is null)
                {
                    clarifier.Add("invalid_joint", "type:" + (item.Type ?? string.Empty));
                    continue;
                }

                var pair = PairKey(first.Id, second.Id);
                if (!seenPairs.Add(pair))
                {
                    clarifier.Add("invalid_joint", "duplicate:" + first.DisplayName + " / " + second.DisplayName);
                    continue;
                }

                var existing = newJointRules.FirstOrDefault(rule =>
                    PairKey(rule.FirstEmployeeId, rule.SecondEmployeeId) == pair
                );
                if (existing is not null && existing.Type == type.Value && string.IsNullOrWhiteSpace(item.Priority))
                {
                    continue;
                }

                var priority = PriorityLevel.High;
                if (
                    !string.IsNullOrWhiteSpace(item.Priority)
                    && !AiScheduleParsing.TryParsePriority(item.Priority, PriorityLevel.High, out priority)
                )
                {
                    clarifier.Add("invalid_joint", "priority:" + item.Priority);
                    continue;
                }

                newJointRules.RemoveAll(rule => PairKey(rule.FirstEmployeeId, rule.SecondEmployeeId) == pair);
                newJointRules.Add(new JointRule(first.Id, second.Id, type.Value, priority));
            }
        }

        if (raw.NightWindow is not null && !AiScheduleParsing.IsEmptyNightWindow(raw.NightWindow))
        {
            if (
                hasInstruction
                && AiTextIntent.HasNightWindowMention(instruction)
                && !AiTextIntent.HasTimeRangeExpression(instruction)
            )
            {
                clarifier.Add("invalid_night_window");
            }
            else if (AiScheduleParsing.TryParseNightWindow(raw.NightWindow, out var parsedNightWindow))
            {
                newNightWindow = parsedNightWindow;
            }
            else
            {
                clarifier.Add("invalid_night_window");
            }
        }

        var candidateConfig = currentConfig with
        {
            Demand = newDemand,
            Rules = newRules,
            Preferences = newPreferences,
            Cycles = newCycles,
            JointRules = newJointRules,
            FairnessWeights = newFairness,
            NightWindow = newNightWindow,
        };

        if (
            !PlanningConfigValidator.TryValidate(
                candidateConfig,
                context.Year,
                context.Month,
                rosterIds,
                out var configError
            )
        )
        {
            clarifier.Add("invalid_config", configError.ToString());
            candidateConfig = currentConfig;
        }

        RemoveUnsupportedRuleDuplicates(unsupported, clarifications);

        var configChanged = !string.Equals(
            JsonSerializer.Serialize(candidateConfig),
            JsonSerializer.Serialize(currentConfig),
            StringComparison.Ordinal
        );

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
                if (!AiScheduleParsing.TryParseDate(raw.Area.From, out var parsedFrom))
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
                if (!AiScheduleParsing.TryParseDate(raw.Area.To, out var parsedTo))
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
                if (employeeIds.Count > 0 && (!hasInstruction || !AiTextIntent.HasOnlyKeyword(instruction)))
                {
                    var otherEmployeeIds = new HashSet<Guid>();
                    foreach (var edit in assignmentEdits)
                    {
                        otherEmployeeIds.Add(edit.EmployeeId);
                    }

                    var addedPreferences = newPreferences
                        .Where(preference => !currentConfig.Preferences.Contains(preference))
                        .ToArray();
                    var addedCycles = newCycles.Where(cycle => !currentConfig.Cycles.Contains(cycle)).ToArray();
                    var addedJointRules = newJointRules
                        .Where(rule => !currentConfig.JointRules.Contains(rule))
                        .ToArray();
                    foreach (var preference in addedPreferences)
                    {
                        otherEmployeeIds.Add(preference.EmployeeId);
                    }

                    foreach (var cycle in addedCycles)
                    {
                        otherEmployeeIds.Add(cycle.EmployeeId);
                    }

                    foreach (var jointRule in addedJointRules)
                    {
                        otherEmployeeIds.Add(jointRule.FirstEmployeeId);
                        otherEmployeeIds.Add(jointRule.SecondEmployeeId);
                    }

                    if (employeeIds.All(otherEmployeeIds.Contains))
                    {
                        employeeIds.Clear();
                    }
                }

                var exceptionDates = newDemand.Exceptions.Select(item => item.Date).ToHashSet();
                var areaDatesMatchExceptions =
                    (fromDate is not null || toDate is not null)
                    && (fromDate is null || exceptionDates.Contains(fromDate.Value))
                    && (toDate is null || exceptionDates.Contains(toDate.Value));
                if (areaDatesMatchExceptions && (!hasInstruction || !AiTextIntent.HasRecalcDateRange(instruction)))
                {
                    fromDate = null;
                    toDate = null;
                }

                if (
                    fromDate is not null
                    && toDate is not null
                    && (!hasInstruction || !AiTextIntent.HasRecalcDateRange(instruction))
                )
                {
                    var matchesOtherDate =
                        newPreferences
                            .Where(preference => !currentConfig.Preferences.Contains(preference))
                            .Any(preference => preference.Date >= fromDate && preference.Date <= toDate)
                        || assignmentEdits.Any(edit => edit.Date >= fromDate && edit.Date <= toDate);
                    if (matchesOtherDate)
                    {
                        fromDate = null;
                        toDate = null;
                    }
                }

                if (fromDate is not null && fromDate <= periodStart)
                {
                    fromDate = null;
                }

                if (toDate is not null && toDate >= periodEnd)
                {
                    toDate = null;
                }

                if (employeeIds.Count == 0 && fromDate is null && toDate is null)
                {
                    area = null;
                }
                else
                {
                    area = new RegenerationArea(employeeIds, fromDate, toDate);
                }
            }
        }

        var regenerate = raw.Regenerate == true && (!hasInstruction || AiTextIntent.HasRecalcRequest(instruction));
        if (!regenerate)
        {
            area = null;
        }

        if (assignmentEdits.Count == 0 && !configChanged && !regenerate && area is null)
        {
            if (clarifications.Count == 0 && IsVagueCommandInstruction(instruction))
            {
                clarifier.Add("model", "Уточните, что именно нужно изменить в графике.");
            }

            if (clarifications.Count == 0)
            {
                clarifier.Add("nothing_to_apply");
            }
        }

        var sourceFingerprint = ScheduleFingerprint.Compute(version);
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
                .ToArray(),
            sourceFingerprint
        );
        return new AiCommandResult(plan, clarifications, unsupported, rawJson);
    }

    private static bool IsVagueCommandInstruction(string instruction) =>
        Regex.IsMatch(
            instruction,
            @"(?:по\s+своему\s+усмотрению|на\s+сво[её]\s+усмотрение|как\s+(?:считаешь|лучше)|сделай\s+лучше|сократи\s+смены|улучши|зроби\s+краще|скороти\s+зміни|на\s+свій\s+розсуд|at\s+your\s+discretion|as\s+you\s+see\s+fit|make\s+it\s+better|shorten\s+shifts|improve\s+(?:the\s+)?schedule)",
            RegexOptions.IgnoreCase
        );

    private static void RemoveUnsupportedRuleDuplicates(
        List<string> unsupported,
        IReadOnlyList<AiClarification> clarifications
    )
    {
        if (unsupported.Count == 0)
        {
            return;
        }

        var invalidRulePrefixes = clarifications
            .Where(item => string.Equals(item.Code, "invalid_rule", StringComparison.Ordinal))
            .Select(item => DetailPrefix(item.Detail))
            .Where(prefix => prefix is "hours" or "dailyHours" or "days")
            .ToHashSet(StringComparer.Ordinal);
        if (invalidRulePrefixes.Count == 0)
        {
            return;
        }

        unsupported.RemoveAll(item =>
        {
            var text = (item ?? string.Empty).Trim();
            if (text.Length == 0 || !Regex.IsMatch(text, @"\d"))
            {
                return false;
            }

            var mentionsMonth = Regex.IsMatch(text, @"(?:месяц|місяць|\bmonth\b)", RegexOptions.IgnoreCase);
            var mentionsHours = Regex.IsMatch(text, @"(?:час|годин|\bhours?\b)", RegexOptions.IgnoreCase);
            if (invalidRulePrefixes.Contains("hours") && mentionsMonth && mentionsHours)
            {
                return true;
            }

            if (
                invalidRulePrefixes.Contains("dailyHours")
                && !mentionsMonth
                && mentionsHours
                && Regex.IsMatch(
                    text,
                    @"(?:сутк|добу|день|дні|смен|змін|\bday\b|\bshift\b|per\s+day|per\s+shift)",
                    RegexOptions.IgnoreCase
                )
            )
            {
                return true;
            }

            return invalidRulePrefixes.Contains("days")
                && Regex.IsMatch(text, @"(?:(?:рабоч|робоч)\w*\s+дн|working\s+days?)", RegexOptions.IgnoreCase);
        });
    }

    private static string DetailPrefix(string? detail)
    {
        var value = detail ?? string.Empty;
        var index = value.IndexOf(':');
        return index < 0 ? value : value[..index];
    }

    private static (Guid First, Guid Second) PairKey(Guid first, Guid second) =>
        string.CompareOrdinal(first.ToString("N"), second.ToString("N")) <= 0 ? (first, second) : (second, first);

    private static Employee? ResolveEmployeeOrClarify(
        string? name,
        IReadOnlyList<Employee> employees,
        AiClarificationCollector addClarification
    )
    {
        var employee = AiScheduleParsing.ResolveEmployee(name, employees, out var candidates);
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

    private static NumericRules MergeRules(
        NumericRules current,
        AiRawRules raw,
        int daysInMonth,
        AiClarificationCollector addClarification
    )
    {
        var rules = current;

        if (raw.MaxConsecutiveDays is int maxConsecutive)
        {
            if (maxConsecutive is < 0 or > 60)
            {
                addClarification.Add("invalid_rule", "maxConsecutiveDays");
            }
            else if (maxConsecutive == 0)
            {
                rules = rules with { MaxConsecutiveDays = null };
            }
            else
            {
                var priority = current.MaxConsecutivePriority;
                var parseCurrent = current.MaxConsecutiveDays is null ? PriorityLevel.High : priority;
                if (
                    !string.IsNullOrWhiteSpace(raw.MaxConsecutivePriority)
                    && !AiScheduleParsing.TryParsePriority(raw.MaxConsecutivePriority, parseCurrent, out priority)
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
            if (!AiScheduleParsing.TryParsePriority(raw.MaxConsecutivePriority, priority, out priority))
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
            if (!string.IsNullOrWhiteSpace(rest.Unit) && !AiScheduleParsing.TryParseRestUnit(rest.Unit, out unit))
            {
                addClarification.Add("invalid_rule", "minRestUnit:" + rest.Unit);
                restOk = false;
            }

            var priority = current.MinRestMinutes > 0 ? current.MinRestPriority : PriorityLevel.High;
            if (
                !string.IsNullOrWhiteSpace(rest.Priority)
                && !AiScheduleParsing.TryParsePriority(rest.Priority, priority, out priority)
            )
            {
                addClarification.Add("invalid_rule", "priority:" + rest.Priority);
                restOk = false;
            }

            if (restOk)
            {
                var minutes = unit == MinRestUnit.Days ? restValue * 1440d : restValue * 60d;
                if (!AiScheduleParsing.TryRoundAligned(minutes, out var aligned) || aligned < 0 || aligned > 7 * 1440)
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
            var effectiveMaxDailyHours = ResolveMaxDailyHours(raw, current);
            if (minHours is double minValue)
            {
                if (minValue == 0)
                {
                    candidateMin = null;
                }
                else if (!AiScheduleParsing.TryConvertHours(minValue, MaxMonthlyWorkMinutes, out var minutes))
                {
                    addClarification.Add(
                        "invalid_rule",
                        MonthlyHoursInvalidDetail(minValue, daysInMonth, effectiveMaxDailyHours)
                    );
                    ok = false;
                }
                else
                {
                    candidateMin = minutes;
                }
            }

            if (maxHours is double maxValue)
            {
                if (maxValue == 0)
                {
                    candidateMax = null;
                }
                else if (!AiScheduleParsing.TryConvertHours(maxValue, MaxMonthlyWorkMinutes, out var minutes))
                {
                    addClarification.Add(
                        "invalid_rule",
                        MonthlyHoursInvalidDetail(maxValue, daysInMonth, effectiveMaxDailyHours)
                    );
                    ok = false;
                }
                else
                {
                    candidateMax = minutes;
                }
            }

            if (ok && candidateMin is int lower && candidateMax is int upper && lower > upper)
            {
                addClarification.Add("invalid_rule", $"hours:range|{FormatRuleHours(lower)}|{FormatRuleHours(upper)}");
                ok = false;
            }

            var priority =
                current.MinWorkMinutes is null && current.MaxWorkMinutes is null
                    ? PriorityLevel.High
                    : current.HoursPriority;
            if (
                !string.IsNullOrWhiteSpace(raw.HoursPriority)
                && !AiScheduleParsing.TryParsePriority(raw.HoursPriority, priority, out priority)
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

        var minDailyHours = raw.MinDailyHours is double rawMinDaily ? rawMinDaily : (double?)null;
        var maxDailyHours = raw.MaxDailyHours is double rawMaxDaily ? rawMaxDaily : (double?)null;
        if (
            minDailyHours is not null
            || maxDailyHours is not null
            || !string.IsNullOrWhiteSpace(raw.DailyHoursPriority)
        )
        {
            var candidateMin = current.MinDailyWorkMinutes;
            var candidateMax = current.MaxDailyWorkMinutes;
            var ok = true;
            if (minDailyHours is double minValue)
            {
                if (minValue == 0)
                {
                    candidateMin = null;
                }
                else if (!AiScheduleParsing.TryConvertHours(minValue, MaxDailyWorkMinutes, out var minutes))
                {
                    addClarification.Add("invalid_rule", DailyHoursInvalidDetail(minValue));
                    ok = false;
                }
                else
                {
                    candidateMin = minutes;
                }
            }

            if (maxDailyHours is double maxValue)
            {
                if (maxValue == 0)
                {
                    candidateMax = null;
                }
                else if (!AiScheduleParsing.TryConvertHours(maxValue, MaxDailyWorkMinutes, out var minutes))
                {
                    addClarification.Add("invalid_rule", DailyHoursInvalidDetail(maxValue));
                    ok = false;
                }
                else
                {
                    candidateMax = minutes;
                }
            }

            if (ok && candidateMin is int lower && candidateMax is int upper && lower > upper)
            {
                addClarification.Add(
                    "invalid_rule",
                    $"dailyHours:range|{FormatRuleHours(lower)}|{FormatRuleHours(upper)}"
                );
                ok = false;
            }

            var priority =
                current.MinDailyWorkMinutes is null && current.MaxDailyWorkMinutes is null
                    ? PriorityLevel.High
                    : current.DailyHoursPriority;
            if (
                !string.IsNullOrWhiteSpace(raw.DailyHoursPriority)
                && !AiScheduleParsing.TryParsePriority(raw.DailyHoursPriority, priority, out priority)
            )
            {
                addClarification.Add("invalid_rule", "priority:" + raw.DailyHoursPriority);
                ok = false;
            }

            if (ok)
            {
                rules = rules with
                {
                    MinDailyWorkMinutes = candidateMin,
                    MaxDailyWorkMinutes = candidateMax,
                    DailyHoursPriority = priority,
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
                if (minDay == 0)
                {
                    candidateMin = null;
                }
                else if (minDay is < 1 or > 31)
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
                if (maxDay == 0)
                {
                    candidateMax = null;
                }
                else if (maxDay is < 1 or > 31)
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
                addClarification.Add(
                    "invalid_rule",
                    "days:range|"
                        + lower.ToString(CultureInfo.InvariantCulture)
                        + "|"
                        + upper.ToString(CultureInfo.InvariantCulture)
                );
                ok = false;
            }

            var priority =
                current.MinWorkDays is null && current.MaxWorkDays is null ? PriorityLevel.High : current.DaysPriority;
            if (
                !string.IsNullOrWhiteSpace(raw.DaysPriority)
                && !AiScheduleParsing.TryParsePriority(raw.DaysPriority, priority, out priority)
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

        if (
            rules.MinWorkMinutes is int minMonthlyMinutes
            && rules.MaxDailyWorkMinutes is int maxDailyMinutes
            && rules.HoursPriority == PriorityLevel.Mandatory
            && rules.DailyHoursPriority == PriorityLevel.Mandatory
        )
        {
            var effectiveDays = daysInMonth;
            if (rules.MaxWorkDays is int maxWorkDays && rules.DaysPriority == PriorityLevel.Mandatory)
            {
                effectiveDays = Math.Min(effectiveDays, maxWorkDays);
            }

            var maxMonthlyMinutes = maxDailyMinutes * effectiveDays;
            if (minMonthlyMinutes > maxMonthlyMinutes)
            {
                addClarification.Add(
                    "invalid_rule",
                    "hours:daily_conflict|"
                        + FormatRuleHours(minMonthlyMinutes)
                        + "|"
                        + FormatRuleHours(maxDailyMinutes)
                        + "|"
                        + FormatRuleHours(maxMonthlyMinutes)
                        + "|"
                        + effectiveDays.ToString(CultureInfo.InvariantCulture)
                );
            }
        }

        return rules;
    }

    private const int MaxMonthlyWorkMinutes = 31 * 1440;
    private const int MaxDailyWorkMinutes = 1440;
    private const int MaxMonthlyHours = 31 * 24;

    private static double? ResolveMaxDailyHours(AiRawRules raw, NumericRules current)
    {
        if (raw.MaxDailyHours is double rawMax)
        {
            if (rawMax == 0)
            {
                return null;
            }

            return AiScheduleParsing.TryConvertHours(rawMax, MaxDailyWorkMinutes, out var minutes)
                ? minutes / 60d
                : null;
        }

        return current.MaxDailyWorkMinutes is int currentMinutes && currentMinutes > 0 ? currentMinutes / 60d : null;
    }

    private static string MonthlyHoursInvalidDetail(double value, int daysInMonth, double? maxDailyHours)
    {
        if (!double.IsFinite(value) || value * 60d <= MaxMonthlyWorkMinutes)
        {
            return "hours";
        }

        var requested = FormatRuleHours(value);
        if (maxDailyHours is double daily && daily > 0)
        {
            var maxFromDaily = daily * daysInMonth;
            return "hours:max|"
                + requested
                + "|"
                + MaxMonthlyHours.ToString(CultureInfo.InvariantCulture)
                + "|"
                + FormatRuleHours(daily)
                + "|"
                + FormatRuleHours(maxFromDaily)
                + "|"
                + daysInMonth.ToString(CultureInfo.InvariantCulture);
        }

        return "hours:max|" + requested + "|" + MaxMonthlyHours.ToString(CultureInfo.InvariantCulture);
    }

    private static string DailyHoursInvalidDetail(double value)
    {
        if (!double.IsFinite(value) || value * 60d <= MaxDailyWorkMinutes)
        {
            return "dailyHours";
        }

        return "dailyHours:max|" + FormatRuleHours(value) + "|24";
    }

    private static string FormatRuleHours(int minutes) => FormatRuleHours(minutes / 60d);

    private static string FormatRuleHours(double hours) => hours.ToString("0.##", CultureInfo.InvariantCulture);

    private static DemandConfig MergeDemand(
        DemandConfig current,
        AiRawDemand raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        AiClarificationCollector addClarification
    )
    {
        var hasWeekdayDemands = raw.WeekdayDemands is { Count: > 0 };
        var hasWorkingDays = raw.WorkingDays is { Count: > 0 };
        var hasExceptions = raw.Exceptions is { Count: > 0 };
        var hasAnyBaseField =
            !string.IsNullOrWhiteSpace(raw.Start)
            || !string.IsNullOrWhiteSpace(raw.End)
            || raw.MinStaff is not null
            || raw.MaxStaff is not null;

        if (hasWeekdayDemands)
        {
            return MergeDemandPerWeekday(current, raw, periodStart, periodEnd, addClarification);
        }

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
            if (!AiScheduleParsing.TryParseDay(dayText, out var day))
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

        var startOk = AiScheduleParsing.TryParseTime(raw.Start, out var startMinute);
        var endOk = AiScheduleParsing.TryParseTime(raw.End, out var endMinute);
        if (string.IsNullOrWhiteSpace(raw.Start) || string.IsNullOrWhiteSpace(raw.End))
        {
            addClarification.Add("demand_missing", "hours");
            ok = false;
        }
        else if (!startOk || !endOk || endMinute <= startMinute)
        {
            addClarification.Add("invalid_demand", "hours");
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
                    : AiScheduleParsing.NeutralNonWorkingDay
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

    private static DemandConfig MergeDemandPerWeekday(
        DemandConfig current,
        AiRawDemand raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        AiClarificationCollector addClarification
    )
    {
        var ok = true;
        var demandsByDay = new Dictionary<DayOfWeek, DemandDay>();
        foreach (var item in raw.WeekdayDemands!)
        {
            if (item is null)
            {
                continue;
            }

            if (!AiScheduleParsing.TryParseDay(item.Day, out var day))
            {
                addClarification.Add("invalid_demand", "day:" + (item.Day ?? string.Empty));
                ok = false;
                continue;
            }

            if (demandsByDay.ContainsKey(day))
            {
                addClarification.Add("invalid_demand", "day:" + (item.Day ?? string.Empty));
                ok = false;
                continue;
            }

            var startOk = AiScheduleParsing.TryParseTime(item.Start, out var start);
            var endOk = AiScheduleParsing.TryParseTime(item.End, out var end);
            if (!startOk || !endOk || end <= start)
            {
                addClarification.Add("invalid_demand", "hours");
                ok = false;
                continue;
            }

            if (
                item.MinStaff is not int minStaff
                || item.MaxStaff is not int maxStaff
                || minStaff < 0
                || maxStaff < 1
                || maxStaff < minStaff
                || maxStaff > 1000
            )
            {
                addClarification.Add("invalid_demand", "staff");
                ok = false;
                continue;
            }

            demandsByDay[day] = new DemandDay(true, start, end, minStaff, maxStaff);
        }

        if (demandsByDay.Count == 0)
        {
            addClarification.Add("demand_missing", "days");
            ok = false;
        }

        if (!ok)
        {
            return current;
        }

        var exceptions = current.Exceptions.ToList();
        if (raw.Exceptions is not null)
        {
            if (!MergeExceptionList(exceptions, raw.Exceptions, raw, periodStart, periodEnd, addClarification))
            {
                return current;
            }
        }

        var weekdays = Enum.GetValues<DayOfWeek>()
            .Select(day => new WeekdayDemand(
                day,
                demandsByDay.TryGetValue(day, out var demand) ? demand : AiScheduleParsing.NeutralNonWorkingDay
            ))
            .ToArray();
        return new DemandConfig(weekdays, exceptions, current.Positions);
    }

    private static DemandConfig MergeDemandExceptions(
        DemandConfig current,
        AiRawDemand raw,
        DateOnly periodStart,
        DateOnly periodEnd,
        AiClarificationCollector addClarification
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
        AiClarificationCollector addClarification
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

            if (!AiScheduleParsing.TryParseDate(item.Date, out var date))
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
                updated.RemoveAll(existing => existing.Date == date);
                continue;
            }

            DemandDay demand;
            if (item.Working == false)
            {
                demand = AiScheduleParsing.NeutralNonWorkingDay;
            }
            else
            {
                var startText = string.IsNullOrWhiteSpace(item.Start) ? rawDemand.Start : item.Start;
                var endText = string.IsNullOrWhiteSpace(item.End) ? rawDemand.End : item.End;
                var minStaff = item.MinStaff ?? rawDemand.MinStaff;
                var maxStaff = item.MaxStaff ?? rawDemand.MaxStaff;
                var startOk = AiScheduleParsing.TryParseTime(startText, out var start);
                var endOk = AiScheduleParsing.TryParseTime(endText, out var end);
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
        AiClarificationCollector addClarification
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

        if (!AiScheduleParsing.TryParsePreferenceType(raw.Type, out var type))
        {
            addClarification.Add("invalid_preference", "type:" + (raw.Type ?? string.Empty));
            return null;
        }

        var priority = PriorityLevel.Medium;
        if (
            !string.IsNullOrWhiteSpace(raw.Priority)
            && (
                !AiScheduleParsing.TryParsePriority(raw.Priority, PriorityLevel.Medium, out priority)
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
                    !AiScheduleParsing.TryParseDate(raw.Date, out var parsedDate)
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
                if (!AiScheduleParsing.TryParseTime(raw.Time, out var minute) || minute >= 1440)
                {
                    addClarification.Add("invalid_preference", "time");
                    return null;
                }

                startMinute = minute;
                break;
        }

        return new EmployeePreference(employee.Id, type, date, startMinute, priority);
    }

    private static readonly Regex ExplicitWeekdaySelectionRegex = new(
        @"(?:по\s+будням|по\s+выходным|ежедневно|каждый\s+день|\bweekdays?\b|\bweekends?\b|\bevery\s+day\b|щодня|щоденно|\b(?:пн|вт|ср|чт|пт|сб|вс)\b|понедельник\w*|вторник\w*|сред[ау]\w*|четверг\w*|пятниц\w*|суббот\w*|воскресень\w*|monday|tuesday|wednesday|thursday|friday|saturday|sunday|понеділ\w*|вівтор\w*|серед\w*|четвер\w*|п['’]ятниц\w*|субот\w*|неділ\w*|weekdays?\s+from)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static bool HasExplicitWeekdaySelection(string instruction) =>
        ExplicitWeekdaySelectionRegex.IsMatch(instruction);

    private static bool HasCommandExceptionIntent(string instruction) =>
        Regex.IsMatch(
            instruction,
            @"(?:не\s+работаем|не\s+працюємо|не\s+будем\s+работать|non[-\s]?working|holiday|исключени|exception|работаем\s+с\s+\d|working\s+from|выходной\s+для\s+всех)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

    private static bool HasCommandDemandHeadcountIndicator(string text) =>
        AiInstructionText.HasHeadcountNoun(text)
        || Regex.IsMatch(
            text,
            @"(?:нужно|нужны|need|requires?|with)\s+\d|(?:минимум|максимум|мінімум|не\s+менее|не\s+более|не\s+меньше|не\s+больше|не\s+більше|at\s+least|at\s+most|minimum|maximum|min|max|от|from)\s*\d|\d+\s*(?:сотрудник|человек|employee|people|staff)",
            RegexOptions.IgnoreCase
        );

    private static string GetCommandDemandText(string instruction)
    {
        var parts = AiInstructionText
            .SplitSentences(instruction)
            .Where(sentence =>
                HasCommandDemandHeadcountIndicator(sentence)
                && (
                    HasExplicitWeekdaySelection(sentence)
                    || AiTextIntent.HasWeekdayExpression(sentence)
                    || AiTextIntent.HasTimeRangeExpression(sentence)
                )
            )
            .ToArray();
        return string.Join(" ", parts);
    }

    private static bool HasCommandRemovalExceptionPattern(string instruction) =>
        Regex.IsMatch(
            instruction,
            @"(?:убери|удали|удалить|сними|отмени|remove|delete|clear)\w*[^.;\n]{0,60}(?:исключени|exception)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

    private static bool HasCommandDemandIntent(string instruction)
    {
        return HasExplicitWeekdaySelection(instruction)
            || HasCommandExceptionIntent(instruction)
            || Regex.IsMatch(
                instruction,
                @"(?:сотрудник|человек|люд|працівник|employee|people|staff|persons?)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            )
            || Regex.IsMatch(
                instruction,
                @"(?:нужно|нужны|need|requires?)\s+\d",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            );
    }

    private static int? TryMonthNumber(string token)
    {
        var normalized = token.Trim().ToLowerInvariant().Replace('ё', 'е');
        (int Month, string Pattern)[] months =
        [
            (1, @"^(?:январ|january|jan)"),
            (2, @"^(?:феврал|february|feb|лют)"),
            (3, @"^(?:март|march|mar|берез)"),
            (4, @"^(?:апрел|april|apr|квіт)"),
            (5, @"^(?:ма[йя]|may|трав)"),
            (6, @"^(?:июн|june|jun|черв)"),
            (7, @"^(?:июл|july|jul|лип)"),
            (8, @"^(?:август|august|aug|серп)"),
            (9, @"^(?:сентябр|september|sep|вер)"),
            (10, @"^(?:октябр|october|oct|жовт)"),
            (11, @"^(?:ноябр|november|nov|листопад)"),
            (12, @"^(?:декабр|december|dec|груд)"),
        ];
        foreach (var (month, pattern) in months)
        {
            if (Regex.IsMatch(normalized, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return month;
            }
        }

        return null;
    }

    private static List<DateOnly> ExtractCommandDates(string text, int defaultYear)
    {
        var dates = new List<DateOnly>();
        foreach (Match match in Regex.Matches(text, @"(?<!\d)(\d{4})-(\d{2})-(\d{2})(?!\d)"))
        {
            if (
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var month)
                && int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                && month is >= 1 and <= 12
                && day >= 1
                && day <= DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month)
            )
            {
                dates.Add(new DateOnly(year, month, day));
            }
        }

        foreach (Match match in Regex.Matches(text, @"(?<!\d)(\d{1,2})\s+([\p{L}]+)(?:\s+(\d{4}))?(?!\d)"))
        {
            var month = TryMonthNumber(match.Groups[2].Value);
            if (month is null)
            {
                continue;
            }

            var year = match.Groups[3].Success
                ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)
                : defaultYear;
            if (
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                && day >= 1
                && day <= DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month.Value)
            )
            {
                dates.Add(new DateOnly(year, month.Value, day));
            }
        }

        foreach (Match match in Regex.Matches(text, @"\b([\p{L}]+)\s+(\d{1,2})(?:,?\s+(\d{4}))?\b"))
        {
            var month = TryMonthNumber(match.Groups[1].Value);
            if (month is null)
            {
                continue;
            }

            var year = match.Groups[3].Success
                ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)
                : defaultYear;
            if (
                int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                && day >= 1
                && day <= DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month.Value)
            )
            {
                dates.Add(new DateOnly(year, month.Value, day));
            }
        }

        return dates.Distinct().OrderBy(date => date).ToList();
    }

    private static void ApplyCommandInstructionGuards(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        PlanningConfig reference,
        DateOnly periodStart,
        DateOnly periodEnd,
        int year,
        int month,
        AiClarificationCollector clarifier
    )
    {
        void AddUnsupported()
        {
            raw.Unsupported = AiUnsupportedCollector.AddUnique(raw.Unsupported, instruction);
        }

        static string NormalizeUnsupportedText(string value) =>
            value.Trim().TrimEnd('.', '!', '?', ';', ':', ' ').Trim();

        if (raw.Unsupported is { Count: > 0 })
        {
            raw.Unsupported.RemoveAll(item =>
            {
                if (string.IsNullOrWhiteSpace(item))
                {
                    return false;
                }

                var trimmed = item.Trim();
                if (AiTextIntent.IsPromptInjectionText(trimmed))
                {
                    return true;
                }

                if (
                    Regex.IsMatch(
                        trimmed,
                        @"(?:доступност|availability|не\s+может\s+работать)",
                        RegexOptions.IgnoreCase
                    )
                )
                {
                    return true;
                }

                if (
                    Regex.IsMatch(
                        trimmed,
                        @"(?:не\s+может\s+быть\s+применен|невозможно\s+реализовать|нельзя\s+применить|невозможно\s+в\s+рамках|cannot\s+be\s+applied|not\s+possible|cannot\s+be\s+done|out\s+of\s+scope|scope|области\s+пересчета)",
                        RegexOptions.IgnoreCase
                    )
                )
                {
                    return true;
                }

                if (raw.AssignmentEdits is not { Count: > 0 })
                {
                    return false;
                }

                var normalizedItem = NormalizeUnsupportedText(trimmed);
                var normalizedInstruction = NormalizeUnsupportedText(instruction);
                return normalizedInstruction.Length > 0
                    && (
                        string.Equals(normalizedItem, normalizedInstruction, StringComparison.OrdinalIgnoreCase)
                        || normalizedInstruction.Contains(normalizedItem, StringComparison.OrdinalIgnoreCase)
                        || normalizedItem.Contains(normalizedInstruction, StringComparison.OrdinalIgnoreCase)
                    );
            });
        }

        var fairness = AiTextIntent.ParseFairnessDirectives(instruction);
        var fairnessSupported =
            fairness.DistributeLoad is not null
            || fairness.DistributeNight is not null
            || fairness.DistributeWeekend is not null
            || fairness.MinimizeHours is not null;
        if (fairnessSupported)
        {
            if (raw.Unsupported is { Count: > 0 })
            {
                raw.Unsupported.RemoveAll(item =>
                    !string.IsNullOrWhiteSpace(item)
                    && Regex.IsMatch(
                        item,
                        @"(?:равномерн|нагрузк|загрузк|навантажен|ночн|нічн|night|weekend|выходн|вихідн|минимиз|minimi)",
                        RegexOptions.IgnoreCase
                    )
                );
            }

            raw.Rules ??= new AiRawRules();
            if (fairness.DistributeLoad is bool load)
            {
                raw.Rules.DistributeLoad = load;
            }

            if (fairness.DistributeNight is bool night)
            {
                raw.Rules.DistributeNight = night;
            }

            if (fairness.DistributeWeekend is bool weekend)
            {
                raw.Rules.DistributeWeekend = weekend;
            }

            if (fairness.MinimizeHours is bool minimize)
            {
                raw.Rules.MinimizeHours = minimize;
            }
        }

        if (AiTextIntent.HasUnalignedClockTime(instruction))
        {
            foreach (
                var sentence in AiInstructionText.SplitSentences(instruction).Where(AiTextIntent.HasUnalignedClockTime)
            )
            {
                if (AiTextIntent.HasWishKeyword(sentence))
                {
                    raw.Preferences = null;
                    clarifier.Add("invalid_preference", "time");
                }
                else if (AiInstructionText.HasHeadcountNoun(sentence) || HasExplicitWeekdaySelection(sentence))
                {
                    raw.Demand = null;
                    clarifier.Add("invalid_demand", "hours");
                }
                else
                {
                    raw.AssignmentEdits = null;
                    clarifier.Add("invalid_edit", "time");
                }
            }
        }

        ApplyCommandRuleGuards(raw, instruction, workers: employees, clarifier);

        var removedAssignments = ApplyCommandUnsupportedGuards(raw, instruction, employees, AddUnsupported);
        GuardCommandEmployeeReferences(raw, instruction, employees, clarifier);
        ApplyCommandDemandGuards(raw, instruction, reference, periodStart, periodEnd, year, month, clarifier);
        ApplyCommandCycleAndNightGuards(raw, instruction, employees, periodStart, clarifier);
        ApplyCommandPositionFallback(raw, instruction, employees);

        if (raw.Preferences is { Count: > 0 })
        {
            if (!AiTextIntent.HasWishKeyword(instruction))
            {
                var mentionedDates = ExtractCommandDates(instruction, year);
                var convertedEdits = new List<AiRawAssignmentEdit>();
                foreach (var preference in raw.Preferences)
                {
                    if (
                        preference is null
                        || AiScheduleParsing.NormalizeText(preference.Type) != "day_off_on_date"
                        || string.IsNullOrWhiteSpace(preference.Employee)
                        || string.IsNullOrWhiteSpace(preference.Date)
                        || !AiScheduleParsing.TryParseDate(preference.Date, out var preferenceDate)
                    )
                    {
                        continue;
                    }

                    if (
                        !mentionedDates.Contains(preferenceDate)
                        && !instruction.Contains(
                            preferenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        continue;
                    }

                    var preferenceEmployee = AiScheduleParsing.ResolveEmployee(preference.Employee, employees, out _);
                    if (preferenceEmployee is null)
                    {
                        continue;
                    }

                    var conflictsWithWork =
                        raw.AssignmentEdits?.Any(edit =>
                            edit is not null
                            && AiScheduleParsing.NormalizeText(edit.Action) == "set"
                            && AiScheduleParsing.NormalizeText(edit.Status) == "work"
                            && AiScheduleParsing.TryParseDate(edit.Date, out var editDate)
                            && editDate == preferenceDate
                            && string.Equals(
                                AiScheduleParsing.ResolveEmployee(edit.Employee, employees, out _)?.Id.ToString(),
                                preferenceEmployee.Id.ToString(),
                                StringComparison.OrdinalIgnoreCase
                            )
                        ) == true;
                    if (conflictsWithWork)
                    {
                        continue;
                    }

                    convertedEdits.Add(
                        new AiRawAssignmentEdit
                        {
                            Employee = preference.Employee,
                            Date = preference.Date,
                            Action = "set",
                            Status = "day_off",
                        }
                    );
                }

                raw.Preferences = null;
                if (convertedEdits.Count > 0)
                {
                    raw.AssignmentEdits ??= [];
                    raw.AssignmentEdits.AddRange(convertedEdits);
                }
            }
        }

        if (removedAssignments && raw.AssignmentEdits is { Count: 0 })
        {
            raw.AssignmentEdits = null;
        }
    }

    private static bool ApplyCommandUnsupportedGuards(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        Action addUnsupported
    )
    {
        var clearedAssignmentEdits = false;
        if (AiTextIntent.HasFixedShiftWord(instruction))
        {
            raw.Rules = null;
            addUnsupported();
        }

        if (AiTextIntent.HasSwapShiftsPattern(instruction))
        {
            raw.JointRules = null;
            addUnsupported();
        }

        if (AiTextIntent.HasRemoveJointRulePattern(instruction))
        {
            raw.JointRules = null;
            addUnsupported();
        }

        if (
            AiTextIntent.HasRemovePreferencePattern(instruction)
            || AiTextIntent.HasReplacePreferencePattern(instruction)
        )
        {
            raw.Preferences = null;
            addUnsupported();
        }

        if (AiTextIntent.HasRemoveCyclePattern(instruction))
        {
            raw.Cycles = null;
            addUnsupported();
        }

        if (AiTextIntent.HasMinimizeChangesPattern(instruction))
        {
            addUnsupported();
        }

        if (AiTextIntent.HasAddEmployeePattern(instruction))
        {
            if (
                raw.Positions is { Count: > 0 }
                && !Regex.IsMatch(instruction, @"(?:минимум|мінімум|minimum|at\s+least)\s+\d")
            )
            {
                raw.Positions = null;
            }

            addUnsupported();
        }

        if (
            AiTextIntent.HasHourlyDemandPattern(instruction)
            || AiInstructionText.HasSplitDemandPattern(
                instruction,
                skipDateSentences: false,
                skipNumberWordSentences: true
            )
        )
        {
            raw.Demand = null;
            addUnsupported();
        }

        if (
            Regex.IsMatch(
                instruction,
                @"(?:отсутств\w*|absent\w*|немає)[^.;\n]{0,60}\d{1,2}[:.]\d{2}",
                RegexOptions.IgnoreCase
            )
            || AiInstructionText
                .SplitSentences(instruction)
                .Any(sentence =>
                    Regex.IsMatch(sentence, @"(?:отсутств\w*|absent\w*)", RegexOptions.IgnoreCase)
                    && AiTextIntent.HasTimeRangeExpression(sentence)
                )
        )
        {
            raw.AssignmentEdits = null;
            clearedAssignmentEdits = true;
            addUnsupported();
        }

        if (
            Regex.IsMatch(
                instruction,
                @"(?:две\s+смены|дві\s+зміни|two\s+shifts|multiple\s+shifts)",
                RegexOptions.IgnoreCase
            )
            || (
                raw.AssignmentEdits is { Count: > 1 }
                && raw.AssignmentEdits.Where(item =>
                        item is not null && AiScheduleParsing.NormalizeText(item.Action) == "set"
                    )
                    .GroupBy(item => (item.Employee ?? string.Empty, item.Date ?? string.Empty), TupleComparer)
                    .Any(group => group.Count() > 1)
            )
        )
        {
            if (raw.AssignmentEdits is not null)
            {
                raw.AssignmentEdits = raw
                    .AssignmentEdits.GroupBy(
                        item => (item?.Employee ?? string.Empty, item?.Date ?? string.Empty),
                        TupleComparer
                    )
                    .Where(group => group.Count() <= 1)
                    .SelectMany(group => group)
                    .ToList();
            }

            clearedAssignmentEdits = true;
            addUnsupported();
        }

        if (
            Regex.IsMatch(instruction, @"\b(?:статус\w*|status)\b", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(
                instruction,
                @"(?:выходн\w*|вихідн\w*|отпуск\w*|відпуст\w*|больнич\w*|лікарнян\w*|day\s*off|vacation|sick)",
                RegexOptions.IgnoreCase
            )
        )
        {
            raw.AssignmentEdits = null;
            clearedAssignmentEdits = true;
            addUnsupported();
        }

        if (
            Regex.IsMatch(
                instruction,
                @"\bдолжен\b\s+(?!работать|работает|отдыхать|быть|выходить|начинать|заканчивать|получить|иметь|уйти|прийти)\p{L}+",
                RegexOptions.IgnoreCase
            )
        )
        {
            addUnsupported();
        }

        return clearedAssignmentEdits;
    }

    private static readonly IEqualityComparer<(string Employee, string Date)> TupleComparer = new TupleStringComparer();

    private sealed class TupleStringComparer : IEqualityComparer<(string Employee, string Date)>
    {
        public bool Equals((string Employee, string Date) x, (string Employee, string Date) y)
        {
            return string.Equals(x.Employee, y.Employee, StringComparison.Ordinal)
                && string.Equals(x.Date, y.Date, StringComparison.Ordinal);
        }

        public int GetHashCode((string Employee, string Date) obj)
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.Employee ?? string.Empty),
                StringComparer.Ordinal.GetHashCode(obj.Date ?? string.Empty)
            );
        }
    }

    private static void ApplyCommandRuleGuards(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> workers,
        AiClarificationCollector clarifier
    )
    {
        static bool IsRestClause(string clause) =>
            Regex.IsMatch(clause, @"(?:отдых|відпочин|rest\b)", RegexOptions.IgnoreCase);

        static bool IsConsecutiveClause(string clause) =>
            Regex.IsMatch(clause, @"(?:подряд|підряд|consecutive|in\s+a\s+row)", RegexOptions.IgnoreCase);

        static bool IsMonthlyClause(string clause) =>
            Regex.IsMatch(clause, @"(?:месяц|місяць|\bmonth\b)", RegexOptions.IgnoreCase)
            && Regex.IsMatch(clause, @"(?:час|годин|\bhours?\b)", RegexOptions.IgnoreCase);

        static bool IsDailyClause(string clause) =>
            !IsRestClause(clause)
            && !IsMonthlyClause(clause)
            && (
                Regex.IsMatch(clause, @"(?:сутки|суток|в\s+сутки|в\s+день|добу|годин)", RegexOptions.IgnoreCase)
                || (
                    Regex.IsMatch(clause, @"(?:смен|змін)", RegexOptions.IgnoreCase)
                    && Regex.IsMatch(clause, @"(?:час|годин)", RegexOptions.IgnoreCase)
                )
                || Regex.IsMatch(
                    clause,
                    @"\b(?:per\s+day|per\s+shift|hours?\s*/\s*(?:day|shift)|hours?\s+(?:per|a)\s+(?:day|shift)|at\s+(?:most|least)\s+\d+(?:\.\d+)?\s+hours)\b",
                    RegexOptions.IgnoreCase
                )
            );

        static bool IsDaysClause(string clause) =>
            (
                Regex.IsMatch(clause, @"(?:рабоч|робоч)\w*\s+дн\w*", RegexOptions.IgnoreCase)
                || Regex.IsMatch(clause, @"\bworking\s+days?\b", RegexOptions.IgnoreCase)
            ) && !IsConsecutiveClause(clause);

        static bool HasMinWord(string clause) =>
            Regex.IsMatch(
                clause,
                @"(?:минимальн\w*|минимум|мінімальн\w*|мінімум|не\s+менее|не\s+меньше|не\s+менш|at\s+least|no\s+less\s+than|not\s+less\s+than|\bminimum\b|\bmin\b)",
                RegexOptions.IgnoreCase
            );

        static bool HasMaxWord(string clause) =>
            Regex.IsMatch(
                clause,
                @"(?:максимальн\w*|максимум|не\s+более|не\s+больше|не\s+більше|не\s+більш|at\s+most|no\s+more\s+than|not\s+more\s+than|no\s+longer\s+than|\bmaximum\b|\bmax\b)",
                RegexOptions.IgnoreCase
            );

        static bool IsRangeClause(string clause) =>
            Regex.IsMatch(clause, @"(?:от|from)\s+\d+(?:[.,]\d+)?\s*(?:до|to)\s*\d+", RegexOptions.IgnoreCase);

        var clauses = AiInstructionText.SplitClauses(instruction);
        var consecutiveClauses = clauses.Where(IsConsecutiveClause).ToArray();
        var restClauses = clauses.Where(IsRestClause).ToArray();
        var monthlyClauses = clauses.Where(IsMonthlyClause).ToArray();
        var dailyClauses = clauses.Where(IsDailyClause).ToArray();
        var daysClauses = clauses.Where(IsDaysClause).ToArray();
        var anyRuleMention =
            consecutiveClauses.Length > 0
            || restClauses.Length > 0
            || monthlyClauses.Length > 0
            || dailyClauses.Length > 0
            || daysClauses.Length > 0;
        var removalInstruction = Regex.IsMatch(
            instruction,
            @"(?:убери|удали|удалить|сними|отмени|remove|delete|clear)\w*",
            RegexOptions.IgnoreCase
        );
        if (raw.Rules is null && !anyRuleMention)
        {
            return;
        }

        raw.Rules ??= new AiRawRules();
        var rules = raw.Rules;

        foreach (
            Match rangeMatch in Regex.Matches(
                instruction,
                @"(?:от|from)\s+(\d+(?:[.,]\d+)?)\s+(?:до|to)\s+(\d+(?:[.,]\d+)?)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            )
        )
        {
            var minText = rangeMatch.Groups[1].Value.Replace(',', '.');
            var maxText = rangeMatch.Groups[2].Value.Replace(',', '.');
            if (
                !double.TryParse(minText, NumberStyles.Float, CultureInfo.InvariantCulture, out var minValue)
                || !double.TryParse(maxText, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxValue)
                || minValue <= maxValue
            )
            {
                continue;
            }

            var clause = clauses.FirstOrDefault(part =>
                part.Contains(rangeMatch.Value, StringComparison.OrdinalIgnoreCase)
            ) ?? rangeMatch.Value;
            if (IsMonthlyClause(clause))
            {
                rules.MinHours = null;
                rules.MaxHours = null;
                clarifier.Add("invalid_rule", "hours");
            }
            else if (IsDailyClause(clause))
            {
                rules.MinDailyHours = null;
                rules.MaxDailyHours = null;
                clarifier.Add("invalid_rule", "dailyHours");
            }
            else if (IsDaysClause(clause))
            {
                rules.MinDays = null;
                rules.MaxDays = null;
                clarifier.Add("invalid_rule", "days");
            }
        }

        if (removalInstruction)
        {
            foreach (var clause in clauses)
            {
                if (
                    !Regex.IsMatch(clause, @"(?:убери|удали|сними|отмени|remove|delete|clear)", RegexOptions.IgnoreCase)
                )
                {
                    continue;
                }

                if (IsConsecutiveClause(clause))
                {
                    rules.MaxConsecutiveDays = 0;
                }
                else if (IsRestClause(clause))
                {
                    rules.MinRest = new AiRawRest
                    {
                        Value = 0,
                        Unit = "hours",
                        Priority = null,
                    };
                }
                else if (IsMonthlyClause(clause))
                {
                    var hasMin = HasMinWord(clause);
                    var hasMax = HasMaxWord(clause);
                    if (hasMin || !hasMax)
                    {
                        rules.MinHours = 0;
                    }

                    if (hasMax || !hasMin)
                    {
                        rules.MaxHours = 0;
                    }
                }
                else if (IsDailyClause(clause))
                {
                    var hasMin = HasMinWord(clause);
                    var hasMax = HasMaxWord(clause);
                    if (hasMin || !hasMax)
                    {
                        rules.MinDailyHours = 0;
                    }

                    if (hasMax || !hasMin)
                    {
                        rules.MaxDailyHours = 0;
                    }
                }
                else if (IsDaysClause(clause))
                {
                    var hasMin = HasMinWord(clause);
                    var hasMax = HasMaxWord(clause);
                    if (hasMin || !hasMax)
                    {
                        rules.MinDays = 0;
                    }

                    if (hasMax || !hasMin)
                    {
                        rules.MaxDays = 0;
                    }
                }
            }
        }

        if (consecutiveClauses.Length == 0)
        {
            rules.MaxConsecutiveDays = null;
            rules.MaxConsecutivePriority = null;
        }

        if (restClauses.Length == 0)
        {
            rules.MinRest = null;
        }

        if (monthlyClauses.Length == 0)
        {
            rules.MinHours = null;
            rules.MaxHours = null;
            rules.HoursPriority = null;
        }
        else
        {
            var hasRange = monthlyClauses.Any(IsRangeClause);
            var hasMin = hasRange || monthlyClauses.Any(HasMinWord);
            var hasMax = hasRange || monthlyClauses.Any(HasMaxWord);
            if (hasMax && !hasMin)
            {
                if (rules.MaxHours is null && rules.MinHours is not null)
                {
                    rules.MaxHours = rules.MinHours;
                }

                rules.MinHours = null;
            }
            else if (hasMin && !hasMax)
            {
                if (rules.MinHours is null && rules.MaxHours is not null)
                {
                    rules.MinHours = rules.MaxHours;
                }

                rules.MaxHours = null;
            }
        }

        if (dailyClauses.Length == 0)
        {
            rules.MinDailyHours = null;
            rules.MaxDailyHours = null;
            rules.DailyHoursPriority = null;
        }
        else
        {
            var hasRange = dailyClauses.Any(IsRangeClause);
            var hasMin = hasRange || dailyClauses.Any(HasMinWord);
            var hasMax = hasRange || dailyClauses.Any(HasMaxWord);
            if (hasMax && !hasMin)
            {
                if (rules.MaxDailyHours is null && rules.MinDailyHours is not null)
                {
                    rules.MaxDailyHours = rules.MinDailyHours;
                }

                rules.MinDailyHours = null;
            }
            else if (hasMin && !hasMax)
            {
                if (rules.MinDailyHours is null && rules.MaxDailyHours is not null)
                {
                    rules.MinDailyHours = rules.MaxDailyHours;
                }

                rules.MaxDailyHours = null;
            }
        }

        if (daysClauses.Length == 0)
        {
            rules.MinDays = null;
            rules.MaxDays = null;
            rules.DaysPriority = null;
        }
        else
        {
            var hasRange = daysClauses.Any(IsRangeClause);
            var hasMin = hasRange || daysClauses.Any(HasMinWord);
            var hasMax = hasRange || daysClauses.Any(HasMaxWord);
            if (hasMax && !hasMin)
            {
                if (rules.MaxDays is null && rules.MinDays is not null)
                {
                    rules.MaxDays = rules.MinDays;
                }

                rules.MinDays = null;
            }
            else if (hasMin && !hasMax)
            {
                if (rules.MinDays is null && rules.MaxDays is not null)
                {
                    rules.MinDays = rules.MaxDays;
                }

                rules.MaxDays = null;
            }
        }

        if (
            rules.MinRest is { } rest
            && AiScheduleParsing.TryParseRestUnit(rest.Unit, out var restUnit)
            && restUnit == MinRestUnit.Hours
            && rest.Value is double restHours
            && restHours > 0
            && Math.Abs(restHours % 24) < 0.001
            && restClauses.Any(clause =>
                Regex.IsMatch(clause, @"(?<![\p{L}])(?:дн\w*|день|дня|дней|days?)(?![\p{L}])", RegexOptions.IgnoreCase)
            )
        )
        {
            rest.Unit = "days";
            rest.Value = restHours / 24d;
        }
    }

    private static void GuardCommandEmployeeReferences(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        AiClarificationCollector clarifier
    )
    {
        if (instruction.Length == 0)
        {
            return;
        }

        var ambiguousGroups = AiEmployeeMentions.FindAndReportAmbiguousGroups(instruction, employees, clarifier.Add);

        var ambiguousIds = ambiguousGroups
            .SelectMany(group => group.Members)
            .Select(employee => employee.Id)
            .ToHashSet();

        bool ShouldRemove(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            var employee = AiScheduleParsing.ResolveEmployee(name, employees, out _);
            if (employee is null)
            {
                return false;
            }

            if (ambiguousIds.Contains(employee.Id))
            {
                return true;
            }

            return !AiTextIntent.MentionsEmployee(instruction, employee.LastName, employee.FirstName);
        }

        raw.AssignmentEdits?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.Preferences?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.Cycles?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.JointRules?.RemoveAll(item =>
            item is not null && (ShouldRemove(item.FirstEmployee) || ShouldRemove(item.SecondEmployee))
        );
        if (raw.Area?.Employees is not null)
        {
            raw.Area.Employees.RemoveAll(name => ShouldRemove(name));
        }
    }

    private static int? ResolveReferenceStaff(PlanningConfig reference, string? dayCode, bool minimum)
    {
        if (string.IsNullOrWhiteSpace(dayCode) || !AiScheduleParsing.TryParseDay(dayCode, out var day))
        {
            return null;
        }

        var demand = reference.Demand.Weekdays.FirstOrDefault(item => item.Day == day);
        if (demand is null || !demand.Demand.IsWorking)
        {
            return null;
        }

        return minimum ? demand.Demand.MinStaff : demand.Demand.MaxStaff;
    }

    private static bool IsReferenceMixed(PlanningConfig reference)
    {
        var working = reference
            .Demand.Weekdays.Where(item => item.Demand.IsWorking)
            .Select(item => item.Demand)
            .ToArray();
        return working.Length > 1 && working.Distinct().Count() > 1;
    }

    private static HashSet<DayOfWeek>? ParseExplicitTargetDays(string instruction)
    {
        var days = new HashSet<DayOfWeek>();
        if (Regex.IsMatch(instruction, @"(?:по\s+будням|будн\w*|\bweekdays?\b)", RegexOptions.IgnoreCase))
        {
            foreach (
                var day in new[]
                {
                    DayOfWeek.Monday,
                    DayOfWeek.Tuesday,
                    DayOfWeek.Wednesday,
                    DayOfWeek.Thursday,
                    DayOfWeek.Friday,
                }
            )
            {
                days.Add(day);
            }
        }

        if (Regex.IsMatch(instruction, @"(?:по\s+выходным|\bweekends?\b)", RegexOptions.IgnoreCase))
        {
            days.Add(DayOfWeek.Saturday);
            days.Add(DayOfWeek.Sunday);
        }

        var dayPatterns = new (DayOfWeek Day, string Pattern)[]
        {
            (DayOfWeek.Monday, @"(?<![\p{L}])(?:пн|понедельник\w*|monday)(?![\p{L}])"),
            (DayOfWeek.Tuesday, @"(?<![\p{L}])(?:вт|вторник\w*|tuesday)(?![\p{L}])"),
            (DayOfWeek.Wednesday, @"(?<![\p{L}])(?:ср|сред[ау]\w*|wednesday)(?![\p{L}])"),
            (DayOfWeek.Thursday, @"(?<![\p{L}])(?:чт|четверг\w*|thursday)(?![\p{L}])"),
            (DayOfWeek.Friday, @"(?<![\p{L}])(?:пт|пятниц\w*|friday)(?![\p{L}])"),
            (DayOfWeek.Saturday, @"(?<![\p{L}])(?:сб|суббот\w*|saturday)(?![\p{L}])"),
            (DayOfWeek.Sunday, @"(?<![\p{L}])(?:вс|воскресень\w*|sunday)(?![\p{L}])"),
        };
        foreach (var (day, pattern) in dayPatterns)
        {
            if (Regex.IsMatch(instruction, pattern, RegexOptions.IgnoreCase))
            {
                days.Add(day);
            }
        }

        if (
            Regex.IsMatch(
                instruction,
                @"(?:monday\s*(?:to|-|–|—)\s*friday|понедельник\w*\s*(?:по|-)\s*пятниц\w*)",
                RegexOptions.IgnoreCase
            )
        )
        {
            foreach (
                var day in new[]
                {
                    DayOfWeek.Monday,
                    DayOfWeek.Tuesday,
                    DayOfWeek.Wednesday,
                    DayOfWeek.Thursday,
                    DayOfWeek.Friday,
                }
            )
            {
                days.Add(day);
            }
        }

        return days.Count > 0 ? days : null;
    }

    private static string DayCode(DayOfWeek day) =>
        day switch
        {
            DayOfWeek.Monday => "mon",
            DayOfWeek.Tuesday => "tue",
            DayOfWeek.Wednesday => "wed",
            DayOfWeek.Thursday => "thu",
            DayOfWeek.Friday => "fri",
            DayOfWeek.Saturday => "sat",
            _ => "sun",
        };

    private static void ApplyCommandDemandGuards(
        AiRawCommand raw,
        string instruction,
        PlanningConfig reference,
        DateOnly periodStart,
        DateOnly periodEnd,
        int year,
        int month,
        AiClarificationCollector clarifier
    )
    {
        if (raw.Demand is not null && !HasCommandDemandIntent(instruction))
        {
            raw.Demand = null;
        }

        var exceptionSentences = AiInstructionText
            .SplitSentences(instruction)
            .Where(sentence => HasCommandExceptionIntent(sentence))
            .ToArray();
        var exceptionDates = exceptionSentences
            .SelectMany(sentence => ExtractCommandDates(sentence, year))
            .Distinct()
            .OrderBy(date => date)
            .ToList();
        if (HasCommandRemovalExceptionPattern(instruction))
        {
            var removalSentences = AiInstructionText
                .SplitSentences(instruction)
                .Where(sentence => HasCommandRemovalExceptionPattern(sentence))
                .ToArray();
            var removalDates = removalSentences
                .SelectMany(sentence => ExtractCommandDates(sentence, year))
                .Distinct()
                .OrderBy(date => date)
                .ToList();
            if (removalDates.Count > 0)
            {
                var removals = removalDates
                    .Select(date => new AiRawException
                    {
                        Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        Working = null,
                    })
                    .ToList();
                if (!HasExplicitWeekdaySelection(instruction))
                {
                    raw.Demand = new AiRawDemand { WorkingDays = [], Exceptions = removals };
                }
                else if (raw.Demand is not null)
                {
                    raw.Demand.Exceptions = removals;
                }
            }
        }
        else if (exceptionDates.Count > 0)
        {
            var outside = exceptionDates.Where(date => date < periodStart || date > periodEnd).ToArray();
            if (outside.Length > 0)
            {
                foreach (var date in outside)
                {
                    clarifier.Add(
                        "exception_outside_period",
                        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    );
                }

                raw.Demand = null;
            }
            else if (!HasExplicitWeekdaySelection(instruction) && raw.Demand is not null)
            {
                raw.Demand.WorkingDays = [];
                raw.Demand.Start = null;
                raw.Demand.End = null;
                raw.Demand.MinStaff = null;
                raw.Demand.MaxStaff = null;
                raw.Demand.WeekdayDemands = null;
            }
        }

        if (raw.Demand is null)
        {
            return;
        }

        var referenceExceptionDates = reference.Demand.Exceptions.Select(item => item.Date).ToHashSet();
        var instructionDates = ExtractCommandDates(instruction, year).ToHashSet();
        if (raw.Demand.Exceptions is { Count: > 0 })
        {
            raw.Demand.Exceptions.RemoveAll(item =>
                item is not null
                && AiScheduleParsing.TryParseDate(item.Date, out var exceptionDate)
                && !referenceExceptionDates.Contains(exceptionDate)
                && !instructionDates.Contains(exceptionDate)
            );
        }

        var perWeekday = TryBuildPerWeekdayDemandFromInstruction(instruction, raw.Demand.Exceptions);
        if (perWeekday is not null)
        {
            raw.Demand = perWeekday;
            return;
        }

        var exceptionOnly =
            raw.Demand.WeekdayDemands is not { Count: > 0 }
            && raw.Demand.WorkingDays is not { Count: > 0 }
            && raw.Demand.Exceptions is { Count: > 0 };
        if (exceptionOnly)
        {
            return;
        }

        var demandText = GetCommandDemandText(instruction);
        if (string.IsNullOrWhiteSpace(demandText))
        {
            demandText = instruction;
        }

        var hasAnyHeadcountStatement =
            AiInstructionText.HasHeadcountNoun(demandText)
            || Regex.IsMatch(
                demandText,
                @"(?:нужно|нужны|need|requires?)\s+\d|(?:минимум|максимум|мінімум|не\s+менее|не\s+более|не\s+меньше|не\s+больше|не\s+більше|at\s+least|at\s+most|minimum|maximum|min|max)\s*\d|(?:от|from)\s+\d+\s*(?:до|to)\s*\d+|\d+\s*(?:сотрудник|человек|employee|people|staff)",
                RegexOptions.IgnoreCase
            );
        var partialChangeCue = Regex.IsMatch(
            instruction,
            @"(?:измени|изменить|поменяй|сделай|change|update|adjust|в\s+(?:субботу|воскресенье|понедельник|вторник|среду|четверг|пятницу)|on\s+(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday))",
            RegexOptions.IgnoreCase
        );
        if (!hasAnyHeadcountStatement && !partialChangeCue)
        {
            raw.Demand = null;
            clarifier.Add("demand_missing", "staff");
            return;
        }

        if (
            raw.Demand.WeekdayDemands is not { Count: > 0 }
            && raw.Demand.WorkingDays is { Count: > 0 }
            && !Regex.IsMatch(
                demandText,
                @"(?:минимум|максимум|мінімум|не\s+менее|не\s+более|не\s+меньше|не\s+больше|не\s+більше|at\s+least|at\s+most|no\s+less\s+than|no\s+more\s+than|not\s+less\s+than|not\s+more\s+than|minimum|maximum|min|max|от\s+\d+\s+до|from\s+\d+\s+to)",
                RegexOptions.IgnoreCase
            )
            && TryExtractSingleHeadcount(demandText, out var singleCount)
        )
        {
            raw.Demand.MinStaff = singleCount;
            raw.Demand.MaxStaff = singleCount;
        }

        if (raw.Demand.WeekdayDemands is not { Count: > 0 } && raw.Demand.WorkingDays is { Count: > 0 })
        {
            var hasMin = Regex.IsMatch(
                demandText,
                @"(?:минимум|мінімум|не\s+менее|не\s+меньше|не\s+менш|at\s+least|no\s+less\s+than|not\s+less\s+than|\bminimum\b|\bmin\b|от\s+\d)",
                RegexOptions.IgnoreCase
            );
            var hasMax = Regex.IsMatch(
                demandText,
                @"(?:максимум|не\s+более|не\s+больше|не\s+більше|не\s+більш|at\s+most|no\s+more\s+than|not\s+more\s+than|\bmaximum\b|\bmax\b|до\s+\d)",
                RegexOptions.IgnoreCase
            );
            if (hasMax && !hasMin)
            {
                var referenceValue = ResolveReferenceStaff(reference, raw.Demand.WorkingDays[0], minimum: true);
                if (referenceValue is int minStaff)
                {
                    raw.Demand.MinStaff = minStaff;
                }
            }
            else if (hasMin && !hasMax)
            {
                var referenceValue = ResolveReferenceStaff(reference, raw.Demand.WorkingDays[0], minimum: false);
                if (referenceValue is int maxStaff)
                {
                    raw.Demand.MaxStaff = maxStaff;
                }
            }
        }

        if (
            IsReferenceMixed(reference)
            && raw.Demand.WeekdayDemands is not { Count: > 0 }
            && raw.Demand.WorkingDays is { Count: > 0 } rawWorkingDays
        )
        {
            var targetDays = ParseExplicitTargetDays(instruction);
            var listedDays = rawWorkingDays
                .Select(dayText => AiScheduleParsing.TryParseDay(dayText, out var day) ? (DayOfWeek?)day : null)
                .Where(day => day is not null)
                .Select(day => day!.Value)
                .ToHashSet();
            var effectiveTargetDays = targetDays is { Count: > 0 } ? targetDays : listedDays;
            var targetAlreadyWorking = effectiveTargetDays.All(day =>
                reference.Demand.Weekdays.Any(item => item.Day == day && item.Demand.IsWorking)
            );
            var singleSpecificDay = effectiveTargetDays.Count == 1;
            var lacksTime = !AiTextIntent.HasTimeRangeExpression(instruction);
            var fullReplacementCue = Regex.IsMatch(
                instruction,
                @"(?:теперь|работаем|будем\s+работать|переходим|\bonly\b|\bтолько\b)",
                RegexOptions.IgnoreCase
            );
            var partial =
                targetAlreadyWorking && !fullReplacementCue && (partialChangeCue || singleSpecificDay || lacksTime);
            if (partial)
            {
                var applyTimes = AiTextIntent.HasTimeRangeExpression(instruction);
                var applyStaff = hasAnyHeadcountStatement;
                var startText = raw.Demand.Start;
                var endText = raw.Demand.End;
                var rawMin = raw.Demand.MinStaff;
                var rawMax = raw.Demand.MaxStaff;
                var demands = new List<AiRawWeekdayDemand>();
                foreach (var weekday in reference.Demand.Weekdays)
                {
                    if (!weekday.Demand.IsWorking)
                    {
                        continue;
                    }

                    if (!effectiveTargetDays.Contains(weekday.Day))
                    {
                        demands.Add(
                            new AiRawWeekdayDemand
                            {
                                Day = DayCode(weekday.Day),
                                Start = FormatMinute(weekday.Demand.StartMinute),
                                End = FormatMinute(weekday.Demand.EndMinute),
                                MinStaff = weekday.Demand.MinStaff,
                                MaxStaff = weekday.Demand.MaxStaff,
                            }
                        );
                        continue;
                    }

                    demands.Add(
                        new AiRawWeekdayDemand
                        {
                            Day = DayCode(weekday.Day),
                            Start =
                                applyTimes && !string.IsNullOrWhiteSpace(startText)
                                    ? startText
                                    : FormatMinute(weekday.Demand.StartMinute),
                            End =
                                applyTimes && !string.IsNullOrWhiteSpace(endText)
                                    ? endText
                                    : FormatMinute(weekday.Demand.EndMinute),
                            MinStaff = applyStaff && rawMin is int min ? min : weekday.Demand.MinStaff,
                            MaxStaff = applyStaff && rawMax is int max ? max : weekday.Demand.MaxStaff,
                        }
                    );
                }

                raw.Demand = new AiRawDemand
                {
                    WorkingDays = [],
                    WeekdayDemands = demands,
                    Exceptions = raw.Demand.Exceptions,
                };
            }
        }
    }

    private static string FormatMinute(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private static bool TryExtractSingleHeadcount(string instruction, out int count)
    {
        count = 0;
        var match = Regex.Match(
            instruction,
            @"(?:нужно|нужны|need|requires?|with)\s+(\d{1,3})|(\d{1,3})\s*(?:сотрудник|человек|employee|people|staff)",
            RegexOptions.IgnoreCase
        );
        if (!match.Success)
        {
            return false;
        }

        var text = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }

    private static AiRawDemand? TryBuildPerWeekdayDemandFromInstruction(
        string instruction,
        List<AiRawException>? existingExceptions
    )
    {
        var groups = new List<AiRawWeekdayDemand>();
        var clauses = new List<string>();
        foreach (var sentence in AiInstructionText.SplitSentences(instruction))
        {
            var parts = Regex
                .Split(
                    sentence,
                    @",\s*(?=(?:по\s+будням|по\s+выходным|в\s+(?:субботу|воскресенье|понедельник|вторник|среду|четверг|пятницу)|(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b))",
                    RegexOptions.IgnoreCase
                )
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part.Trim());
            clauses.AddRange(parts);
        }

        var dayRegex = new Regex(
            @"(?<![\p{L}])(пн|вт|ср|чт|пт|сб|вс|понедельник\w*|вторник\w*|сред[ау]\w*|четверг\w*|пятниц\w*|суббот\w*|воскресень\w*|monday|tuesday|wednesday|thursday|friday|saturday|sunday)(?![\p{L}])",
            RegexOptions.IgnoreCase
        );
        var timeRangeRegex = new Regex(
            @"(?<!\d)(\d{1,2})(?::(\d{2}))?\s*(?:-|–|—|до|to)\s*(\d{1,2})(?::(\d{2}))?(?!\d)",
            RegexOptions.IgnoreCase
        );
        foreach (var clause in clauses)
        {
            var days = new HashSet<DayOfWeek>();
            if (Regex.IsMatch(clause, @"(?:по\s+будням|будн\w*|\bweekdays?\b)", RegexOptions.IgnoreCase))
            {
                foreach (
                    var day in new[]
                    {
                        DayOfWeek.Monday,
                        DayOfWeek.Tuesday,
                        DayOfWeek.Wednesday,
                        DayOfWeek.Thursday,
                        DayOfWeek.Friday,
                    }
                )
                {
                    days.Add(day);
                }
            }

            if (
                Regex.IsMatch(
                    clause,
                    @"(?:monday|понедельник\w*|понеділ\w*)\s*(?:to|-|–|—|по|до)\s*(?:friday|пятниц\w*|п['’]ятниц\w*)",
                    RegexOptions.IgnoreCase
                )
            )
            {
                foreach (
                    var day in new[]
                    {
                        DayOfWeek.Monday,
                        DayOfWeek.Tuesday,
                        DayOfWeek.Wednesday,
                        DayOfWeek.Thursday,
                        DayOfWeek.Friday,
                    }
                )
                {
                    days.Add(day);
                }
            }

            if (Regex.IsMatch(clause, @"(?:по\s+выходным|\bweekends?\b)", RegexOptions.IgnoreCase))
            {
                days.Add(DayOfWeek.Saturday);
                days.Add(DayOfWeek.Sunday);
            }

            foreach (Match dayMatch in dayRegex.Matches(clause))
            {
                var token = dayMatch.Value.ToLowerInvariant();
                if (token.StartsWith("пн") || token.StartsWith("понед") || token.StartsWith("monday"))
                {
                    days.Add(DayOfWeek.Monday);
                }
                else if (token.StartsWith("вт") || token.StartsWith("вівтор") || token.StartsWith("tuesday"))
                {
                    days.Add(DayOfWeek.Tuesday);
                }
                else if (token.StartsWith("ср") || token.StartsWith("сред") || token.StartsWith("wednesday"))
                {
                    days.Add(DayOfWeek.Wednesday);
                }
                else if (token.StartsWith("чт") || token.StartsWith("четвер") || token.StartsWith("thursday"))
                {
                    days.Add(DayOfWeek.Thursday);
                }
                else if (token.StartsWith("пт") || token.StartsWith("пятниц") || token.StartsWith("friday"))
                {
                    days.Add(DayOfWeek.Friday);
                }
                else if (token.StartsWith("сб") || token.StartsWith("суббот") || token.StartsWith("saturday"))
                {
                    days.Add(DayOfWeek.Saturday);
                }
                else if (token.StartsWith("вс") || token.StartsWith("воскрес") || token.StartsWith("sunday"))
                {
                    days.Add(DayOfWeek.Sunday);
                }
            }

            if (days.Count == 0)
            {
                continue;
            }

            var timeMatch = timeRangeRegex.Match(clause);
            if (!timeMatch.Success)
            {
                continue;
            }

            var startHour = int.Parse(timeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var startMinute = timeMatch.Groups[2].Success
                ? int.Parse(timeMatch.Groups[2].Value, CultureInfo.InvariantCulture)
                : 0;
            var endHour = int.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            var endMinute = timeMatch.Groups[4].Success
                ? int.Parse(timeMatch.Groups[4].Value, CultureInfo.InvariantCulture)
                : 0;
            if (
                startHour is < 0 or > 23
                || endHour is < 0 or > 24
                || startMinute is < 0 or > 59
                || endMinute is < 0 or > 59
                || startMinute % 30 != 0
                || endMinute % 30 != 0
            )
            {
                continue;
            }

            var startText = $"{startHour:00}:{startMinute:00}";
            var endText = $"{endHour:00}:{endMinute:00}";
            if (string.CompareOrdinal(startText, endText) >= 0)
            {
                continue;
            }

            int minStaff;
            int maxStaff;
            var rangeMatch = Regex.Match(
                clause,
                @"(?:минимум|мінімум|minimum)\s+(\d{1,3})\s*(?:и|and|,)?\s*(?:максимум|максимум|maximum)\s+(\d{1,3})",
                RegexOptions.IgnoreCase
            );
            if (!rangeMatch.Success)
            {
                rangeMatch = Regex.Match(
                    clause,
                    @"(?:от|from)\s+(\d{1,3})\s*(?:до|to)\s*(\d{1,3})\s*(?:сотрудник|человек|employee|people|staff)",
                    RegexOptions.IgnoreCase
                );
            }

            if (rangeMatch.Success)
            {
                minStaff = int.Parse(rangeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                maxStaff = int.Parse(rangeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            else if (TryExtractSingleHeadcount(clause, out var count))
            {
                minStaff = count;
                maxStaff = count;
            }
            else
            {
                continue;
            }

            if (minStaff < 0 || maxStaff < 1 || maxStaff < minStaff || maxStaff > 1000)
            {
                continue;
            }

            foreach (var day in days)
            {
                groups.RemoveAll(item => item.Day == DayCode(day));
                groups.Add(
                    new AiRawWeekdayDemand
                    {
                        Day = DayCode(day),
                        Start = startText,
                        End = endText,
                        MinStaff = minStaff,
                        MaxStaff = maxStaff,
                    }
                );
            }
        }

        var distinctVariants = groups
            .Select(group => $"{group.Start}|{group.End}|{group.MinStaff}|{group.MaxStaff}")
            .Distinct(StringComparer.Ordinal)
            .Count();
        return groups.Count >= 2 && distinctVariants >= 2
            ? new AiRawDemand
            {
                WorkingDays = [],
                Start = null,
                End = null,
                MinStaff = null,
                MaxStaff = null,
                Exceptions = existingExceptions ?? [],
                WeekdayDemands = groups,
            }
            : null;
    }

    private static void ApplyCommandCycleAndNightGuards(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        AiClarificationCollector clarifier
    )
    {
        if (raw.Cycles is { Count: > 0 })
        {
            var invalidCycleRange = false;
            foreach (
                Match cycleRange in Regex.Matches(
                    instruction,
                    @"(?<![\d/])(\d{1,3})\s*(?:через|/)\s*(\d{1,3})(?![\d/])",
                    RegexOptions.IgnoreCase
                )
            )
            {
                if (
                    !int.TryParse(
                        cycleRange.Groups[1].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var work
                    )
                    || !int.TryParse(
                        cycleRange.Groups[2].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var off
                    )
                    || work is < 1 or > 14
                    || off is < 1 or > 14
                )
                {
                    invalidCycleRange = true;
                    break;
                }
            }

            if (invalidCycleRange)
            {
                raw.Cycles = null;
                clarifier.Add("invalid_cycle", "days");
            }
            else
            {
                var sentences = AiInstructionText.SplitSentences(instruction);
                foreach (var cycle in raw.Cycles)
                {
                    if (cycle is null || string.IsNullOrWhiteSpace(cycle.Employee))
                    {
                        continue;
                    }

                    var employee = AiScheduleParsing.ResolveEmployee(cycle.Employee, employees, out _);
                    if (employee is null)
                    {
                        continue;
                    }

                    var sentence = sentences.FirstOrDefault(part =>
                        AiTextIntent.MentionsFullEmployeeName(part, employee.LastName, employee.FirstName)
                    )
                        ?? sentences.FirstOrDefault(part =>
                            AiTextIntent.MentionsEmployee(part, employee.LastName, employee.FirstName)
                        );
                    if (
                        sentence is not null
                        && !AiTextIntent.HasDateExpression(sentence)
                        && !Regex.IsMatch(sentence, @"(?:начиная|починаючи|starting)", RegexOptions.IgnoreCase)
                    )
                    {
                        cycle.AnchorDate = periodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
            }
        }

        if (raw.NightWindow is not null && AiInstructionText.HasIncompleteNightWindowMention(instruction))
        {
            raw.NightWindow = null;
            clarifier.Add("invalid_night_window");
        }
    }

    private static void ApplyCommandPositionFallback(
        AiRawCommand raw,
        string instruction,
        IReadOnlyList<Employee> employees
    )
    {
        var knownPositions = employees.Select(employee => employee.Position).Distinct(StringComparer.Ordinal).ToArray();
        var existing = raw.Positions?.ToList() ?? [];
        foreach (
            Match match in Regex.Matches(
                instruction,
                @"(?:минимум|мінімум|minimum|at\s+least)\s+(\d{1,4})\s+([\p{L}]+)",
                RegexOptions.IgnoreCase
            )
        )
        {
            if (
                !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minimum)
                || minimum is < 0 or > 1000
            )
            {
                continue;
            }

            var role = match.Groups[2].Value.ToLowerInvariant();
            var canonical = knownPositions.FirstOrDefault(position => RoleMatches(position, role));
            if (
                canonical is null
                || existing.Any(item => string.Equals(item?.Position, canonical, StringComparison.Ordinal))
            )
            {
                continue;
            }

            existing.Add(new AiRawPosition { Position = canonical, Minimum = minimum });
        }

        if (existing.Count > 0)
        {
            raw.Positions = existing;
        }
    }

    private static bool RoleMatches(string position, string roleWord)
    {
        var normalizedPosition = AiScheduleParsing.NormalizeText(position);
        var normalizedRole = AiScheduleParsing.NormalizeText(roleWord);
        if (
            normalizedPosition == normalizedRole
            || normalizedPosition.StartsWith(normalizedRole, StringComparison.Ordinal)
            || (
                normalizedPosition.Length >= 4
                && normalizedRole.StartsWith(normalizedPosition[..^1], StringComparison.Ordinal)
            )
        )
        {
            return true;
        }

        return (normalizedRole, normalizedPosition) switch
        {
            ("manager", _) => normalizedPosition.Contains("менеджер", StringComparison.Ordinal),
            ("barista", _) => normalizedPosition.Contains("бариста", StringComparison.Ordinal),
            ("cook", _) or ("chef", _) => normalizedPosition.Contains("повар", StringComparison.Ordinal),
            _ => false,
        };
    }

    internal static void SanitizeRawByInstruction(AiRawCommand raw, string instruction)
    {
        if (!AiTextIntent.HasPriorityWord(instruction))
        {
            if (raw.Rules is not null)
            {
                raw.Rules.MaxConsecutivePriority = null;
                raw.Rules.HoursPriority = null;
                raw.Rules.DailyHoursPriority = null;
                raw.Rules.DaysPriority = null;
                if (raw.Rules.MinRest is not null)
                {
                    raw.Rules.MinRest.Priority = null;
                }
            }

            if (raw.Preferences is not null)
            {
                foreach (var preference in raw.Preferences)
                {
                    if (preference is not null)
                    {
                        preference.Priority = null;
                    }
                }
            }

            if (raw.JointRules is not null)
            {
                foreach (var jointRule in raw.JointRules)
                {
                    if (jointRule is not null)
                    {
                        jointRule.Priority = null;
                    }
                }
            }
        }

        if (raw.JointRules is not null)
        {
            var sentences = Regex.Split(instruction, @"[\n\r;]|(?<!\d)\.|\.(?!\d)");
            foreach (var jointRule in raw.JointRules)
            {
                if (jointRule is null)
                {
                    continue;
                }

                var pairMandatory =
                    !string.IsNullOrWhiteSpace(jointRule.FirstEmployee)
                    && !string.IsNullOrWhiteSpace(jointRule.SecondEmployee)
                    && sentences.Any(sentence =>
                        AiTextIntent.HasMandatoryWord(sentence)
                        && sentence.Contains(jointRule.FirstEmployee, StringComparison.OrdinalIgnoreCase)
                        && sentence.Contains(jointRule.SecondEmployee, StringComparison.OrdinalIgnoreCase)
                    );
                if (pairMandatory)
                {
                    if (string.IsNullOrWhiteSpace(jointRule.Priority))
                    {
                        jointRule.Priority = "mandatory";
                    }
                }
                else if (string.Equals(jointRule.Priority, "mandatory", StringComparison.OrdinalIgnoreCase))
                {
                    jointRule.Priority = null;
                }
            }
        }

        if (raw.Rules is not null && AiTextIntent.HasMandatoryWord(instruction))
        {
            if (raw.Rules.MaxConsecutiveDays is not null && string.IsNullOrWhiteSpace(raw.Rules.MaxConsecutivePriority))
            {
                raw.Rules.MaxConsecutivePriority = "mandatory";
            }

            if (
                (raw.Rules.MinHours is not null || raw.Rules.MaxHours is not null)
                && string.IsNullOrWhiteSpace(raw.Rules.HoursPriority)
            )
            {
                raw.Rules.HoursPriority = "mandatory";
            }

            if (
                (raw.Rules.MinDailyHours is not null || raw.Rules.MaxDailyHours is not null)
                && string.IsNullOrWhiteSpace(raw.Rules.DailyHoursPriority)
            )
            {
                raw.Rules.DailyHoursPriority = "mandatory";
            }

            if (
                (raw.Rules.MinDays is not null || raw.Rules.MaxDays is not null)
                && string.IsNullOrWhiteSpace(raw.Rules.DaysPriority)
            )
            {
                raw.Rules.DaysPriority = "mandatory";
            }

            if (raw.Rules.MinRest is not null && string.IsNullOrWhiteSpace(raw.Rules.MinRest.Priority))
            {
                raw.Rules.MinRest.Priority = "mandatory";
            }
        }

        if (raw.Positions is { Count: > 0 } && raw.Demand is not null && !AiTextIntent.HasDemandIntent(instruction))
        {
            raw.Demand = null;
        }

        NormalizeRulesFromInstruction(raw, instruction);

        if (raw.Demand?.WorkingDays is { Count: > 0 } workingDays)
        {
            var mentionsSaturday = Regex.IsMatch(instruction, @"суббот|\bsaturdays?\b", RegexOptions.IgnoreCase);
            var mentionsSundayOrWeekend = Regex.IsMatch(
                instruction,
                @"воскрес|неділ|\bsundays?\b|weekend|выходн|вихідн",
                RegexOptions.IgnoreCase
            );
            if (mentionsSaturday && !mentionsSundayOrWeekend)
            {
                workingDays.RemoveAll(day => string.Equals(day?.Trim(), "sun", StringComparison.OrdinalIgnoreCase));
            }
        }

        var forceUnsupported =
            AiTextIntent.HasFixedShiftWord(instruction)
            || AiTextIntent.HasAvailabilityPattern(instruction)
            || AiTextIntent.HasAddEmployeePattern(instruction)
            || AiTextIntent.HasHourlyDemandPattern(instruction);
        if (forceUnsupported || raw.Unsupported is { Count: > 0 })
        {
            raw.Unsupported ??= [];
            if (raw.Unsupported.Count == 0)
            {
                raw.Unsupported.Add(instruction);
            }

            if (AiTextIntent.HasFixedShiftWord(instruction) && raw.Preferences is not null)
            {
                raw.Preferences.RemoveAll(preference =>
                    preference is not null && AiScheduleParsing.NormalizeText(preference.Type) == "latest_start"
                );
            }
        }
    }

    private static void NormalizeRulesFromInstruction(AiRawCommand raw, string instruction)
    {
        if (
            Regex.IsMatch(
                instruction,
                @"(?:от|from)\s+(\d+(?:[.,]\d+)?)\s+(?:до|to)\s+(\d+(?:[.,]\d+)?)",
                RegexOptions.IgnoreCase
            )
        )
        {
            foreach (var clause in Regex.Split(instruction, @"[,\n\r;]|(?<!\d)\.|\.(?!\d)|(?:\s+(?:и|and)\s+)"))
            {
                var match = Regex.Match(
                    clause,
                    @"(?:от|from)\s+(\d+(?:[.,]\d+)?)\s+(?:до|to)\s+(\d+(?:[.,]\d+)?)",
                    RegexOptions.IgnoreCase
                );
                if (!match.Success)
                {
                    continue;
                }

                var min = double.Parse(match.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                var max = double.Parse(match.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                if (Regex.IsMatch(clause, @"час|годин|hours?", RegexOptions.IgnoreCase))
                {
                    if (Regex.IsMatch(clause, @"месяц|місяць|month", RegexOptions.IgnoreCase))
                    {
                        raw.Rules ??= new AiRawRules();
                        raw.Rules.MinHours ??= min;
                        raw.Rules.MaxHours ??= max;
                    }
                    else if (
                        Regex.IsMatch(
                            clause,
                            @"сутки|в\s+день|смен|день\s+дн|per\s+day|per\s+shift|shift",
                            RegexOptions.IgnoreCase
                        )
                    )
                    {
                        raw.Rules ??= new AiRawRules();
                        raw.Rules.MinDailyHours ??= min;
                        raw.Rules.MaxDailyHours ??= max;
                    }
                }
                else if (
                    Regex.IsMatch(
                        clause,
                        @"(?:рабоч|робоч)\w*\s+дн|working\s+days?|дней|дня|днів",
                        RegexOptions.IgnoreCase
                    )
                )
                {
                    raw.Rules ??= new AiRawRules();
                    raw.Rules.MinDays ??= (int)Math.Round(min);
                    raw.Rules.MaxDays ??= (int)Math.Round(max);
                }
            }
        }

        var consecutiveMatch = Regex.Match(
            instruction,
            @"(?:(\d+)\s*(?:рабочих\s+|робочих\s+)?(?:дн\w*\s+подряд|днів\s+підряд|days?\s+(?:in\s+a\s+row|consecutive)))|(?:подряд|підряд|consecutive|in\s+a\s+row)\D{0,10}(\d+)",
            RegexOptions.IgnoreCase
        );
        if (consecutiveMatch.Success)
        {
            var valueText = consecutiveMatch.Groups[1].Success
                ? consecutiveMatch.Groups[1].Value
                : consecutiveMatch.Groups[2].Value;
            if (int.TryParse(valueText, CultureInfo.InvariantCulture, out var consecutiveDays))
            {
                raw.Rules ??= new AiRawRules();
                raw.Rules.MaxConsecutiveDays = consecutiveDays;
            }
        }

        var disableRegex =
            @"(?:не\s+учитыва|не\s+учитыв|отключ|без\s+уч[её]та|не\s+минимиз|not\s+consider|disable|turn\s+off|ignore)";
        var sentences = Regex.Split(instruction, @"[\n\r;]|(?<!\d)\.|\.(?!\d)");
        bool Disables(string keywords) =>
            sentences.Any(sentence =>
                Regex.IsMatch(sentence, disableRegex, RegexOptions.IgnoreCase)
                && Regex.IsMatch(sentence, keywords, RegexOptions.IgnoreCase)
            );
        var disableLoad = Disables(@"нагрузк|загрузк|workload|load\s+fairness|hours?\s+fairness");
        var disableNight = Disables(@"ночн|нічн|night");
        var disableWeekend = Disables(@"выходн|вихідн|weekend");
        var disableMinimize = sentences.Any(sentence =>
            Regex.IsMatch(
                sentence,
                @"(?:не\s+(?:учитыва\w*\s+)?минимиз|не\s+минимизир|отключ\w*\s+минимиз|без\s+минимиз|not\s+minimi[sz]e|without\s+minimi[sz]|disable\s+minimi[sz]|turn\s+off\s+minimi[sz])",
                RegexOptions.IgnoreCase
            )
        );
        if (disableLoad || disableNight || disableWeekend || disableMinimize || raw.Rules is not null)
        {
            if (raw.Rules is not null || disableLoad || disableNight || disableWeekend || disableMinimize)
            {
                raw.Rules ??= new AiRawRules();
                raw.Rules.DistributeLoad = disableLoad
                    ? false
                    : (raw.Rules.DistributeLoad == false ? null : raw.Rules.DistributeLoad);
                raw.Rules.DistributeNight = disableNight
                    ? false
                    : (raw.Rules.DistributeNight == false ? null : raw.Rules.DistributeNight);
                raw.Rules.DistributeWeekend = disableWeekend
                    ? false
                    : (raw.Rules.DistributeWeekend == false ? null : raw.Rules.DistributeWeekend);
                raw.Rules.MinimizeHours = disableMinimize
                    ? false
                    : (raw.Rules.MinimizeHours == false ? null : raw.Rules.MinimizeHours);
            }
        }
    }
}
