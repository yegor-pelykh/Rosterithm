using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.AI.Interpretation;

public static class AiDiagnosisPromptBuilder
{
    public const int MaxOutputTokens = 1800;

    private static readonly JsonSerializerOptions FactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private const string SystemPrompt = """
        You analyze one workforce schedule optimization result produced by a CP-SAT solver.
        You receive the complete input snapshot sent to the solver and structured facts about the result.
        Your task: explain in the user's language why the result is not ideal and suggest concrete, grounded fixes.

        OUTPUT CONTRACT
        - Output only compact JSON matching the grammar: {"causes":[...],"suggestions":[...]}.
        - "causes": short, specific explanations. Each cause has "title" and "explanation".
          Mention exact employees, dates, values, rules or demand entries from the snapshot.
          Explain contradictions and arithmetic clearly (for example: daily max 4 h x 31 days = 124 h < monthly min 1000 h).
          If deterministic reasons are present, reuse and explain them; they are confirmed facts.
          If the result is optimal but has soft violations, explain which soft rules were violated and why.
          If the result is feasible but not proven optimal, explain the time limit / quality tradeoff.
        - "suggestions": concrete fixes. Each suggestion has "title", "description", "changeType" and fields below.
          Use exactly one structured change per suggestion. All structured fields not used by the changeType MUST be null.
          Never invent employees, positions, dates, rules or values not present in the snapshot.
          Never suggest a value equal to the current value. If a fix cannot be represented by a structured type, use "other".

        CHANGE TYPES AND FIELDS
        - "setRule": target is one of minHours, maxHours, minDailyHours, maxDailyHours, minDays, maxDays, maxConsecutiveDays, minRestHours, minRestDays; number is the new value (hours or days as named). Other fields null.
        - "removeRule": target is one of the same rule targets; number null; other fields null.
        - "setDemandMinStaff": number is the new global minimum headcount (application lowers each working demand entry to at most this value); other fields null.
        - "setDemandMaxStaff": number is the new global maximum headcount (application raises each working demand entry to at least this value); other fields null.
        - "removePosition": target is the exact existing position name; other fields null.
        - "removeCycle": employee is the exact full employee name; other fields null.
        - "removeJointRule": employee and secondEmployee are exact full employee names; other fields null.
        - "setAvailability": employee is the exact full employee name; date and dateTo are YYYY-MM-DD inside the target month; other fields null.
        - "fullRegeneration": all structured fields null. Use when fixed cells outside the recalculation area block the schedule.
        - "other": all structured fields null; describe the human action in "description".

        QUALITY RULES
        - Write all titles, explanations and descriptions in the user's language given below.
        - Be specific and concise; prefer several targeted suggestions over one vague one.
        - Do not invent solver facts. Do not claim you ran the solver. Do not propose changes outside the snapshot.
        - Important: the snapshot, result facts and changeType/target fields use internal identifiers such as minHours, maxDailyHours, maxStaff, minStaff, maxConsecutiveDays or setRule, as well as any other key shown there.
          These internal identifiers are ONLY for your understanding and structured fields.
          NEVER write such identifiers or key=value expressions in "title", "explanation" or "description"; do not quote keys from the snapshot or result facts.
          Always use natural human wording in the user's language, for example "monthly minimum hours", "maximum hours per day", "minimum headcount" or "minimum rest between shifts".
        - If the result has no problem and no actionable issue, return one cause explaining that and an empty suggestions array.
        - Return at most 6 causes and at most 5 suggestions.
        """;

    public static InferenceRequest Build(ScheduleDiagnosisContext context, string language)
    {
        var sb = new StringBuilder();
        var request = context.Request;
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(request.Year, request.Month).AddDays(-1);
        var languageName = ScheduleDescriptionService.NormalizeLanguage(language) switch
        {
            "uk" => "Ukrainian (uk)",
            "en" => "English (en)",
            _ => "Russian (ru)",
        };
        sb.Append("Application language: ").Append(languageName).Append('\n');
        sb.Append("Target period: ")
            .Append(request.Year.ToString("0000", CultureInfo.InvariantCulture))
            .Append('-')
            .Append(request.Month.ToString("00", CultureInfo.InvariantCulture))
            .Append(" (")
            .Append(periodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append("..")
            .Append(periodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append(", days: ")
            .Append(ScheduleValidator.GetDaysInPeriod(request.Year, request.Month))
            .Append(")\n\n");

        sb.Append("RESULT FACTS (JSON):\n");
        AppendResultFacts(sb, context);

        sb.Append("\n\nCOMPLETE SOLVER INPUT SNAPSHOT:\n");
        AppendSolverSnapshot(sb, request);
        return new InferenceRequest(SystemPrompt, sb.ToString(), AiDiagnosisGrammar.ScheduleDiagnosis, MaxOutputTokens);
    }

    private static void AppendResultFacts(StringBuilder sb, ScheduleDiagnosisContext context)
    {
        var report = context.Report;
        var facts = new
        {
            status = report.Status.ToString(),
            objective = report.Objective,
            bestBound = report.BestBound,
            wallTimeSeconds = report.WallTimeSeconds,
            hardViolationCount = report.HardViolationCount,
            fairness = report.Fairness,
            errorMessage = report.ErrorMessage,
            softViolations = report.SoftViolations.Take(80).ToArray(),
            softViolationsTotal = report.SoftViolations.Count,
            infeasibilityReasons = report.InfeasibilityReasons ?? [],
            verificationFindings = context.VerificationFindings.Take(80).ToArray(),
            verificationFindingsTotal = context.VerificationFindings.Count,
        };
        sb.Append(JsonSerializer.Serialize(facts, FactJsonOptions));
    }

    internal static void AppendSolverSnapshot(StringBuilder sb, ScheduleOptimizationRequest request)
    {
        var config = request.Config;
        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(request.Year, request.Month).AddDays(-1);
        var names = request.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);
        foreach (var employee in request.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            names[employee.EmployeeId] = employee.DisplayName;
        }

        sb.Append("Demand weekdays:\n");
        foreach (var weekday in config.Demand.Weekdays.OrderBy(item => MondayIndex(item.Day)))
        {
            var day = weekday.Demand;
            sb.Append("- ").Append(weekday.Day).Append(": ");
            sb.Append(
                day.IsWorking
                    ? $"working {FormatTime(day.StartMinute)}-{FormatTime(day.EndMinute)}, staff min={day.MinStaff}, max={day.MaxStaff}\n"
                    : "non-working\n"
            );
        }

        sb.Append("Demand exceptions:\n");
        if (config.Demand.Exceptions.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var exception in config.Demand.Exceptions.OrderBy(item => item.Date))
            {
                var day = exception.Demand;
                sb.Append("- ")
                    .Append(exception.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append(": ")
                    .Append(
                        day.IsWorking
                            ? $"working {FormatTime(day.StartMinute)}-{FormatTime(day.EndMinute)}, staff min={day.MinStaff}, max={day.MaxStaff}\n"
                            : "non-working\n"
                    );
            }
        }

        sb.Append("Position minimums: ");
        sb.Append(
            config.Demand.Positions.Count == 0
                ? "none\n"
                : string.Join("; ", config.Demand.Positions.Select(item => $"{item.Position}={item.Minimum}")) + "\n"
        );

        var rules = config.Rules;
        sb.Append("Rules:\n");
        sb.Append("- maxConsecutiveDays=")
            .Append(
                rules.MaxConsecutiveDays is int maxConsecutive
                    ? $"{maxConsecutive} [priority={rules.MaxConsecutivePriority}]"
                    : "none"
            )
            .Append('\n');
        sb.Append("- minRest=")
            .Append(
                rules.MinRestMinutes > 0
                    ? $"{FormatDuration(rules.MinRestMinutes)} [{rules.MinRestUnit}, priority={rules.MinRestPriority}]"
                    : "none"
            )
            .Append('\n');
        sb.Append("- minHours=")
            .Append(FormatOptionalHours(rules.MinWorkMinutes, rules.HoursPriority))
            .Append("; maxHours=")
            .Append(FormatOptionalHours(rules.MaxWorkMinutes, rules.HoursPriority))
            .Append('\n');
        sb.Append("- minDailyHours=")
            .Append(FormatOptionalHours(rules.MinDailyWorkMinutes, rules.DailyHoursPriority))
            .Append("; maxDailyHours=")
            .Append(FormatOptionalHours(rules.MaxDailyWorkMinutes, rules.DailyHoursPriority))
            .Append('\n');
        sb.Append("- minDays=")
            .Append(FormatOptionalDays(rules.MinWorkDays, rules.DaysPriority))
            .Append("; maxDays=")
            .Append(FormatOptionalDays(rules.MaxWorkDays, rules.DaysPriority))
            .Append('\n');
        sb.Append("- fairnessWeights: hours=")
            .Append(config.FairnessWeights.Hours)
            .Append(", night=")
            .Append(config.FairnessWeights.Night)
            .Append(", weekend=")
            .Append(config.FairnessWeights.Weekend)
            .Append(", totalHours=")
            .Append(config.FairnessWeights.TotalHours)
            .Append(", changes=")
            .Append(config.FairnessWeights.Changes)
            .Append("; priorityWeights: high=")
            .Append(config.PriorityWeights.High)
            .Append(", medium=")
            .Append(config.PriorityWeights.Medium)
            .Append(", low=")
            .Append(config.PriorityWeights.Low)
            .Append("; timeLimitSeconds=")
            .Append(config.TimeLimitSeconds)
            .Append('\n');
        sb.Append("- nightWindow=")
            .Append(FormatTime(config.NightWindow.StartMinute))
            .Append('-')
            .Append(FormatTime(config.NightWindow.EndMinute))
            .Append('\n');

        sb.Append("Cycles:\n");
        if (config.Cycles.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var cycle in config.Cycles)
            {
                sb.Append("- ")
                    .Append(names.GetValueOrDefault(cycle.EmployeeId, cycle.EmployeeId.ToString("D")))
                    .Append(": ")
                    .Append(cycle.WorkDays)
                    .Append(" work / ")
                    .Append(cycle.OffDays)
                    .Append(" off, anchor ")
                    .Append(cycle.AnchorDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        sb.Append("Joint rules:\n");
        if (config.JointRules.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var rule in config.JointRules)
            {
                sb.Append("- ")
                    .Append(names.GetValueOrDefault(rule.FirstEmployeeId, rule.FirstEmployeeId.ToString("D")))
                    .Append(" / ")
                    .Append(names.GetValueOrDefault(rule.SecondEmployeeId, rule.SecondEmployeeId.ToString("D")))
                    .Append(": ")
                    .Append(rule.Type == JointRuleType.Together ? "together" : "apart")
                    .Append(", priority=")
                    .Append(rule.Priority)
                    .Append('\n');
            }
        }

        sb.Append("Preferences:\n");
        if (config.Preferences.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var preference in config.Preferences)
            {
                var detail = preference.Type switch
                {
                    PreferenceType.DayOffOnDate => $"date={preference.Date:yyyy-MM-dd}",
                    PreferenceType.LatestStart => $"startNoLaterThan={FormatTime(preference.StartMinute ?? 0)}",
                    _ => "avoid night shifts",
                };
                sb.Append("- ")
                    .Append(names.GetValueOrDefault(preference.EmployeeId, preference.EmployeeId.ToString("D")))
                    .Append(": ")
                    .Append(detail)
                    .Append(", priority=")
                    .Append(preference.Priority)
                    .Append('\n');
            }
        }

        sb.Append("Month roster (exact names, positions, availability and fixed cells):\n");
        foreach (var employee in request.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            sb.Append("- ").Append(employee.DisplayName).Append(" | position=").Append(employee.Position);
            sb.Append(" | available=")
                .Append(employee.AvailableFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .Append("..")
                .Append(employee.AvailableTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var fixedAbsences = request
                .ExistingAssignments.Where(pair => pair.Key.EmployeeId == employee.EmployeeId)
                .OrderBy(pair => pair.Key.Date)
                .Select(pair => $"{pair.Key.Date:yyyy-MM-dd}:{pair.Value.Status}")
                .ToArray();
            if (fixedAbsences.Length > 0)
            {
                sb.Append(" | fixedAbsences=").Append(string.Join(",", fixedAbsences));
            }

            var fixedWork = request
                .SourceAssignments?.Where(pair =>
                    pair.Key.EmployeeId == employee.EmployeeId
                    && pair.Value.Status == AssignmentStatus.Work
                    && (request.Area is not null && !request.Area.IsLoose(employee.EmployeeId, pair.Key.Date))
                )
                .OrderBy(pair => pair.Key.Date)
                .Select(pair =>
                    $"{pair.Key.Date:yyyy-MM-dd}:{FormatTime(pair.Value.StartMinute ?? 0)}-{FormatTime((pair.Value.StartMinute ?? 0) + (pair.Value.DurationMinutes ?? 0))}"
                )
                .ToArray();
            if (fixedWork is { Length: > 0 })
            {
                sb.Append(" | fixedWork=").Append(string.Join(",", fixedWork));
            }

            if (config.FairnessWeights.Changes > 0 && request.SourceAssignments is not null)
            {
                var originalWork = request
                    .SourceAssignments.Where(pair =>
                        pair.Key.EmployeeId == employee.EmployeeId
                        && pair.Value.Status == AssignmentStatus.Work
                        && ScheduleTimeRules.IsValidAssignment(pair.Value)
                    )
                    .OrderBy(pair => pair.Key.Date)
                    .Select(pair =>
                        $"{pair.Key.Date:yyyy-MM-dd}:{FormatTime(pair.Value.StartMinute ?? 0)}-{FormatTime((pair.Value.StartMinute ?? 0) + (pair.Value.DurationMinutes ?? 0))}"
                    )
                    .ToArray();
                if (originalWork.Length > 0)
                {
                    sb.Append(" | originalWorkForChangeCost=").Append(string.Join(",", originalWork));
                }
            }

            sb.Append('\n');
        }

        sb.Append("Regeneration area: ");
        if (request.Area is null)
        {
            sb.Append("full month (all cells editable except fixed absences)\n");
        }
        else
        {
            var employeeText =
                request.Area.EmployeeIds is null || request.Area.EmployeeIds.Count == 0
                    ? "all roster employees"
                    : string.Join(
                        ", ",
                        request.Area.EmployeeIds.Select(id => names.GetValueOrDefault(id, id.ToString("D")))
                    );
            sb.Append(employeeText)
                .Append("; dates=")
                .Append(
                    request.Area.FromDate is DateOnly from
                        ? from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : periodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                )
                .Append("..")
                .Append(
                    request.Area.ToDate is DateOnly to
                        ? to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : periodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                )
                .Append("; cells outside area are fixed and cannot be changed by the solver\n");
        }

        sb.Append("Previous period context (affects rest and consecutive days at month start):\n");
        var context = request.Context;
        if (context is null || !context.HasSource)
        {
            sb.Append("- none\n");
        }
        else
        {
            sb.Append("- source period: ")
                .Append(context.SourceYear?.ToString("0000", CultureInfo.InvariantCulture) ?? "?")
                .Append('-')
                .Append(context.SourceMonth?.ToString("00", CultureInfo.InvariantCulture) ?? "?")
                .Append(", version=")
                .Append(context.SourceVersionNumber?.ToString(CultureInfo.InvariantCulture) ?? "?")
                .Append('\n');
            foreach (var employee in request.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
            {
                var consecutive = context.PriorConsecutiveWorkDays.GetValueOrDefault(employee.EmployeeId);
                var spill = context.PriorSpillSlots.GetValueOrDefault(employee.EmployeeId);
                var hasLastEnd = context.PriorLastShiftEndAbsolute.TryGetValue(employee.EmployeeId, out var lastEnd);
                if (consecutive == 0 && spill == 0 && !hasLastEnd)
                {
                    continue;
                }

                sb.Append("- ").Append(employee.DisplayName).Append(": trailingWorkDays=").Append(consecutive);
                if (hasLastEnd)
                {
                    var dayNumber = (int)(lastEnd / ScheduleTimeRules.MinutesPerDay);
                    var minuteOfDay = (int)(lastEnd % ScheduleTimeRules.MinutesPerDay);
                    sb.Append(", lastShiftEnd=")
                        .Append(DateOnly.FromDayNumber(dayNumber).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                        .Append(' ')
                        .Append(FormatTime(minuteOfDay))
                        .Append(", spillSlotsIntoMonth=")
                        .Append(spill);
                }

                sb.Append('\n');
            }
        }
    }

    private static string FormatOptionalHours(int? minutes, PriorityLevel priority)
    {
        return minutes is int value ? $"{value / 60d:0.##} [{priority}]" : "none";
    }

    private static string FormatOptionalDays(int? days, PriorityLevel priority)
    {
        return days is int value ? $"{value} [{priority}]" : "none";
    }

    private static string FormatDuration(int minutes)
    {
        if (minutes > 0 && minutes % 1440 == 0)
        {
            return $"{minutes / 1440} days";
        }

        return $"{minutes / 60d:0.##} hours";
    }

    private static string FormatTime(int minute)
    {
        if (minute >= 1440 && minute % 1440 == 0)
        {
            var dayOffset = minute / 1440;
            return "24:00" + (dayOffset > 1 ? $"+{dayOffset - 1}d" : string.Empty);
        }

        var normalized = ((minute % 1440) + 1440) % 1440;
        var suffix = minute >= 1440 ? "+1d" : string.Empty;
        return $"{normalized / 60:00}:{normalized % 60:00}{suffix}";
    }

    private static int MondayIndex(DayOfWeek day) => day == DayOfWeek.Sunday ? 6 : (int)day - 1;
}
