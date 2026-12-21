using System.Globalization;
using System.Text.RegularExpressions;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;
using static Rosterithm.Application.AI.AiScheduleParsing;

namespace Rosterithm.Application.AI;

public static class AiInterpretationParser
{
    public static AiInterpretationResult Parse(
        AiInterpretationContext context,
        AiRawProposal raw,
        string rawJson,
        string? userText = null
    )
    {
        var clarifier = new AiClarificationCollector();
        var clarifications = clarifier.Items;
        var unsupported = new List<string>();

        void AddClarification(string code, string detail = "", IReadOnlyList<string>? options = null)
        {
            clarifier.Add(code, detail, options);
        }

        var activeEmployees = context.Employees.Where(employee => !employee.IsArchived).ToList();
        if (activeEmployees.Count == 0)
        {
            AddClarification("no_employees");
            return new AiInterpretationResult(null, clarifications, unsupported, rawJson);
        }

        var periodStart = ScheduleValidator.GetPeriodStart(context.Year, context.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(context.Year, context.Month).AddDays(-1);
        var instruction = (userText ?? string.Empty).Trim();
        if (instruction.Length > 0)
        {
            NormalizeGenerationDemand(raw, instruction);
            RecoverRegularDemand(raw, instruction);
            RecoverEmployeeAbsences(raw, instruction, activeEmployees, context.Year, context.Month);
            SanitizeGenerationRaw(raw, instruction, activeEmployees);
            ApplyInstructionGuards(raw, instruction, activeEmployees, periodStart, AddClarification);
            GuardRawEmployeeReferences(raw, instruction, activeEmployees, AddClarification);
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

        var modelClarificationsAdded = 0;
        if (unsupported.Count == 0 && raw.Clarifications is not null && instruction.Length > 0)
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
                modelClarificationsAdded++;
            }
        }
        else if (unsupported.Count == 0 && raw.Clarifications is not null && instruction.Length == 0)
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
                modelClarificationsAdded++;
            }
        }

        if (instruction.Length > 0)
        {
            AiEmployeeMentions.FindAndReportAmbiguousGroups(instruction, activeEmployees, AddClarification);
            AddClarificationsForUnknownMentions(instruction, activeEmployees, AddClarification, unsupported.Count == 0);
            AddUnknownPositionClarifications(instruction, activeEmployees, AddClarification);
            if (raw.NightWindow is not null && AiInstructionText.HasIncompleteNightWindowMention(instruction))
            {
                raw.NightWindow = null;
                AddClarification("invalid_night_window");
            }
            ValidateCycleAnchorMention(raw, instruction, context.Year, context.Month, AddClarification);
        }

        var rosterIds = activeEmployees.Select(employee => employee.Id).ToHashSet();
        var defaults = PlanningConfig.CreateDefault();
        var nightWindow = defaults.NightWindow;
        if (raw.NightWindow is not null && !IsEmptyNightWindow(raw.NightWindow))
        {
            if (TryParseNightWindow(raw.NightWindow, out var parsedNightWindow))
            {
                nightWindow = parsedNightWindow;
            }
            else
            {
                AddClarification("invalid_night_window");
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
            fairness = AiScheduleParsing.MergeFairness(defaults.FairnessWeights, raw.Rules);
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
        if (demandOk && demand is not null)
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
        if (plan is not null && modelClarificationsAdded > 0 && clarifications.Count == modelClarificationsAdded)
        {
            clarifications.Clear();
        }

        return new AiInterpretationResult(plan, clarifications, unsupported, rawJson);
    }

    private static void NormalizeGenerationDemand(AiRawProposal raw, string instruction)
    {
        if (raw.Demand is null)
        {
            return;
        }

        var clauses = AiInstructionText.SplitClauses(instruction);
        var demandClauses = clauses.Where(clause => !GenerationRuleClauseRegex.IsMatch(clause)).ToArray();
        var demandText = string.Join(". ", demandClauses);
        var hasWeekdays = AiTextIntent.HasWeekdayExpression(instruction);
        var hasHours = AiTextIntent.HasTimeRangeExpression(instruction);
        var hasHeadcount = demandClauses.Any(AiTextIntent.HasHeadcountExpression);
        var hasMin = demandClauses.Any(AiTextIntent.HasMinBoundWord);
        var hasMax = demandClauses.Any(AiTextIntent.HasMaxBoundWord);
        var hasRange = demandClauses.Any(AiTextIntent.HasHeadcountRange);
        var invalidBounds = (hasMin && !hasMax) || (hasMax && !hasMin);
        if (demandText.Length == 0 || !hasWeekdays || !hasHours || !hasHeadcount || (invalidBounds && !hasRange))
        {
            raw.Demand = null;
        }
    }

    private static readonly Regex GenerationRuleClauseRegex = new(
        @"(?:(?:час\w*|годин\w*|hours?|h)(?:\s+(?:в|на|per|a|each))?\s*(?:месяц|місяць|сутки|суток|добу|день|смену|зміну|week|month|day|shift)\b|(?:месяц|місяць|month)\b.*(?:час|годин|hours?)|(?:сутки|суток|добу|в\s+день|per\s+day|per\s+shift|в\s+сутки|за\s+добу)|(?:смен|змін|shift)\w*\s+(?:не\s*(?:меньше|больше|менш|більш|более)|от|до|максимум|минимум|maximum|minimum|at\s+least|at\s+most)|(?:рабоч|робоч)\w*\s+дн|working\s+days?|подряд|підряд|consecutive|in\s+a\s+row|отдых|відпочин|rest\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static void RecoverRegularDemand(AiRawProposal raw, string instruction)
    {
        if (raw.Demand is not null || raw.Unsupported is not { Count: > 0 })
        {
            return;
        }

        var timeMatch = Regex.Match(
            instruction,
            @"(?:с|з|from)\s+(\d{1,2})(?::(\d{2}))?\s+(?:до|to|по)\s+(\d{1,2})(?::(\d{2}))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        if (!timeMatch.Success)
        {
            timeMatch = Regex.Match(
                instruction,
                @"\b(\d{1,2}):(\d{2})\s*[-–—]\s*(\d{1,2}):(\d{2})\b",
                RegexOptions.CultureInvariant
            );
        }

        if (!timeMatch.Success)
        {
            return;
        }

        int startMinute;
        int endMinute;
        if (timeMatch.Groups[2].Success)
        {
            var startHour = int.Parse(timeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var startPart = int.Parse(timeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            var endHour = int.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            var endPart = int.Parse(timeMatch.Groups[4].Value, CultureInfo.InvariantCulture);
            startMinute = startHour * 60 + startPart;
            endMinute = endHour * 60 + endPart;
        }
        else
        {
            var startHour = int.Parse(timeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var endHour = int.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            startMinute = startHour * 60;
            endMinute = endHour * 60;
        }

        if (
            startMinute is < 0 or >= 1440
            || endMinute is <= 0 or > 1440
            || endMinute <= startMinute
            || startMinute % 30 != 0
            || endMinute % 30 != 0
        )
        {
            return;
        }

        string[]? workingDays = null;
        if (Regex.IsMatch(instruction, @"по\s+будням|будн\w*|\bweekdays?\b", RegexOptions.IgnoreCase))
        {
            workingDays = ["mon", "tue", "wed", "thu", "fri"];
        }
        else if (Regex.IsMatch(instruction, @"ежеднев|каждый\s+день|\bevery\s+day\b|щодня", RegexOptions.IgnoreCase))
        {
            workingDays = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];
        }

        if (workingDays is null)
        {
            return;
        }

        var rangeMatch = Regex.Match(
            instruction,
            @"(?:от|from)\s+(\d{1,3})\s+(?:до|to)\s+(\d{1,3})",
            RegexOptions.IgnoreCase
        );
        int minStaff;
        int maxStaff;
        if (rangeMatch.Success)
        {
            minStaff = int.Parse(rangeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            maxStaff = int.Parse(rangeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            if (
                Regex.IsMatch(
                    instruction,
                    @"минимум|максимум|не\s+менее|не\s+меньше|не\s+менш|не\s+более|не\s+больше|не\s+більше|не\s+більш|\bat\s+least\b|\bat\s+most\b|\bminimum\b|\bmaximum\b",
                    RegexOptions.IgnoreCase
                )
            )
            {
                return;
            }

            var countMatch = Regex.Match(
                instruction,
                @"(?:нужно|нужны|need|requires?)\s+(\d{1,3})|(\d{1,3})\s*(?:сотрудник|человек|employee|people|staff)",
                RegexOptions.IgnoreCase
            );
            if (!countMatch.Success)
            {
                return;
            }

            var value = countMatch.Groups[1].Success ? countMatch.Groups[1].Value : countMatch.Groups[2].Value;
            minStaff = int.Parse(value, CultureInfo.InvariantCulture);
            maxStaff = minStaff;
        }

        if (minStaff < 0 || maxStaff < 1 || maxStaff < minStaff || maxStaff > 1000)
        {
            return;
        }

        raw.Demand = new AiRawDemand
        {
            WorkingDays = workingDays.ToList(),
            Start = $"{startMinute / 60:00}:{startMinute % 60:00}",
            End = $"{endMinute / 60:00}:{endMinute % 60:00}",
            MinStaff = minStaff,
            MaxStaff = maxStaff,
            Exceptions = [],
        };
    }

    private static readonly Dictionary<string, int> MonthNumberByName = BuildMonthNumbers();

    private static Dictionary<string, int> BuildMonthNumbers()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        (int Month, string[] Forms)[] months =
        [
            (1, ["январь", "января", "январе", "january", "jan", "січень", "січня"]),
            (2, ["февраль", "февраля", "феврале", "february", "feb", "лютий", "лютого"]),
            (3, ["март", "марта", "марте", "march", "mar", "березень", "березня"]),
            (4, ["апрель", "апреля", "апреле", "april", "apr", "квітень", "квітня"]),
            (5, ["май", "мая", "мае", "may", "травень", "травня"]),
            (6, ["июнь", "июня", "июне", "june", "jun", "червень", "червня"]),
            (7, ["июль", "июля", "июле", "july", "jul", "липень", "липня"]),
            (8, ["август", "августа", "августе", "august", "aug", "серпень", "серпня"]),
            (9, ["сентябрь", "сентября", "сентябре", "september", "sep", "вересень", "вересня"]),
            (10, ["октябрь", "октября", "октябре", "october", "oct", "жовтень", "жовтня"]),
            (11, ["ноябрь", "ноября", "ноябре", "november", "nov", "листопад", "листопада"]),
            (12, ["декабрь", "декабря", "декабре", "december", "dec", "грудень", "грудня"]),
        ];
        foreach (var (month, forms) in months)
        {
            foreach (var form in forms)
            {
                map[form] = month;
            }
        }

        return map;
    }

    private static bool TryExtractDateRange(string text, int defaultYear, out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;
        var isoMatches = Regex.Matches(text, @"(?<!\d)(\d{4})-(\d{2})-(\d{2})(?!\d)");
        if (isoMatches.Count >= 2)
        {
            if (
                DateOnly.TryParse(isoMatches[0].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out from)
                && DateOnly.TryParse(isoMatches[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out to)
                && from <= to
            )
            {
                return true;
            }

            return false;
        }

        if (isoMatches.Count == 1)
        {
            if (DateOnly.TryParse(isoMatches[0].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out from))
            {
                to = from;
                return true;
            }

            return false;
        }

        var matches = Regex.Matches(
            text,
            @"(?<!\d)(\d{1,2})(?:\s*(?:по|до|to|-|–|—)\s*(\d{1,2}))?\s+([\p{L}]+)(?:\s+(\d{4}))?(?!\d)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        foreach (Match match in matches)
        {
            var monthToken = match.Groups[3].Value;
            if (!MonthNumberByName.TryGetValue(monthToken, out var month))
            {
                continue;
            }

            var year = match.Groups[4].Success
                ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture)
                : defaultYear;
            var day1 = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var day2 = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : day1;
            if (
                day1 < 1
                || day2 < day1
                || day2 > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month)
                || day1 > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month)
            )
            {
                continue;
            }

            from = new DateOnly(year, month, day1);
            to = new DateOnly(year, month, day2);
            return true;
        }

        return false;
    }

    private static void RecoverEmployeeAbsences(
        AiRawProposal raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        int year,
        int month
    )
    {
        foreach (var clause in AiInstructionText.SplitClauses(instruction))
        {
            if (ContainsWishWord(clause))
            {
                continue;
            }

            string? status = null;
            if (Regex.IsMatch(clause, @"vacation|отпуск|відпуст", RegexOptions.IgnoreCase))
            {
                status = "vacation";
            }
            else if (Regex.IsMatch(clause, @"sick|больнич|лікарнян", RegexOptions.IgnoreCase))
            {
                status = "sick_leave";
            }
            else if (Regex.IsMatch(clause, @"\bday\s*off\b|выходн|вихідн", RegexOptions.IgnoreCase))
            {
                status = "day_off";
            }

            if (status is null)
            {
                continue;
            }

            var matched = employees
                .Where(employee =>
                    clause.Contains(employee.LastName, StringComparison.OrdinalIgnoreCase)
                    && clause.Contains(employee.FirstName, StringComparison.OrdinalIgnoreCase)
                )
                .ToArray();
            if (matched.Length != 1)
            {
                continue;
            }

            if (!TryExtractDateRange(clause, year, out var from, out var to))
            {
                continue;
            }

            var employeeMatch = matched[0];
            var fromText = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var toText = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            raw.Absences ??= [];
            if (
                raw.Absences.Any(absence =>
                    absence is not null
                    && string.Equals(absence.Employee, employeeMatch.DisplayName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(absence.Status, status, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(absence.From, fromText, StringComparison.Ordinal)
                    && string.Equals(absence.To, toText, StringComparison.Ordinal)
                )
            )
            {
                continue;
            }

            raw.Absences.Add(
                new AiRawAbsence
                {
                    Employee = employeeMatch.DisplayName,
                    Status = status,
                    From = fromText,
                    To = toText,
                }
            );
        }
    }

    private static void AddUnknownPositionClarifications(
        string instruction,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        var positions = employees
            .Select(employee => employee.Position.Trim())
            .Where(position => position.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (
            Match match in Regex.Matches(
                instruction,
                @"(?:минимум|мінімум|minimum|at\s+least)\s+(\d{1,4})\s+([\p{L}]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            )
        )
        {
            if (
                !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minimum)
                || minimum <= 0
            )
            {
                continue;
            }

            var role = match.Groups[2].Value.Trim();
            var normalizedRole = NormalizeText(role);
            if (
                normalizedRole.Length == 0
                || Regex.IsMatch(
                    normalizedRole,
                    @"^(?:сотрудник|человек|люд|працівник|особ|employee|people|staff|person|persons|and|or|и|или|та|чи|максимум|минимум|мінімум|maximum|minimum|max|min|часов|годин|hour|hours|дней|днів|дні|days|day|смен|змін|shift|shifts|рабоч|робоч|working|week|weeks|недел|тижн|день|дня|добу|сут)",
                    RegexOptions.IgnoreCase
                )
            )
            {
                continue;
            }

            var roleAlias = normalizedRole switch
            {
                "barista" or "baristas" => "бариста",
                "manager" or "managers" => "менеджер",
                "cook" or "cooks" or "chef" or "chefs" => "повар",
                "waiter" or "waiters" => "официант",
                _ => normalizedRole,
            };
            var known = positions.Any(position =>
            {
                var normalizedPosition = NormalizeText(position);
                if (normalizedPosition == roleAlias)
                {
                    return true;
                }

                if (
                    normalizedPosition.Length >= 4
                    && roleAlias.StartsWith(normalizedPosition[..^1], StringComparison.Ordinal)
                )
                {
                    return true;
                }

                return roleAlias.Length >= 4
                    && normalizedPosition.StartsWith(roleAlias[..^1], StringComparison.Ordinal);
            });
            if (!known)
            {
                addClarification("unknown_position", role, null);
            }
        }
    }

    private static void ValidateCycleAnchorMention(
        AiRawProposal raw,
        string instruction,
        int year,
        int month,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        if (raw.Cycles is not { Count: > 0 })
        {
            return;
        }

        var periodStart = new DateOnly(year, month, 1);
        var periodEnd = periodStart.AddMonths(1).AddDays(-1);
        foreach (var cycle in raw.Cycles)
        {
            if (cycle?.Employee is not { Length: > 0 } employeeName)
            {
                continue;
            }

            var clause = AiInstructionText
                .SplitClauses(instruction)
                .FirstOrDefault(part => part.Contains(employeeName, StringComparison.OrdinalIgnoreCase));
            if (
                clause is not null
                && TryExtractDateRange(clause, year, out var from, out var to)
                && (from < periodStart || to > periodEnd)
            )
            {
                addClarification("invalid_cycle", "anchor:" + employeeName, null);
            }
        }
    }

    private static readonly Regex CycleAnchorWordRegex = new(
        @"(?:начиная|починаючи|starting|start\s+from|start\s+on)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static bool HasUniformBaseDemandSentence(string instruction)
    {
        foreach (var sentence in AiInstructionText.SplitSentences(instruction))
        {
            if (
                !AiTextIntent.HasWeekdayExpression(sentence)
                || !AiTextIntent.HasTimeRangeExpression(sentence)
                || !(
                    AiInstructionText.HasHeadcountNoun(sentence)
                    || AiTextIntent.HasHeadcountExpression(sentence)
                    || Regex.IsMatch(sentence, @"(?:нужно|нужны|need|requires?)\s+\d", RegexOptions.IgnoreCase)
                )
            )
            {
                continue;
            }

            if (
                Regex.IsMatch(
                    sentence,
                    @"(?:в\s+(?:субботу|воскресенье|понедельник|вторник|среду|четверг|пятницу)|по\s+выходным|\bon\s+(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)|\b(?:on\s+)?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)\s+\d{1,2}:\d{2})",
                    RegexOptions.IgnoreCase
                )
            )
            {
                continue;
            }

            var rangeCount = Regex
                .Matches(
                    sentence,
                    @"(?:с|з|from|от)\s+\d{1,2}(?::\d{2})?\s+(?:до|to|по)\s+\d{1,2}(?::\d{2})?|\d{1,2}:\d{2}\s*[-–—]\s*\d{1,2}:\d{2}",
                    RegexOptions.IgnoreCase
                )
                .Count;
            if (rangeCount >= 2)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static void ApplyInstructionGuards(
        AiRawProposal raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        DateOnly periodStart,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        raw.Unsupported?.RemoveAll(item =>
            AiTextIntent.IsPromptInjectionText(item)
            || (
                !string.IsNullOrWhiteSpace(item)
                && item.Contains('(')
                && item.Contains(')')
                && (
                    Regex.IsMatch(
                        item,
                        @"(?:позже|раньше|не\s+указан|не\s+указано|некоррект|ошибк|invalid|должн[ао]\s+быть|должен\s+быть|пожалуйста|укажите|невозможно\s+определить|не\s+задан)",
                        RegexOptions.IgnoreCase
                    )
                    || (
                        instruction.Trim().Length > 0
                        && item.Trim().StartsWith(instruction.Trim(), StringComparison.OrdinalIgnoreCase)
                    )
                )
            )
        );

        void AddUnsupported()
        {
            raw.Unsupported = AiUnsupportedCollector.AddUnique(raw.Unsupported, instruction);
        }

        if (
            raw.Rules is { } preRules
            && (preRules.MinDailyHours is not null || preRules.MaxDailyHours is not null)
            && raw.Unsupported is { Count: > 0 }
        )
        {
            raw.Unsupported.RemoveAll(item =>
                !string.IsNullOrWhiteSpace(item)
                && Regex.IsMatch(
                    item,
                    @"(?:смен|shift)[^.;\n]{0,80}(?:час|годин|hour)[^.;\n]{0,40}(?:сутки|суток|добу|день|day)",
                    RegexOptions.IgnoreCase
                )
            );
        }

        if (AiTextIntent.HasUnalignedClockTime(instruction))
        {
            foreach (
                var sentence in AiInstructionText.SplitSentences(instruction).Where(AiTextIntent.HasUnalignedClockTime)
            )
            {
                if (
                    Regex.IsMatch(
                        sentence,
                        @"(?:хочет|просит|предпоч|желательн|wants?|prefers?|asks?)",
                        RegexOptions.IgnoreCase
                    )
                )
                {
                    raw.Preferences = null;
                    addClarification("invalid_preference", "time", null);
                }
                else if (raw.Demand is not null)
                {
                    raw.Demand = null;
                    addClarification("invalid_demand", "hours", null);
                }
            }
        }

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

            var sentence = AiInstructionText
                .SplitSentences(instruction)
                .FirstOrDefault(part => part.Contains(rangeMatch.Value, StringComparison.OrdinalIgnoreCase))
                ?? rangeMatch.Value;
            if (
                Regex.IsMatch(sentence, @"(?:месяц|місяць|month)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(sentence, @"(?:час|годин|hours?)", RegexOptions.IgnoreCase)
            )
            {
                if (raw.Rules is not null)
                {
                    raw.Rules.MinHours = null;
                    raw.Rules.MaxHours = null;
                }

                addClarification("invalid_rule", "hours", null);
            }
            else if (
                Regex.IsMatch(
                    sentence,
                    @"(?:сутки|суток|добу|в\s+день|per\s+day|per\s+shift|hours?\s+per\s+(?:day|shift)|day\s+limit|смен|shift)",
                    RegexOptions.IgnoreCase
                ) && Regex.IsMatch(sentence, @"(?:час|годин|hours?|per\s+day|per\s+shift)", RegexOptions.IgnoreCase)
            )
            {
                if (raw.Rules is not null)
                {
                    raw.Rules.MinDailyHours = null;
                    raw.Rules.MaxDailyHours = null;
                }

                addClarification("invalid_rule", "dailyHours", null);
            }
            else if (Regex.IsMatch(sentence, @"(?:рабоч|робоч)\w*\s+дн|working\s+days?", RegexOptions.IgnoreCase))
            {
                if (raw.Rules is not null)
                {
                    raw.Rules.MinDays = null;
                    raw.Rules.MaxDays = null;
                }

                addClarification("invalid_rule", "days", null);
            }
            else if (AiInstructionText.HasHeadcountNoun(sentence))
            {
                raw.Demand = null;
                addClarification("invalid_demand", "staff", null);
            }
        }

        if (
            raw.Rules?.MinRest is { } rest
            && TryParseRestUnit(rest.Unit, out var restUnit)
            && restUnit == MinRestUnit.Hours
            && rest.Value is double restHours
            && restHours > 0
            && Math.Abs(restHours % 24) < 0.001
        )
        {
            var restSentence = AiInstructionText
                .SplitSentences(instruction)
                .FirstOrDefault(sentence =>
                    Regex.IsMatch(sentence, @"(?:отдых|відпочин|rest\b)", RegexOptions.IgnoreCase)
                );
            if (
                restSentence is not null
                && Regex.IsMatch(
                    restSentence,
                    @"(?<![\p{L}])(?:дн\w*|день|дня|дней|days?)(?![\p{L}])",
                    RegexOptions.IgnoreCase
                )
            )
            {
                rest.Unit = "days";
                rest.Value = restHours / 24d;
            }
        }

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
                addClarification("invalid_cycle", "days", null);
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

                    var employee = ResolveEmployee(cycle.Employee, employees, out _);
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
                        && !CycleAnchorWordRegex.IsMatch(sentence)
                        && !AiInstructionText.HasDayMonthDateExpression(sentence)
                    )
                    {
                        cycle.AnchorDate = periodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
            }
        }

        if (
            AiInstructionText.HasSplitDemandPattern(
                instruction,
                skipDateSentences: true,
                skipNumberWordSentences: false
            )
        )
        {
            if (!HasUniformBaseDemandSentence(instruction))
            {
                raw.Demand = null;
            }

            AddUnsupported();
        }

        if (AiTextIntent.HasSwapShiftsPattern(instruction))
        {
            raw.JointRules = null;
            AddUnsupported();
        }

        if (AiTextIntent.HasFixedShiftWord(instruction))
        {
            raw.Preferences = null;
            raw.Cycles = null;
            AddUnsupported();
        }

        if (AiTextIntent.HasRemoveJointRulePattern(instruction))
        {
            raw.JointRules = null;
            AddUnsupported();
        }

        if (AiTextIntent.HasRemovePreferencePattern(instruction))
        {
            raw.Preferences = null;
            AddUnsupported();
        }

        if (AiTextIntent.HasRemoveCyclePattern(instruction))
        {
            raw.Cycles = null;
            AddUnsupported();
        }

        if (AiTextIntent.HasMinimizeChangesPattern(instruction))
        {
            AddUnsupported();
        }

        if (
            Regex.IsMatch(
                instruction,
                @"(?:вес|weight)\w*\s+(?:равномерност|нагрузк|критери|приоритет|fairness|criterion|priority)|\b(?:установи|измени|задай|set|change)\s+вес\b",
                RegexOptions.IgnoreCase
            )
        )
        {
            AddUnsupported();
        }
    }

    private static void GuardRawEmployeeReferences(
        AiRawProposal raw,
        string instruction,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        if (instruction.Length == 0)
        {
            return;
        }

        var ambiguousIds = AiEmployeeMentions
            .FindAmbiguousGroups(instruction, employees)
            .SelectMany(group => group.Members)
            .Select(employee => employee.Id)
            .ToHashSet();

        bool ShouldRemove(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            var employee = ResolveEmployee(name, employees, out _);
            if (employee is null)
            {
                return false;
            }

            if (ambiguousIds.Contains(employee.Id))
            {
                return true;
            }

            if (!AiTextIntent.MentionsEmployee(instruction, employee.LastName, employee.FirstName))
            {
                addClarification("unknown_employee", name.Trim(), null);
                return true;
            }

            return false;
        }

        raw.Absences?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.Preferences?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.Cycles?.RemoveAll(item => item is not null && ShouldRemove(item.Employee));
        raw.JointRules?.RemoveAll(item =>
            item is not null && (ShouldRemove(item.FirstEmployee) || ShouldRemove(item.SecondEmployee))
        );
    }

    private static void RecoverExplicitAbsences(
        string instruction,
        AiRawProposal raw,
        IReadOnlyList<Employee> employees
    )
    {
        foreach (var sentence in AiInstructionText.SplitSentences(instruction))
        {
            var colon = sentence.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var employee = ResolveEmployee(sentence[..colon].Trim(), employees, out _);
            if (employee is null)
            {
                continue;
            }

            var rest = sentence[(colon + 1)..].Trim();
            string? status = null;
            if (Regex.IsMatch(rest, @"vacation|отпуск|відпуст", RegexOptions.IgnoreCase))
            {
                status = "vacation";
            }
            else if (Regex.IsMatch(rest, @"sick|больнич|лікарнян", RegexOptions.IgnoreCase))
            {
                status = "sick_leave";
            }
            else if (Regex.IsMatch(rest, @"day\s*off|выходн|вихідн", RegexOptions.IgnoreCase))
            {
                status = "day_off";
            }

            if (status is null)
            {
                continue;
            }

            var dates = Regex.Matches(rest, @"\d{4}-\d{2}-\d{2}");
            if (dates.Count < 2)
            {
                continue;
            }

            var from = dates[0].Value;
            var to = dates[1].Value;
            raw.Absences ??= [];
            if (
                raw.Absences.Any(absence =>
                    absence is not null
                    && string.Equals(absence.Employee?.Trim(), employee.DisplayName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(absence.Status, status, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(absence.From, from, StringComparison.Ordinal)
                    && string.Equals(absence.To, to, StringComparison.Ordinal)
                )
            )
            {
                continue;
            }

            raw.Absences.Add(
                new AiRawAbsence
                {
                    Employee = employee.DisplayName,
                    Status = status,
                    From = from,
                    To = to,
                }
            );
        }
    }

    private static void SanitizeGenerationRaw(AiRawProposal raw, string instruction, IReadOnlyList<Employee> employees)
    {
        if (raw.Rules is null && HasFairnessDirective(instruction))
        {
            raw.Rules = new AiRawRules();
        }

        RecoverExplicitAbsences(instruction, raw, employees);

        var hasPriorityWord = AiTextIntent.HasPriorityWord(instruction);
        if (!hasPriorityWord)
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
        else if (AiTextIntent.HasMandatoryWord(instruction) && raw.Rules is not null)
        {
            var categoryCount = 0;
            if (raw.Rules.MaxConsecutiveDays is not null)
            {
                categoryCount++;
            }

            if (raw.Rules.MinHours is not null || raw.Rules.MaxHours is not null)
            {
                categoryCount++;
            }

            if (raw.Rules.MinDailyHours is not null || raw.Rules.MaxDailyHours is not null)
            {
                categoryCount++;
            }

            if (raw.Rules.MinDays is not null || raw.Rules.MaxDays is not null)
            {
                categoryCount++;
            }

            if (raw.Rules.MinRest is not null)
            {
                categoryCount++;
            }

            if (categoryCount == 1)
            {
                if (
                    raw.Rules.MaxConsecutiveDays is not null
                    && string.IsNullOrWhiteSpace(raw.Rules.MaxConsecutivePriority)
                )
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
        }

        if (raw.Rules is not null)
        {
            NormalizeRuleValuesAndPriorities(raw.Rules, instruction);
        }

        if (raw.JointRules is not null)
        {
            var sentences = AiInstructionText.SplitSentences(instruction);
            foreach (var jointRule in raw.JointRules)
            {
                if (jointRule is null)
                {
                    continue;
                }

                var pairIsMandatory = sentences.Any(sentence =>
                    AiTextIntent.HasMandatoryWord(sentence)
                    && !string.IsNullOrWhiteSpace(jointRule.FirstEmployee)
                    && sentence.Contains(jointRule.FirstEmployee, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(jointRule.SecondEmployee)
                    && sentence.Contains(jointRule.SecondEmployee, StringComparison.OrdinalIgnoreCase)
                );
                if (pairIsMandatory)
                {
                    jointRule.Priority = "mandatory";
                }
                else if (string.IsNullOrWhiteSpace(jointRule.Priority))
                {
                    jointRule.Priority = null;
                }
            }
        }

        if (raw.Absences is { Count: > 0 })
        {
            var remainingAbsences = new List<AiRawAbsence>();
            var segments = instruction.Split(
                [',', ';', '.', '\n', '\r'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            );
            foreach (var absence in raw.Absences)
            {
                if (absence is null)
                {
                    continue;
                }

                var status = NormalizeText(absence.Status);
                var isDayOff = status is "day_off" or "dayoff" or "выходной" or "вихідний";
                if (!isDayOff || NormalizeText(absence.From) != NormalizeText(absence.To))
                {
                    remainingAbsences.Add(absence);
                    continue;
                }

                var employee = ResolveEmployee(absence.Employee, employees, out _);
                if (employee is null)
                {
                    remainingAbsences.Add(absence);
                    continue;
                }

                var isWish = segments.Any(segment =>
                    ContainsWishWord(segment)
                    && (
                        segment.Contains(employee.LastName, StringComparison.OrdinalIgnoreCase)
                        || segment.Contains(employee.FirstName, StringComparison.OrdinalIgnoreCase)
                    )
                );
                if (!isWish)
                {
                    remainingAbsences.Add(absence);
                    continue;
                }

                raw.Preferences ??= [];
                if (
                    !raw.Preferences.Any(preference =>
                        preference is not null
                        && string.Equals(
                            preference.Employee?.Trim(),
                            absence.Employee?.Trim(),
                            StringComparison.OrdinalIgnoreCase
                        )
                        && NormalizeText(preference.Type) == "day_off_on_date"
                        && string.Equals(preference.Date?.Trim(), absence.From?.Trim(), StringComparison.Ordinal)
                    )
                )
                {
                    raw.Preferences.Add(
                        new AiRawPreference
                        {
                            Employee = absence.Employee,
                            Type = "day_off_on_date",
                            Date = absence.From,
                            Priority = null,
                        }
                    );
                }
            }

            raw.Absences = remainingAbsences;
        }

        var hasWholeDayWord = Regex.IsMatch(
            instruction,
            @"(?:весь\s+день|целый\s+день|полный\s+день|whole\s+day|all\s+day|повний\s+день|цілий\s+день)",
            RegexOptions.IgnoreCase
        );
        if (raw.Absences is { Count: > 0 } && !hasWholeDayWord)
        {
            var absenceClauses = AiInstructionText.SplitClauses(instruction);
            var isPartial = absenceClauses.Any(clause =>
                Regex.IsMatch(clause, @"(?:отсутств|absent|не\s+будет|немає)", RegexOptions.IgnoreCase)
                && AiTextIntent.HasTimeRangeExpression(clause)
            );
            if (isPartial)
            {
                var before = raw.Absences.Count;
                raw.Absences.RemoveAll(absence =>
                    absence is not null
                    && NormalizeText(absence.Status) is "day_off" or "dayoff" or "выходной" or "вихідний"
                );
                if (raw.Absences.Count != before)
                {
                    raw.Unsupported ??= [];
                    if (raw.Unsupported.Count == 0)
                    {
                        raw.Unsupported.Add("partial-day absence");
                    }
                }
            }
        }

        if (raw.Absences is { Count: > 0 } && Regex.IsMatch(instruction, @"статус|\bstatus\b", RegexOptions.IgnoreCase))
        {
            var hasStandardStatusWord = Regex.IsMatch(
                instruction,
                @"(?:выходн|вихідн|отпуск|відпуст|больнич|лікарнян|day\s+off|vacation|sick)",
                RegexOptions.IgnoreCase
            );
            if (!hasStandardStatusWord)
            {
                raw.Absences.RemoveAll(absence =>
                    absence is not null
                    && NormalizeText(absence.Status) is "day_off" or "dayoff" or "выходной" or "вихідний"
                );
            }
        }

        if (raw.Cycles is { Count: > 0 } && raw.Absences is { Count: > 0 })
        {
            var hasAbsenceWord = Regex.IsMatch(
                instruction,
                @"(?:выходн|вихідн|отпуск|відпуст|больнич|лікарнян|day\s+off|vacation|sick)",
                RegexOptions.IgnoreCase
            );
            if (!hasAbsenceWord)
            {
                raw.Absences.RemoveAll(absence =>
                    absence is not null
                    && NormalizeText(absence.Status) is "day_off" or "dayoff" or "выходной" or "вихідний"
                    && raw.Cycles.Any(cycle =>
                        cycle is not null
                        && string.Equals(
                            NormalizeText(cycle.Employee),
                            NormalizeText(absence.Employee),
                            StringComparison.Ordinal
                        )
                    )
                );
            }
        }

        if (
            raw.Demand?.Exceptions is { Count: > 0 } demandExceptions
            && raw.Absences is { Count: > 0 } absencesForExceptions
        )
        {
            var hasBusinessClosedWord = Regex.IsMatch(
                instruction,
                @"(?:нерабоч|не\s+работаем|праздник|для\s+всех|для\s+всіх|holiday|non-working|closed|свято|вихідний\s+для|выходной\s+для)",
                RegexOptions.IgnoreCase
            );
            if (!hasBusinessClosedWord)
            {
                demandExceptions.RemoveAll(exception =>
                    exception is not null
                    && exception.Working == false
                    && DateOnly.TryParse(exception.Date, out var exceptionDate)
                    && absencesForExceptions.Any(absence =>
                        absence is not null
                        && DateOnly.TryParse(absence.From, out var from)
                        && DateOnly.TryParse(absence.To, out var to)
                        && exceptionDate >= from
                        && exceptionDate <= to
                    )
                );
            }
        }

        if (
            raw.Unsupported is { Count: > 0 }
            && raw.Preferences is { Count: > 0 }
            && AiTextIntent.HasFixedShiftWord(instruction)
        )
        {
            raw.Preferences.RemoveAll(preference =>
                preference is not null && NormalizeText(preference.Type) == "latest_start"
            );
        }
    }

    private static void NormalizeRuleValuesAndPriorities(AiRawRules rules, string instruction)
    {
        var clauses = AiInstructionText.SplitClauses(instruction);
        var sentences = AiInstructionText.SplitSentences(instruction);

        string? PriorityInClause(Func<string, bool> clauseMatches)
        {
            foreach (var clause in clauses)
            {
                if (!clauseMatches(clause))
                {
                    continue;
                }

                if (AiTextIntent.HasMandatoryWord(clause))
                {
                    return "mandatory";
                }

                if (ContainsAny(clause, "высок", "важн") || Regex.IsMatch(clause, @"\bhigh\b", RegexOptions.IgnoreCase))
                {
                    return "high";
                }

                if (ContainsAny(clause, "средн") || Regex.IsMatch(clause, @"\bmedium\b", RegexOptions.IgnoreCase))
                {
                    return "medium";
                }

                if (
                    ContainsAny(clause, "низк", "желательн")
                    || Regex.IsMatch(clause, @"\blow\b", RegexOptions.IgnoreCase)
                )
                {
                    return "low";
                }
            }

            return null;
        }

        static bool IsRestClause(string clause) =>
            ContainsAny(clause, "отдых", "відпочин", "відпочи")
            || Regex.IsMatch(clause, @"\brest\b", RegexOptions.IgnoreCase);

        static bool IsMonthlyClause(string clause) =>
            (
                ContainsAny(clause, "месяц", "місяць")
                || Regex.IsMatch(clause, @"\b(month|monthly)\b", RegexOptions.IgnoreCase)
            ) && (ContainsAny(clause, "час", "годин") || Regex.IsMatch(clause, @"\bhours?\b", RegexOptions.IgnoreCase));

        static bool IsConsecutiveClause(string clause) =>
            ContainsAny(clause, "подряд", "підряд", "під ряд")
            || Regex.IsMatch(clause, @"\b(consecutive|in\s+a\s+row)\b", RegexOptions.IgnoreCase);

        static bool IsDailyClause(string clause) =>
            !IsRestClause(clause)
            && !IsMonthlyClause(clause)
            && (
                ContainsAny(clause, "сутки", "в сутки", "в день", "годин")
                || (ContainsAny(clause, "смен", "змін") && ContainsAny(clause, "час", "годин"))
                || Regex.IsMatch(
                    clause,
                    @"\b(per\s+day|per\s+shift|hours?\s*/\s*(day|shift)|shifts?\s+from|hours?\s+(?:per|a)\s+(?:day|shift))\b",
                    RegexOptions.IgnoreCase
                )
            );

        static bool IsDaysClause(string clause) =>
            (
                Regex.IsMatch(clause, @"(?:рабоч|робоч)\w*\s+дн\w*", RegexOptions.IgnoreCase)
                || Regex.IsMatch(clause, @"\bworking\s+days?\b", RegexOptions.IgnoreCase)
            ) && !IsConsecutiveClause(clause);

        var consecutiveClauses = clauses.Where(IsConsecutiveClause).ToArray();
        var restClauses = clauses.Where(IsRestClause).ToArray();
        var dailyClauses = clauses.Where(IsDailyClause).ToArray();
        var monthlyClauses = clauses.Where(IsMonthlyClause).ToArray();
        var daysClauses = clauses.Where(IsDaysClause).ToArray();

        if (consecutiveClauses.Length == 0)
        {
            rules.MaxConsecutiveDays = null;
            rules.MaxConsecutivePriority = null;
        }

        if (restClauses.Length == 0)
        {
            rules.MinRest = null;
        }

        if (dailyClauses.Length == 0)
        {
            rules.MinDailyHours = null;
            rules.MaxDailyHours = null;
            rules.DailyHoursPriority = null;
        }

        if (monthlyClauses.Length == 0)
        {
            rules.MinHours = null;
            rules.MaxHours = null;
            rules.HoursPriority = null;
        }

        if (daysClauses.Length == 0)
        {
            rules.MinDays = null;
            rules.MaxDays = null;
            rules.DaysPriority = null;
        }

        var maxConsecutivePriority = PriorityInClause(IsConsecutiveClause);
        if (maxConsecutivePriority is not null && rules.MaxConsecutiveDays is not null)
        {
            rules.MaxConsecutivePriority = maxConsecutivePriority;
        }

        var restPriority = PriorityInClause(IsRestClause);
        if (restPriority is not null && rules.MinRest is not null)
        {
            rules.MinRest.Priority = restPriority;
        }

        var dailyPriority = PriorityInClause(IsDailyClause);
        if (dailyPriority is not null && (rules.MinDailyHours is not null || rules.MaxDailyHours is not null))
        {
            rules.DailyHoursPriority = dailyPriority;
        }

        var monthlyPriority = PriorityInClause(IsMonthlyClause);
        if (monthlyPriority is not null && (rules.MinHours is not null || rules.MaxHours is not null))
        {
            rules.HoursPriority = monthlyPriority;
        }

        var daysPriority = PriorityInClause(IsDaysClause);
        if (daysPriority is not null && (rules.MinDays is not null || rules.MaxDays is not null))
        {
            rules.DaysPriority = daysPriority;
        }

        var hasDailyMin = dailyClauses.Any(clause =>
            ContainsAny(clause, "минимум", "мінімум", "не менее", "не меньше", "не менш", "щонайменше")
            || Regex.IsMatch(
                clause,
                @"\b(at\s+least|minimum|min)\b|\bno\s+less\s+than\b|\bnot\s+less\s+than\b",
                RegexOptions.IgnoreCase
            )
        );
        var hasDailyMax = dailyClauses.Any(clause =>
            ContainsAny(clause, "максимум", "не более", "не больше", "не длиннее", "не більше", "не більш")
            || Regex.IsMatch(
                clause,
                @"\b(at\s+most|maximum|max)\b|\bno\s+more\s+than\b|\bnot\s+more\s+than\b|\bno\s+longer\s+than\b",
                RegexOptions.IgnoreCase
            )
        );
        var hasDailyRange = dailyClauses.Any(clause =>
            (ContainsAny(clause, "от ", "с ") && ContainsAny(clause, " до ", " по "))
            || Regex.IsMatch(clause, @"\bfrom\b.+\bto\b", RegexOptions.IgnoreCase)
        );
        if (!hasDailyRange)
        {
            if (hasDailyMax && !hasDailyMin)
            {
                rules.MaxDailyHours = rules.MaxDailyHours ?? rules.MinDailyHours;
                rules.MinDailyHours = null;
            }
            else if (hasDailyMin && !hasDailyMax)
            {
                rules.MinDailyHours = rules.MinDailyHours ?? rules.MaxDailyHours;
                rules.MaxDailyHours = null;
            }
        }

        bool HasMinInClauses(string[] target) =>
            target.Any(clause =>
                ContainsAny(clause, "минимум", "мінімум", "не менее", "не меньше", "не менш", "щонайменше")
                || Regex.IsMatch(
                    clause,
                    @"\b(at\s+least|minimum|min)\b|\bno\s+less\s+than\b|\bnot\s+less\s+than\b",
                    RegexOptions.IgnoreCase
                )
            );
        bool HasMaxInClauses(string[] target) =>
            target.Any(clause =>
                ContainsAny(clause, "максимум", "не более", "не больше", "не длиннее", "не більше", "не більш")
                || Regex.IsMatch(
                    clause,
                    @"\b(at\s+most|maximum|max)\b|\bno\s+more\s+than\b|\bnot\s+more\s+than\b|\bno\s+longer\s+than\b",
                    RegexOptions.IgnoreCase
                )
            );
        bool HasRangeInClauses(string[] target) =>
            target.Any(clause =>
                (ContainsAny(clause, "от ", "с ") && ContainsAny(clause, " до ", " по "))
                || Regex.IsMatch(clause, @"\bfrom\b.+\bto\b", RegexOptions.IgnoreCase)
            );

        var monthlyMin = HasMinInClauses(monthlyClauses);
        var monthlyMax = HasMaxInClauses(monthlyClauses);
        var monthlyRange = HasRangeInClauses(monthlyClauses);
        if (!monthlyRange)
        {
            if (monthlyMax && !monthlyMin)
            {
                rules.MaxHours = rules.MaxHours ?? rules.MinHours;
                rules.MinHours = null;
            }
            else if (monthlyMin && !monthlyMax)
            {
                rules.MinHours = rules.MinHours ?? rules.MaxHours;
                rules.MaxHours = null;
            }
        }

        var daysMin = HasMinInClauses(daysClauses);
        var daysMax = HasMaxInClauses(daysClauses);
        var daysRange = HasRangeInClauses(daysClauses);
        if (!daysRange)
        {
            if (daysMax && !daysMin)
            {
                rules.MaxDays = rules.MaxDays ?? rules.MinDays;
                rules.MinDays = null;
            }
            else if (daysMin && !daysMax)
            {
                rules.MinDays = rules.MinDays ?? rules.MaxDays;
                rules.MaxDays = null;
            }
        }

        var disableRegex =
            @"(?:не\s+учитыва|не\s+учитыв|не\s+врахову|не\s+врахува|отключ|вимкн|без\s+уч[её]та|без\s+урахування|не\s+минимиз|not\s+consider|disable|turn\s+off|ignore)";
        bool ClauseDisables(string keywords) =>
            sentences.Any(sentence =>
                Regex.IsMatch(sentence, disableRegex, RegexOptions.IgnoreCase)
                && Regex.IsMatch(sentence, keywords, RegexOptions.IgnoreCase)
            );
        var disableLoad = ClauseDisables(
            @"нагрузк|загрузк|навантажен|завантажен|workload|load\s+fairness|hours?\s+fairness"
        );
        var disableNight = ClauseDisables(@"ночн|нічн|night");
        var disableWeekend = ClauseDisables(@"выходн|вихідн|weekend");
        var disableMinimizeHours = sentences.Any(sentence =>
            Regex.IsMatch(
                sentence,
                @"(?:не\s+(?:учитыва\w*\s+)?минимиз|не\s+минимизир|отключ\w*\s+минимиз|без\s+минимиз|not\s+minimi[sz]e|without\s+minimi[sz]|disable\s+minimi[sz]|turn\s+off\s+minimi[sz])",
                RegexOptions.IgnoreCase
            )
        );
        rules.DistributeLoad = disableLoad ? false : (rules.DistributeLoad == false ? null : rules.DistributeLoad);
        rules.DistributeNight = disableNight ? false : (rules.DistributeNight == false ? null : rules.DistributeNight);
        rules.DistributeWeekend = disableWeekend
            ? false
            : (rules.DistributeWeekend == false ? null : rules.DistributeWeekend);
        rules.MinimizeHours = disableMinimizeHours
            ? false
            : (rules.MinimizeHours == false ? null : rules.MinimizeHours);
    }

    private static bool HasFairnessDirective(string instruction)
    {
        return Regex.IsMatch(
            instruction,
            @"(?:не\s+учитыва|не\s+учитыв|не\s+врахову|не\s+врахува|отключ|вимкн|без\s+уч[её]та|без\s+урахування|не\s+минимиз|учитыва|врахову|включи|увімкн|consider|minimi[sz]e)",
            RegexOptions.IgnoreCase
        );
    }

    private static readonly HashSet<string> NonEmployeeCapitalizedWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "По",
        "С",
        "З",
        "В",
        "На",
        "И",
        "А",
        "Не",
        "От",
        "До",
        "Для",
        "Только",
        "Если",
        "Все",
        "Каждый",
        "Каждую",
        "Ежедневно",
        "Щодня",
        "Щоденно",
        "Нужно",
        "Нужны",
        "Смена",
        "Смены",
        "Смену",
        "Сотрудник",
        "Сотрудника",
        "Сотрудников",
        "Человек",
        "Часов",
        "Час",
        "Минимум",
        "Максимум",
        "Мінімум",
        "Строго",
        "Обязательно",
        "Обязательный",
        "Обязательная",
        "Обязательное",
        "Обов'язковий",
        "Обов’язковий",
        "Высокий",
        "Средний",
        "Низкий",
        "Высокий",
        "Високий",
        "Середній",
        "Низький",
        "Важно",
        "Важливо",
        "Желательно",
        "Бажано",
        "Отдых",
        "Відпочинок",
        "Между",
        "Сменами",
        "Змінами",
        "Ночное",
        "Нічний",
        "Время",
        "Час",
        "Отключи",
        "Учитывай",
        "Минимизируй",
        "Установи",
        "Добавь",
        "Поставь",
        "Сделай",
        "Дай",
        "Убери",
        "Очисти",
        "Пожалуйста",
        "Спасибо",
        "Менеджер",
        "Бариста",
        "Повар",
        "Курьер",
        "Охранник",
        "Кухар",
        "Every",
        "Each",
        "No",
        "At",
        "On",
        "From",
        "To",
        "With",
        "Without",
        "Give",
        "Set",
        "Night",
        "Hours",
        "Hour",
        "Shifts",
        "Shift",
        "Working",
        "Days",
        "Day",
        "Week",
        "Month",
        "Minimum",
        "Maximum",
        "Rest",
        "Between",
        "Consecutive",
        "More",
        "Less",
        "Than",
        "Not",
        "All",
        "Only",
        "When",
        "The",
        "This",
        "In",
        "For",
        "If",
        "Do",
        "Consider",
        "Minimize",
        "Add",
        "New",
        "Pay",
        "Tasks",
        "Fixed",
        "Manager",
        "Barista",
        "Cook",
        "Courier",
        "Guard",
        "Supervisor",
        "The",
        "Please",
        "Thanks",
        "Thank",
        "And",
        "Or",
        "But",
    };

    private static readonly Regex MonthOrWeekdayRegex = new(
        @"^(?:январ|феврал|март|апрел|ма[йя]|июн|июл|август|сентябр|октябр|ноябр|декабр|січ|лют|берез|квіт|трав|черв|лип|серп|вер|жовт|листопад|гру|january|february|march|april|may|june|july|august|september|october|november|december|monday|tuesday|wednesday|thursday|friday|saturday|sunday|понеділ|вівтор|серед|четвер|п'ятниц|п’ятниц|субот|неділ|понедельник|вторник|среда|среду|пятниц|суббот|воскрес)",
        RegexOptions.IgnoreCase
    );

    private static void AddClarificationsForUnknownMentions(
        string instruction,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification,
        bool enabled
    )
    {
        if (!enabled)
        {
            return;
        }

        static string NormalizeName(string value) =>
            value.Trim().Replace('ё', 'е').Replace('Ё', 'Е').ToLowerInvariant();

        var known = new HashSet<string>(StringComparer.Ordinal);
        var nameStems = new HashSet<string>(StringComparer.Ordinal);
        var nonEmployee = NonEmployeeCapitalizedWords.Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
        foreach (var employee in employees)
        {
            foreach (var name in new[] { employee.LastName, employee.FirstName })
            {
                var normalized = NormalizeName(name);
                if (normalized.Length == 0)
                {
                    continue;
                }

                known.Add(normalized);
                if (normalized.Length >= 4)
                {
                    nameStems.Add(normalized);
                    nameStems.Add(normalized[..^1]);
                }
            }

            foreach (
                var part in employee.Position.Split(
                    [' ', '-'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                )
            )
            {
                var normalized = NormalizeName(part);
                if (normalized.Length > 0)
                {
                    known.Add(normalized);
                }
            }
        }

        bool IsKnown(string rawToken)
        {
            var token = NormalizeName(rawToken);
            return token.Length < 3
                || known.Contains(token)
                || nameStems.Any(stem => stem.Length >= 3 && token.StartsWith(stem, StringComparison.Ordinal))
                || nonEmployee.Contains(token)
                || MonthOrWeekdayRegex.IsMatch(token);
        }

        var matches = Regex.Matches(instruction, @"\b\p{Lu}[\p{L}'’-]+\b", RegexOptions.CultureInvariant);
        var mentioned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < matches.Count; index++)
        {
            var match = matches[index];
            var token = match.Value.Trim();
            if (IsKnown(token))
            {
                continue;
            }

            var paired = false;
            for (
                var neighborIndex = Math.Max(0, index - 1);
                neighborIndex <= Math.Min(matches.Count - 1, index + 1);
                neighborIndex++
            )
            {
                if (neighborIndex == index)
                {
                    continue;
                }

                var neighbor = matches[neighborIndex];
                var left = match.Index < neighbor.Index ? match : neighbor;
                var right = match.Index < neighbor.Index ? neighbor : match;
                var between = instruction[(left.Index + left.Length)..right.Index];
                if (between.Length is > 0 and <= 2 && string.IsNullOrWhiteSpace(between) && !IsKnown(neighbor.Value))
                {
                    paired = true;
                    break;
                }
            }

            if (paired && mentioned.Add(token))
            {
                addClarification("unknown_employee", token, null);
            }
        }
    }

    private static bool ContainsWishWord(string segment)
    {
        return ContainsAny(segment, "хоч", "просит", "просить", "просити", "предпочита", "желательн")
            || System.Text.RegularExpressions.Regex.IsMatch(
                segment,
                @"\b(wants?|prefers?|asks?)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );
    }

    private static bool ContainsAny(string text, params string[] values)
    {
        return values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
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
                if (!TryConvertHours(minValue, 31 * 1440, out var minutes))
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
                if (!TryConvertHours(maxValue, 31 * 1440, out var minutes))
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
                if (!TryConvertHours(minValue, 1440, out var minutes))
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
                if (!TryConvertHours(maxValue, 1440, out var minutes))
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

        var preference = new EmployeePreference(employee.Id, type, date, startMinute, priority);
        if (!preferences.Contains(preference))
        {
            preferences.Add(preference);
        }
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

        var allEmployees = IsAllEmployeesReference(raw.Employee);
        IReadOnlyList<Employee> targets;
        if (allEmployees)
        {
            targets = employees;
        }
        else
        {
            var employee = ResolveEmployee(raw.Employee, employees, out var candidates);
            if (employee is null)
            {
                AddEmployeeClarification(raw.Employee, candidates, addClarification);
                return;
            }

            targets = [employee];
        }

        if (targets.Count == 0)
        {
            return;
        }

        var targetLabel = allEmployees
            ? raw.Employee?.Trim() is { Length: > 0 } label
                ? label
                : AllEmployeesCycleReference
            : targets[0].DisplayName;
        if (
            raw.WorkDays is not int workDays
            || raw.OffDays is not int offDays
            || workDays is < 1 or > 14
            || offDays is < 1 or > 14
        )
        {
            addClarification("invalid_cycle", "days:" + targetLabel, null);
            return;
        }

        var anchor = periodStart;
        if (!string.IsNullOrWhiteSpace(raw.AnchorDate))
        {
            if (!TryParseDate(raw.AnchorDate, out anchor) || anchor < periodStart || anchor > periodEnd)
            {
                addClarification("invalid_cycle", "anchor:" + targetLabel, null);
                return;
            }
        }

        foreach (var employee in targets)
        {
            if (cycles.Any(cycle => cycle.EmployeeId == employee.Id))
            {
                addClarification("invalid_cycle", "duplicate:" + employee.DisplayName, null);
                continue;
            }

            cycles.Add(new CycleRule(employee.Id, workDays, offDays, anchor));
        }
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
}
