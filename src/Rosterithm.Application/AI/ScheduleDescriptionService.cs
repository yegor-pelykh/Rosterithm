using System.Globalization;
using System.Text;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

/// <summary>
/// Builds the deterministic factual part of a full schedule description and coordinates the optional model narrative.
/// The factual part is always available without an AI model.
/// </summary>
public sealed class ScheduleDescriptionService
{
    private readonly DocumentWorkspace _workspace;
    private readonly IScheduleDescriptionWriter _writer;

    public ScheduleDescriptionService(DocumentWorkspace workspace, IScheduleDescriptionWriter writer)
    {
        _workspace = workspace;
        _writer = writer;
    }

    public static string NormalizeLanguage(string? language)
    {
        return (language ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "uk" => "uk",
            "en" => "en",
            _ => "ru",
        };
    }

    public async Task<ScheduleDescriptionDraft> PrepareAsync(
        Guid periodId,
        Guid versionId,
        string language,
        bool includeSaved = true,
        CancellationToken cancellationToken = default
    )
    {
        var normalizedLanguage = NormalizeLanguage(language);
        var view = await _workspace.GetScheduleAsync(periodId, versionId, cancellationToken).ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, versionId.ToString("D"));
        var collectiveName = _workspace.Current?.Collective.Name ?? string.Empty;
        var factual = BuildFactual(view, collectiveName, normalizedLanguage);
        StoredScheduleDescription? saved = null;
        if (includeSaved)
        {
            saved = await _workspace
                .GetLatestScheduleDescriptionAsync(versionId, normalizedLanguage, cancellationToken)
                .ConfigureAwait(false);
        }

        return new ScheduleDescriptionDraft(
            view,
            view.Year,
            view.Month,
            view.PeriodId,
            view.VersionId,
            view.VersionNumber,
            normalizedLanguage,
            factual,
            saved
        );
    }

    public async Task<string> WriteNarrativeAsync(
        string factualText,
        string language,
        CancellationToken cancellationToken = default
    )
    {
        var narrative = await _writer
            .WriteNarrativeAsync(
                new ScheduleDescriptionWriteRequest(NormalizeLanguage(language), factualText),
                cancellationToken
            )
            .ConfigureAwait(false);
        return (narrative ?? string.Empty).Trim();
    }

    public Task SaveAsync(
        Guid versionId,
        string language,
        string factualText,
        string? narrativeText,
        bool modelUsed,
        CancellationToken cancellationToken = default
    )
    {
        return _workspace.SaveScheduleDescriptionAsync(
            versionId,
            NormalizeLanguage(language),
            factualText,
            string.IsNullOrWhiteSpace(narrativeText) ? null : narrativeText.Trim(),
            modelUsed,
            cancellationToken
        );
    }

    public static string ComposeDocument(string factualText, string? narrativeText, string language)
    {
        var lang = NormalizeLanguage(language);
        var narrative = (narrativeText ?? string.Empty).Trim();
        if (narrative.Length == 0)
        {
            return factualText;
        }

        var section = lang switch
        {
            "uk" => "Фактичні дані",
            "en" => "Factual data",
            _ => "Фактические данные",
        };
        return narrative
            + Environment.NewLine
            + Environment.NewLine
            + "--- "
            + section
            + " ---"
            + Environment.NewLine
            + Environment.NewLine
            + factualText;
    }

    public static string BuildFactual(ScheduleVersionView view, string? collectiveName, string language)
    {
        var lang = NormalizeLanguage(language);
        var culture = CultureFor(lang);
        var sb = new StringBuilder();
        var periodTitle = Capitalize(new DateTime(view.Year, view.Month, 1).ToString("MMMM yyyy", culture));

        sb.AppendLine(
            T(lang, "Фактическая сводка по графику", "Фактична зведення за графіком", "Factual schedule summary")
        );
        if (!string.IsNullOrWhiteSpace(collectiveName))
        {
            sb.AppendLine($"{T(lang, "Организация", "Організація", "Organization")}: {collectiveName.Trim()}");
        }

        sb.AppendLine($"{T(lang, "Период", "Період", "Period")}: {periodTitle}");
        sb.AppendLine(
            $"{T(lang, "Версия", "Версія", "Version")}: {view.VersionNumber} ({VersionStatusText(view, lang)})"
        );
        sb.AppendLine(
            $"{T(lang, "Сотрудников в составе", "Працівників у складі", "Employees in roster")}: {view.Roster.Count}"
        );

        var nightStart = FormatTime(view.Parameters.NightStartMinute);
        var nightEnd = FormatTime(view.Parameters.NightEndMinute);
        sb.AppendLine(
            $"{T(lang, "Параметры периода", "Параметри періоду", "Period parameters")}: "
                + $"{T(lang, "макс. смена", "макс. зміна", "max shift")} {view.Parameters.MaxShiftMinutes} {T(lang, "мин", "хв", "min")}; "
                + $"{T(lang, "ночное время", "нічний час", "night time")} {nightStart}-{nightEnd}"
        );
        sb.AppendLine();

        // Context
        sb.AppendLine(
            $"{T(lang, "Контекст предыдущего периода", "Контекст попереднього періоду", "Previous period context")}:"
        );
        if (
            view.ContextVersionId is not null
            && view.ContextSourceYear is int sourceYear
            && view.ContextSourceMonth is int sourceMonth
            && view.ContextSourceVersionNumber is int sourceNumber
        )
        {
            var sourcePeriod = Capitalize(new DateTime(sourceYear, sourceMonth, 1).ToString("MMMM yyyy", culture));
            var state = view.IsContextStale
                ? T(
                    lang,
                    "источник изменён - требуется перепроверка",
                    "джерело змінено - потрібна перевірка",
                    "source changed - recheck required"
                )
                : T(lang, "применён", "застосований", "applied");
            var fingerprint =
                string.IsNullOrWhiteSpace(view.ContextFingerprint) ? "-"
                : view.ContextFingerprint.Length > 12 ? view.ContextFingerprint[..12]
                : view.ContextFingerprint;
            sb.AppendLine(
                $"  {sourcePeriod}, {T(lang, "версия", "версія", "version")} {sourceNumber}; "
                    + $"{T(lang, "состояние", "стан", "state")}: {state}; "
                    + $"{T(lang, "отпечаток", "відбиток", "fingerprint")}: {fingerprint}"
            );
        }
        else if (view.CalculationReport is not null)
        {
            sb.AppendLine(
                "  "
                    + T(
                        lang,
                        "источник отсутствует (предыдущий действующий график не найден); расчёт выполнен без контекста",
                        "джерело відсутнє (попередній чинний графік не знайдено); розрахунок виконано без контексту",
                        "no source (no previous active schedule was found); calculated without context"
                    )
            );
        }
        else
        {
            sb.AppendLine(
                "  "
                    + T(
                        lang,
                        "не сохранён (версия не рассчитывалась)",
                        "не збережений (версія не розраховувалася)",
                        "not stored (version was not calculated)"
                    )
            );
        }

        sb.AppendLine();

        // Employees
        sb.AppendLine(
            $"{T(lang, "Сотрудники и назначения", "Працівники та призначення", "Employees and assignments")}:"
        );
        var periodStart = ScheduleValidator.GetPeriodStart(view.Year, view.Month);
        var days = ScheduleValidator.GetDaysInPeriod(view.Year, view.Month);
        var employeeIndex = 1;
        foreach (var employee in view.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
        {
            sb.AppendLine(
                $"{employeeIndex++}. {employee.DisplayName} - {employee.Position}; "
                    + $"{T(lang, "доступен", "доступний", "available")}: "
                    + $"{FormatDate(employee.AvailableFrom, culture)}-{FormatDate(employee.AvailableTo, culture)}"
            );
            if (view.Metrics.TryGetValue(employee.EmployeeId, out var metrics))
            {
                sb.AppendLine(
                    $"   {T(lang, "Итого", "Разом", "Totals")}: "
                        + $"{T(lang, "рабочих часов", "робочих годин", "work hours")}: {FormatHours(metrics.WorkMinutesInPeriod, lang)}; "
                        + $"{T(lang, "смен", "змін", "shifts")}: {metrics.ShiftCount}; "
                        + $"{T(lang, "ночных часов", "нічних годин", "night hours")}: {FormatHours(metrics.NightMinutesInPeriod, lang)}"
                );
            }

            for (var day = 0; day < days; day++)
            {
                var date = periodStart.AddDays(day);
                if (!view.Assignments.TryGetValue((employee.EmployeeId, date), out var assignment))
                {
                    sb.AppendLine(
                        $"   {FormatDate(date, culture)}: {T(lang, "нет назначения", "немає призначення", "no assignment")}"
                    );
                    continue;
                }

                if (
                    assignment.Status == AssignmentStatus.Work
                    && assignment.StartMinute is int start
                    && assignment.DurationMinutes is int duration
                )
                {
                    sb.AppendLine($"   {FormatDate(date, culture)}: {DescribeWork(start, duration, lang)}");
                }
                else
                {
                    sb.AppendLine($"   {FormatDate(date, culture)}: {StatusText(assignment.Status, lang)}");
                }
            }
        }

        sb.AppendLine();

        // Conflicts
        sb.AppendLine($"{T(lang, "Конфликты графика", "Конфлікти графіка", "Schedule conflicts")}:");
        if (view.Conflicts.Count == 0)
        {
            sb.AppendLine("  " + T(lang, "нет", "немає", "none"));
        }
        else
        {
            var names = view.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);
            foreach (var conflict in view.Conflicts)
            {
                var name = names.GetValueOrDefault(conflict.EmployeeId, conflict.EmployeeId.ToString("D"));
                sb.AppendLine(
                    $"  - {name}, {FormatDate(conflict.Date, culture)}: {DescribeConflict(conflict, lang, culture)}"
                );
            }
        }

        sb.AppendLine();

        // Preferences and other planning rules (the factual configuration snapshot)
        sb.AppendLine($"{T(lang, "Потребность и правила", "Потреба та правила", "Demand and rules")}:");
        AppendConfig(
            sb,
            view,
            lang,
            culture,
            view.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName)
        );

        sb.AppendLine();

        // Calculation report
        sb.AppendLine($"{T(lang, "Отчёт расчёта", "Звіт розрахунку", "Calculation report")}:");
        if (view.CalculationReport is null)
        {
            sb.AppendLine("  " + T(lang, "расчёт не выполнялся", "розрахунок не виконувався", "not calculated"));
        }
        else
        {
            var report = view.CalculationReport;
            sb.AppendLine(
                $"  {T(lang, "статус", "статус", "status")}: {report.Status}; "
                    + $"{T(lang, "цель", "ціль", "objective")}: {report.Objective.ToString("0.##", culture)}; "
                    + $"{T(lang, "граница", "межа", "bound")}: {report.BestBound.ToString("0.##", culture)}; "
                    + $"{T(lang, "время", "час", "wall time")}: {report.WallTimeSeconds.ToString("0.00", CultureInfo.InvariantCulture)} s"
            );
            if (report.Fairness is not null)
            {
                sb.AppendLine(
                    $"  {T(lang, "Разброс", "Розкид", "Spread")}: "
                        + $"{T(lang, "часы", "години", "hours")} {FormatHours(report.Fairness.HoursSpreadMinutes, lang)}, "
                        + $"{T(lang, "ночные", "нічні", "night")} {FormatHours(report.Fairness.NightSpreadMinutes, lang)}, "
                        + $"{T(lang, "выходные", "вихідні", "weekend")} {report.Fairness.WeekendSpreadDays} {T(lang, "дн.", "дн.", "d")}"
                );
            }

            sb.AppendLine(
                $"  {T(lang, "Нарушений обязательных ограничений", "Порушень обов'язкових обмежень", "Hard constraint violations")}: {report.HardViolationCount}"
            );
            if (report.SoftViolations.Count == 0)
            {
                sb.AppendLine(
                    "  "
                        + T(
                            lang,
                            "Невыполненных пожеланий и мягких правил нет.",
                            "Невиконаних побажань і м'яких правил немає.",
                            "No unfulfilled preferences or soft rules."
                        )
                );
            }
            else
            {
                sb.AppendLine(
                    $"  {T(lang, "Невыполненные пожелания и мягкие правила", "Невиконані побажання та м'які правила", "Unfulfilled preferences and soft rules")}:"
                );
                var names = view.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);
                foreach (var violation in report.SoftViolations)
                {
                    sb.AppendLine($"  - {DescribeSoftViolation(violation, names, lang, culture)}");
                }
            }

            if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
            {
                sb.AppendLine($"  {T(lang, "Сообщение", "Повідомлення", "Message")}: {report.ErrorMessage}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendConfig(
        StringBuilder sb,
        ScheduleVersionView view,
        string lang,
        CultureInfo culture,
        IReadOnlyDictionary<Guid, string> names
    )
    {
        var config = view.Config;
        if (config is null)
        {
            sb.AppendLine("  -");
            return;
        }

        foreach (var day in config.Demand.Weekdays.OrderBy(item => item.Day))
        {
            var dayName = culture.DateTimeFormat.GetDayName(day.Day);
            dayName = Capitalize(dayName);
            sb.AppendLine(
                day.Demand.IsWorking
                    ? $"  - {T(lang, "Потребность", "Потреба", "Demand")}, {dayName}: "
                        + $"{FormatTime(day.Demand.StartMinute)}-{FormatTime(day.Demand.EndMinute)}, "
                        + $"{T(lang, "численность", "чисельність", "staff")} {day.Demand.MinStaff}-{day.Demand.MaxStaff}"
                    : $"  - {T(lang, "Потребность", "Потреба", "Demand")}, {dayName}: {T(lang, "нерабочий день", "неробочий день", "non-working day")}"
            );
        }

        foreach (var exception in config.Demand.Exceptions.OrderBy(item => item.Date))
        {
            var description = exception.Demand.IsWorking
                ? $"{FormatTime(exception.Demand.StartMinute)}-{FormatTime(exception.Demand.EndMinute)}, "
                    + $"{T(lang, "численность", "чисельність", "staff")} {exception.Demand.MinStaff}-{exception.Demand.MaxStaff}"
                : T(lang, "нерабочий день", "неробочий день", "non-working day");
            sb.AppendLine(
                $"  - {T(lang, "Исключение", "Виняток", "Exception")}, {FormatDate(exception.Date, culture)}: {description}"
            );
        }

        foreach (var position in config.Demand.Positions)
        {
            sb.AppendLine(
                $"  - {T(lang, "Должность", "Посада", "Position")} «{position.Position}»: {T(lang, "минимум", "мінімум", "minimum")} {position.Minimum}"
            );
        }

        var rules = config.Rules;
        if (rules.MaxConsecutiveDays is int maxConsecutive)
        {
            sb.AppendLine(
                $"  - {T(lang, "Максимум рабочих дней подряд", "Максимум робочих днів поспіль", "Max consecutive work days")}: {maxConsecutive} ({PriorityText(rules.MaxConsecutivePriority, lang)})"
            );
        }

        if (rules.MinRestMinutes > 0)
        {
            var rest =
                rules.MinRestUnit == MinRestUnit.Days
                    ? FormatDays(rules.MinRestMinutes, lang)
                    : FormatHours(rules.MinRestMinutes, lang);
            sb.AppendLine(
                $"  - {T(lang, "Минимальный отдых", "Мінімальний відпочинок", "Minimum rest")}: {rest} ({PriorityText(rules.MinRestPriority, lang)})"
            );
        }

        if (rules.MinWorkMinutes is not null || rules.MaxWorkMinutes is not null)
        {
            sb.AppendLine(
                $"  - {T(lang, "Рабочие часы на сотрудника", "Робочі години на працівника", "Work hours per employee")}: "
                    + $"{RangeText(rules.MinWorkMinutes, rules.MaxWorkMinutes, value => FormatHours(value, lang), lang)} ({PriorityText(rules.HoursPriority, lang)})"
            );
        }

        if (rules.MinWorkDays is not null || rules.MaxWorkDays is not null)
        {
            sb.AppendLine(
                $"  - {T(lang, "Рабочие дни на сотрудника", "Робочі дні на працівника", "Work days per employee")}: "
                    + $"{RangeText(rules.MinWorkDays, rules.MaxWorkDays, value => value.ToString(culture), lang)} ({PriorityText(rules.DaysPriority, lang)})"
            );
        }

        foreach (var cycle in config.Cycles)
        {
            var name = names.GetValueOrDefault(cycle.EmployeeId, cycle.EmployeeId.ToString("D"));
            sb.AppendLine(
                $"  - {T(lang, "Цикл", "Цикл", "Cycle")}, {name}: {cycle.WorkDays}/{cycle.OffDays}, {T(lang, "начало", "початок", "anchor")} {FormatDate(cycle.AnchorDate, culture)}"
            );
        }

        foreach (var joint in config.JointRules)
        {
            var first = names.GetValueOrDefault(joint.FirstEmployeeId, joint.FirstEmployeeId.ToString("D"));
            var second = names.GetValueOrDefault(joint.SecondEmployeeId, joint.SecondEmployeeId.ToString("D"));
            sb.AppendLine(
                $"  - {T(lang, "Совместное правило", "Спільне правило", "Joint rule")}: {first} / {second} - "
                    + $"{(joint.Type == JointRuleType.Together ? T(lang, "вместе", "разом", "together") : T(lang, "порознь", "окремо", "apart"))} ({PriorityText(joint.Priority, lang)})"
            );
        }

        foreach (var preference in config.Preferences)
        {
            var name = names.GetValueOrDefault(preference.EmployeeId, preference.EmployeeId.ToString("D"));
            var text = preference.Type switch
            {
                PreferenceType.DayOffOnDate =>
                    $"{T(lang, "выходной", "вихідний", "day off")} {FormatDate(preference.Date ?? default, culture)}",
                PreferenceType.LatestStart =>
                    $"{T(lang, "начало не позже", "початок не пізніше", "start no later than")} {FormatTime(preference.StartMinute ?? 0)}",
                _ => T(lang, "избегать ночных смен", "уникати нічних змін", "avoid night shifts"),
            };
            sb.AppendLine(
                $"  - {T(lang, "Пожелание", "Побажання", "Preference")}, {name}: {text} ({PriorityText(preference.Priority, lang)})"
            );
        }

        sb.AppendLine(
            $"  - {T(lang, "Веса критериев", "Ваги критеріїв", "Criterion weights")}: "
                + $"{T(lang, "часы", "години", "hours")}={config.FairnessWeights.Hours}, "
                + $"{T(lang, "ночные", "нічні", "night")}={config.FairnessWeights.Night}, "
                + $"{T(lang, "выходные", "вихідні", "weekend")}={config.FairnessWeights.Weekend}, "
                + $"{T(lang, "всего часов", "усього годин", "total hours")}={config.FairnessWeights.TotalHours}, "
                + $"{T(lang, "минимизация изменений", "мінімізація змін", "change minimization")}={config.FairnessWeights.Changes}; "
                + $"{T(lang, "приоритеты", "пріоритети", "priorities")}: "
                + $"{T(lang, "высокий", "високий", "high")}={config.PriorityWeights.High}, "
                + $"{T(lang, "средний", "середній", "medium")}={config.PriorityWeights.Medium}, "
                + $"{T(lang, "низкий", "низький", "low")}={config.PriorityWeights.Low}; "
                + $"{T(lang, "лимит расчёта", "ліміт розрахунку", "time limit")}={config.TimeLimitSeconds} s"
        );
    }

    private static string RangeText(int? min, int? max, Func<int, string> format, string lang)
    {
        if (min is int lower && max is int upper)
        {
            return $"{format(lower)}-{format(upper)}";
        }

        if (min is int onlyMin)
        {
            return $"{T(lang, "не менее", "не менше", "at least")} {format(onlyMin)}";
        }

        return max is int onlyMax
            ? $"{T(lang, "не более", "не більше", "at most")} {format(onlyMax)}"
            : T(lang, "не задано", "не задано", "not set");
    }

    private static string VersionStatusText(ScheduleVersionView view, string lang)
    {
        if (view.Status == ScheduleVersionStatus.Draft)
        {
            return view.IsProposal
                ? T(lang, "предложение расчёта", "пропозиція розрахунку", "calculation proposal")
                : T(lang, "черновик", "чернетка", "draft");
        }

        if (view.Status == ScheduleVersionStatus.Approved)
        {
            return T(lang, "действующий", "чинний", "active");
        }

        return view.IsRejected
            ? T(lang, "отклонённая", "відхилена", "rejected")
            : T(lang, "архивная", "архівна", "archived");
    }

    private static string DescribeWork(int startMinute, int durationMinutes, string lang)
    {
        var endAbsolute = startMinute + durationMinutes;
        var nextDay = endAbsolute >= 1440;
        var endMinute = endAbsolute % 1440;
        var range = $"{FormatTime(startMinute)}-{FormatTime(endMinute)}";
        if (nextDay)
        {
            return $"{range} ({T(lang, "следующий день", "наступний день", "next day")}, {FormatHours(durationMinutes, lang)})";
        }

        return $"{range} ({FormatHours(durationMinutes, lang)})";
    }

    private static string DescribeConflict(ScheduleConflict conflict, string lang, CultureInfo culture)
    {
        return conflict.Code switch
        {
            ScheduleConflictCode.InvalidInterval => T(
                lang,
                "некорректный интервал",
                "некоректний інтервал",
                "invalid interval"
            ),
            ScheduleConflictCode.ExceedsMaxShift => T(
                lang,
                "превышена максимальная длительность смены",
                "перевищено максимальну тривалість зміни",
                "shift exceeds maximum duration"
            ) + $" ({conflict.ValueMinutes ?? 0} > {conflict.LimitMinutes ?? 0} {T(lang, "мин", "хв", "min")})",
            ScheduleConflictCode.UnavailableDate =>
                $"{T(lang, "работа в недоступную дату", "робота в недоступну дату", "work on unavailable date")} {FormatDate(conflict.OtherDate ?? conflict.Date, culture)}",
            ScheduleConflictCode.OverlapsAbsence =>
                $"{T(lang, "пересечение с отсутствием", "перетин із відсутністю", "overlaps absence")} ({StatusText(conflict.OtherStatus ?? AssignmentStatus.DayOff, lang)}, {FormatDate(conflict.OtherDate ?? conflict.Date, culture)})",
            ScheduleConflictCode.OverlappingShifts =>
                $"{T(lang, "пересечение смен", "перетин змін", "overlapping shifts")} ({FormatDate(conflict.OtherDate ?? conflict.Date, culture)})",
            _ => conflict.Code.ToString(),
        };
    }

    private static string DescribeSoftViolation(
        SoftViolation violation,
        IReadOnlyDictionary<Guid, string> names,
        string lang,
        CultureInfo culture
    )
    {
        var employee = violation.EmployeeId is Guid id ? names.GetValueOrDefault(id, id.ToString("D")) : string.Empty;
        var related = violation.RelatedEmployeeId is Guid relatedId
            ? names.GetValueOrDefault(relatedId, relatedId.ToString("D"))
            : string.Empty;
        var date = violation.Date is DateOnly day ? FormatDate(day, culture) : string.Empty;
        return violation.Code switch
        {
            SoftViolationCode.HoursBelowMin =>
                $"{employee}: {T(lang, "рабочих часов меньше минимума", "робочих годин менше мінімуму", "work hours below minimum")} ({FormatHours(violation.Value ?? 0, lang)} < {FormatHours(violation.Limit ?? 0, lang)})",
            SoftViolationCode.HoursAboveMax =>
                $"{employee}: {T(lang, "рабочих часов больше максимума", "робочих годин більше максимуму", "work hours above maximum")} ({FormatHours(violation.Value ?? 0, lang)} > {FormatHours(violation.Limit ?? 0, lang)})",
            SoftViolationCode.WorkDaysBelowMin =>
                $"{employee}: {T(lang, "рабочих дней меньше минимума", "робочих днів менше мінімуму", "work days below minimum")} ({violation.Value ?? 0} < {violation.Limit ?? 0})",
            SoftViolationCode.WorkDaysAboveMax =>
                $"{employee}: {T(lang, "рабочих дней больше максимума", "робочих днів більше максимуму", "work days above maximum")} ({violation.Value ?? 0} > {violation.Limit ?? 0})",
            SoftViolationCode.MaxConsecutiveExceeded =>
                $"{employee}: {T(lang, "превышена серия рабочих дней", "перевищено серію робочих днів", "max consecutive work days exceeded")} ({violation.Value ?? 0} > {violation.Limit ?? 0}, {date})",
            SoftViolationCode.RestBelowMin =>
                $"{employee}: {T(lang, "отдых меньше минимума", "відпочинок менше мінімуму", "rest below minimum")} ({FormatHours(violation.Value ?? 0, lang)} < {FormatHours(violation.Limit ?? 0, lang)}, {date})",
            SoftViolationCode.JointTogetherViolated =>
                $"{T(lang, "не выполнено правило «вместе»", "не виконано правило «разом»", "joint together rule violated")}: {employee} / {related}, {date}",
            SoftViolationCode.JointApartViolated =>
                $"{T(lang, "не выполнено правило «порознь»", "не виконано правило «окремо»", "joint apart rule violated")}: {employee} / {related}, {date}",
            SoftViolationCode.PreferenceDayOff =>
                $"{employee}: {T(lang, "пожелание выходного не выполнено", "побажання вихідного не виконано", "day-off preference not met")}, {date}",
            SoftViolationCode.PreferenceLatestStart =>
                $"{employee}: {T(lang, "начало смены позже пожелания", "початок зміни пізніше побажання", "start later than requested")} ({FormatTime(violation.Value ?? 0)} > {FormatTime(violation.Limit ?? 0)}, {date})",
            SoftViolationCode.PreferenceAvoidNight =>
                $"{employee}: {T(lang, "ночные часы вопреки пожеланию", "нічні години всупереч побажанню", "night hours despite preference")} ({FormatHours(violation.Value ?? 0, lang)})",
            _ => violation.Code.ToString(),
        };
    }

    private static string PriorityText(PriorityLevel priority, string lang) =>
        priority switch
        {
            PriorityLevel.Mandatory => T(lang, "обязательно", "обов'язково", "mandatory"),
            PriorityLevel.High => T(lang, "высокий", "високий", "high"),
            PriorityLevel.Medium => T(lang, "средний", "середній", "medium"),
            _ => T(lang, "низкий", "низький", "low"),
        };

    private static string StatusText(AssignmentStatus status, string lang) =>
        status switch
        {
            AssignmentStatus.Work => T(lang, "работа", "робота", "work"),
            AssignmentStatus.DayOff => T(lang, "выходной", "вихідний", "day off"),
            AssignmentStatus.Vacation => T(lang, "отпуск", "відпустка", "vacation"),
            AssignmentStatus.SickLeave => T(lang, "больничный", "лікарняний", "sick leave"),
            _ => status.ToString(),
        };

    private static string FormatTime(int minute)
    {
        var normalized = ((minute % 1440) + 1440) % 1440;
        return $"{normalized / 60:00}:{normalized % 60:00}";
    }

    private static string FormatDate(DateOnly date, CultureInfo culture) => date.ToString("d", culture);

    private static string FormatHours(int minutes, string lang)
    {
        var hours = minutes / 60d;
        var formatted = hours.ToString("0.##", CultureInfo.InvariantCulture);
        return formatted + " " + T(lang, "ч", "год", "h");
    }

    private static string FormatDays(int minutes, string lang)
    {
        var days = minutes / 1440d;
        var formatted = days.ToString("0.##", CultureInfo.InvariantCulture);
        return formatted + " " + T(lang, "дн.", "дн.", "d");
    }

    private static CultureInfo CultureFor(string lang) =>
        lang switch
        {
            "uk" => new CultureInfo("uk-UA"),
            "en" => new CultureInfo("en-US"),
            _ => new CultureInfo("ru-RU"),
        };

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.InvariantCulture) + text[1..];

    private static string T(string lang, string ru, string uk, string en) =>
        lang switch
        {
            "uk" => uk,
            "en" => en,
            _ => ru,
        };
}
