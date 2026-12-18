using System.Globalization;
using System.Text;
using System.Text.Json;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

internal static class AiFormatter
{
    public static string ModelStatusText(InferenceEngineStatus status, LocalizationService localization)
    {
        return status.State switch
        {
            InferenceEngineState.NotConfigured => localization["AiModelStatusNotConfigured"],
            InferenceEngineState.NotLoaded => localization["AiModelStatusNotLoaded"],
            InferenceEngineState.Loading => localization.Format("AiModelStatusLoadingFormat", status.Backend ?? "CPU"),
            InferenceEngineState.WarmingUp => localization.Format(
                "AiModelStatusWarmingUpFormat",
                status.Backend ?? "CPU"
            ),
            InferenceEngineState.Ready => localization.Format("AiModelStatusReadyFormat", status.Backend ?? "CPU"),
            _ => localization.Format("AiModelStatusFailedFormat", DescribeModelFailure(status.Detail, localization)),
        };
    }

    public static string DescribeModelFailure(string? detail, LocalizationService localization)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return localization["AiFailureDetailUnknown"];
        }

        return detail switch
        {
            "model_file_missing" => localization["AiFailureDetailModelFileMissing"],
            "out_of_memory" => localization["AiFailureDetailOutOfMemory"],
            "native_load_failed" => localization["AiFailureDetailNativeLoadFailed"],
            "warmup_failed" => localization["AiFailureDetailWarmupFailed"],
            _ => detail,
        };
    }

    public static string DescribeError(Exception exception, LocalizationService localization)
    {
        if (exception is AiInferenceException inferenceException)
        {
            var detail = inferenceException.Detail ?? string.Empty;
            return inferenceException.Code switch
            {
                AiInferenceErrorCode.ModelNotConfigured => localization["AiErrorModelNotConfigured"],
                AiInferenceErrorCode.ModelNotFound => localization.Format("AiErrorModelNotFoundFormat", detail),
                AiInferenceErrorCode.OutOfMemory => localization["AiErrorOutOfMemory"],
                AiInferenceErrorCode.ContextOverflow => localization["AiErrorContextOverflow"],
                AiInferenceErrorCode.NativeLoadFailed => localization.Format("AiErrorNativeLoadFailedFormat", detail),
                AiInferenceErrorCode.ModelLoadFailed => localization.Format("AiErrorModelLoadFailedFormat", detail),
                AiInferenceErrorCode.GenerationFailed when detail == "timeout" => localization["AiErrorTimeout"],
                _ => localization.Format("AiErrorGenerationFailedFormat", detail),
            };
        }

        if (exception is DocumentOperationException or Rosterithm.Application.Settings.SettingsValidationException)
        {
            return UiErrorMapper.Describe(exception, localization);
        }

        return UiErrorMapper.Describe(exception, localization);
    }

    public static string ClarificationText(AiClarification clarification, LocalizationService localization)
    {
        var detail = clarification.Detail ?? string.Empty;
        return clarification.Code switch
        {
            "empty_text" => localization["AiErrorEmptyText"],
            "text_too_long" => localization.Format("AiClarifyTextTooLongFormat", AiTextPolicy.MaxTextLength),
            "no_employees" => localization["AiClarifyNoEmployees"],
            "model" => detail.Length > 0 ? detail : localization["AiClarifyModelFallback"],
            "model_timeout" => localization["AiClarifyModelTimeout"],
            "invalid_model_output" => detail.Length > 0
                ? localization.Format("AiClarifyInvalidModelOutputFormat", detail)
                : localization["AiClarifyInvalidModelOutput"],
            "demand_missing" => detail switch
            {
                "days" => localization["AiClarifyDemandMissingDays"],
                "hours" => localization["AiClarifyDemandMissingHours"],
                "staff" => localization["AiClarifyDemandMissingStaff"],
                _ when detail.StartsWith("exception_", StringComparison.Ordinal) => localization.Format(
                    "AiClarifyDemandMissingExceptionFormat",
                    detail["exception_".Length..].Replace(':', ' ')
                ),
                _ => localization["AiClarifyDemandMissing"],
            },
            "invalid_demand" => localization.Format("AiClarifyInvalidDemandFormat", detail),
            "exception_outside_period" => localization.Format("AiClarifyExceptionOutsideFormat", detail),
            "unknown_position" => localization.Format("AiClarifyUnknownPositionFormat", detail),
            "unknown_employee" => localization.Format("AiClarifyUnknownEmployeeFormat", detail),
            "ambiguous_employee" => localization.Format("AiClarifyAmbiguousEmployeeFormat", detail),
            "invalid_rule" => localization.Format("AiClarifyInvalidRuleFormat", detail),
            "invalid_cycle" => localization.Format("AiClarifyInvalidCycleFormat", detail),
            "invalid_joint" => localization.Format("AiClarifyInvalidJointFormat", detail),
            "invalid_preference" => localization.Format("AiClarifyInvalidPreferenceFormat", detail),
            "preference_outside_period" => localization.Format("AiClarifyPreferenceOutsideFormat", detail),
            "invalid_absence" => localization.Format("AiClarifyInvalidAbsenceFormat", detail),
            "absence_outside_period" => localization.Format("AiClarifyAbsenceOutsideFormat", detail),
            "invalid_config" => localization.Format("AiClarifyInvalidConfigFormat", detail),
            "invalid_edit" => localization.Format("AiClarifyInvalidEditFormat", detail),
            "edit_outside_period" => localization.Format("AiClarifyEditOutsidePeriodFormat", detail),
            "invalid_area" => localization.Format("AiClarifyInvalidAreaFormat", detail),
            "area_outside_period" => localization.Format("AiClarifyAreaOutsidePeriodFormat", detail),
            "nothing_to_apply" => localization["AiClarifyNothingToApply"],
            _ => detail.Length > 0
                ? localization.Format("AiClarifyGenericFormat", detail)
                : localization["AiClarifyGeneric"],
        };
    }

    public static string FormatArea(
        RegenerationArea? area,
        int year,
        int month,
        IReadOnlyList<VersionEmployee> roster,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var periodStart = ScheduleValidator.GetPeriodStart(year, month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(year, month).AddDays(-1);
        if (area is null)
        {
            return localization["AiAreaWholeMonth"];
        }

        var allEmployees =
            area.EmployeeIds is null
            || area.EmployeeIds.Count == 0
            || roster.All(employee => area.EmployeeIds.Contains(employee.EmployeeId));
        string employeeText;
        if (allEmployees)
        {
            employeeText = localization["AiAreaAllEmployees"];
        }
        else
        {
            var names = roster
                .Where(employee => area.IncludesEmployee(employee.EmployeeId))
                .OrderBy(employee => employee.SortOrder)
                .Select(employee => employee.DisplayName)
                .ToArray();
            employeeText = localization.Format("AiAreaEmployeesFormat", string.Join(", ", names));
        }

        var from = area.FromDate ?? periodStart;
        var to = area.ToDate ?? periodEnd;
        if (from <= periodStart && to >= periodEnd)
        {
            return employeeText + ", " + localization["AiAreaWholeMonthDates"];
        }

        return localization.Format(
            "AiAreaFormat",
            employeeText,
            localization.Format(
                "AiAreaDatesFormat",
                ScheduleFormatting.FormatDate(from, culture),
                ScheduleFormatting.FormatDate(to, culture)
            )
        );
    }

    public static string FormatContextPreview(ScheduleContextPreview preview, LocalizationService localization)
    {
        return
            preview.HasSource
            && preview.SourceYear is int sourceYear
            && preview.SourceMonth is int sourceMonth
            && preview.SourceVersionNumber is int number
            ? localization.Format(
                "ContextSourceFormat",
                ScheduleFormatting.FormatPeriodTitle(sourceYear, sourceMonth, localization.Culture),
                number
            )
            : localization["ContextEmpty"];
    }

    public static string FormatCommandSummary(
        AiCommandPlan plan,
        ScheduleVersionView source,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var lines = new List<string>
        {
            localization.Format(
                "AiCommandTargetFormat",
                ScheduleFormatting.FormatPeriodTitle(plan.Year, plan.Month, culture),
                source.VersionNumber,
                PeriodItemViewModel.VersionStatusText(
                    new VersionSummary(
                        source.VersionId,
                        source.VersionNumber,
                        source.Status,
                        source.CreatedAtUtc,
                        source.ApprovedAtUtc,
                        source.ApprovedWithViolations,
                        source.ApprovedConflictCount,
                        source.IsProposal,
                        source.CalculationReport is not null,
                        source.ArchivedAtUtc,
                        source.ArchivedReason
                    ),
                    localization
                )
            ),
        };

        if (plan.AssignmentEdits.Count > 0)
        {
            lines.Add(localization["AiCommandEditsTitle"]);
            var names = plan.Roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
            foreach (
                var edit in plan
                    .AssignmentEdits.OrderBy(item => item.Date)
                    .ThenBy(item => NameOf(names, item.EmployeeId))
            )
            {
                var employee = NameOf(names, edit.EmployeeId);
                var date = ScheduleFormatting.FormatDate(edit.Date, culture);
                if (edit.Assignment is null)
                {
                    lines.Add(localization.Format("AiCommandEditClearFormat", employee, date));
                }
                else
                {
                    lines.Add(
                        localization.Format(
                            "AiCommandEditSetFormat",
                            employee,
                            date,
                            AssignmentText(edit.Assignment, localization)
                        )
                    );
                }
            }
        }

        if (plan.RulesChanged)
        {
            lines.Add(localization["AiCommandRulesTitle"]);
            lines.AddRange(DescribeConfigChanges(source.Config, plan.ProposedConfig, localization));
        }

        if (plan.Regenerate || plan.Area is not null)
        {
            lines.Add(localization["AiCommandRegenTitle"]);
            lines.Add(
                "  "
                    + localization.Format(
                        "AiCommandRegenAreaFormat",
                        FormatArea(plan.Area, plan.Year, plan.Month, ToRosterLookup(source, plan), localization)
                    )
            );
        }

        if (plan.AssignmentEdits.Count == 0 && !plan.RulesChanged && !plan.Regenerate)
        {
            lines.Add(localization["AiClarifyNothingToApply"]);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static IReadOnlyList<VersionEmployee> ToRosterLookup(ScheduleVersionView source, AiCommandPlan plan)
    {
        return source.Roster;
    }

    private static IEnumerable<string> DescribeConfigChanges(
        PlanningConfig before,
        PlanningConfig after,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        if (SerializeConfig(before.Demand) != SerializeConfig(after.Demand))
        {
            yield return "  • " + localization["AiChangeDemand"];
            foreach (var line in DescribeDemandDifference(before.Demand, after.Demand, localization))
            {
                yield return "    " + line;
            }
        }

        if (
            before.Rules.MaxConsecutiveDays != after.Rules.MaxConsecutiveDays
            || before.Rules.MaxConsecutivePriority != after.Rules.MaxConsecutivePriority
        )
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeMaxConsecutiveFormat",
                    FormatOptionalRule(
                        before.Rules.MaxConsecutiveDays,
                        before.Rules.MaxConsecutivePriority,
                        localization
                    ),
                    FormatOptionalRule(after.Rules.MaxConsecutiveDays, after.Rules.MaxConsecutivePriority, localization)
                );
        }

        if (
            before.Rules.MinRestMinutes != after.Rules.MinRestMinutes
            || before.Rules.MinRestUnit != after.Rules.MinRestUnit
            || before.Rules.MinRestPriority != after.Rules.MinRestPriority
        )
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeMinRestFormat",
                    before.Rules.MinRestMinutes > 0
                        ? ScheduleFormatting.FormatDuration(before.Rules.MinRestMinutes, localization)
                            + " ("
                            + PriorityText(before.Rules.MinRestPriority, localization)
                            + ")"
                        : "-",
                    after.Rules.MinRestMinutes > 0
                        ? ScheduleFormatting.FormatDuration(after.Rules.MinRestMinutes, localization)
                            + " ("
                            + PriorityText(after.Rules.MinRestPriority, localization)
                            + ")"
                        : "-"
                );
        }

        if (
            before.Rules.MinWorkMinutes != after.Rules.MinWorkMinutes
            || before.Rules.MaxWorkMinutes != after.Rules.MaxWorkMinutes
            || before.Rules.HoursPriority != after.Rules.HoursPriority
        )
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeHoursFormat",
                    DescribeRange(
                        before.Rules.MinWorkMinutes,
                        before.Rules.MaxWorkMinutes,
                        minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                        localization
                    ),
                    DescribeRange(
                        after.Rules.MinWorkMinutes,
                        after.Rules.MaxWorkMinutes,
                        minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                        localization
                    ),
                    PriorityText(after.Rules.HoursPriority, localization)
                );
        }

        if (
            before.Rules.MinWorkDays != after.Rules.MinWorkDays
            || before.Rules.MaxWorkDays != after.Rules.MaxWorkDays
            || before.Rules.DaysPriority != after.Rules.DaysPriority
        )
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeDaysFormat",
                    DescribeRange(
                        before.Rules.MinWorkDays,
                        before.Rules.MaxWorkDays,
                        days => days.ToString(culture),
                        localization
                    ),
                    DescribeRange(
                        after.Rules.MinWorkDays,
                        after.Rules.MaxWorkDays,
                        days => days.ToString(culture),
                        localization
                    ),
                    PriorityText(after.Rules.DaysPriority, localization)
                );
        }

        if (before.FairnessWeights != after.FairnessWeights)
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeFairnessFormat",
                    DescribeFairness(before.FairnessWeights, localization),
                    DescribeFairness(after.FairnessWeights, localization)
                );
        }

        if (after.Preferences.Count != before.Preferences.Count)
        {
            var names = new List<string>();
            for (var index = before.Preferences.Count; index < after.Preferences.Count; index++)
            {
                var preference = after.Preferences[index];
                var description = preference.Type switch
                {
                    PreferenceType.DayOffOnDate => localization.Format(
                        "AiPrefDayOffFormat",
                        preference.Date is DateOnly date ? ScheduleFormatting.FormatDate(date, culture) : string.Empty
                    ),
                    PreferenceType.LatestStart => localization.Format(
                        "AiPrefLatestStartFormat",
                        FormatDayTime(preference.StartMinute ?? 0)
                    ),
                    _ => localization["AiPrefAvoidNight"],
                };
                names.Add(description + " (" + PriorityText(preference.Priority, localization) + ")");
            }

            if (names.Count > 0)
            {
                yield return "  • " + localization.Format("AiChangePreferencesAddedFormat", string.Join("; ", names));
            }
        }
    }

    private static IEnumerable<string> DescribeDemandDifference(
        DemandConfig before,
        DemandConfig after,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var beforePattern = before.Weekdays.Where(item => item.Demand.IsWorking).OrderBy(item => item.Day).ToArray();
        var afterPattern = after.Weekdays.Where(item => item.Demand.IsWorking).OrderBy(item => item.Day).ToArray();
        if (
            !beforePattern
                .Select(item =>
                    (
                        item.Day,
                        item.Demand.StartMinute,
                        item.Demand.EndMinute,
                        item.Demand.MinStaff,
                        item.Demand.MaxStaff
                    )
                )
                .SequenceEqual(
                    afterPattern.Select(item =>
                        (
                            item.Day,
                            item.Demand.StartMinute,
                            item.Demand.EndMinute,
                            item.Demand.MinStaff,
                            item.Demand.MaxStaff
                        )
                    )
                )
        )
        {
            var days = string.Join(", ", afterPattern.Select(item => DayName(item.Day, culture)));
            var sample = afterPattern.FirstOrDefault()?.Demand;
            yield return sample is null
                ? localization["AiDemandNonWorking"]
                : localization.Format(
                    "AiDemandLineFormat",
                    days,
                    FormatDayTime(sample.StartMinute),
                    FormatDayTime(sample.EndMinute),
                    sample.MinStaff,
                    sample.MaxStaff
                );
        }

        foreach (var exception in after.Exceptions)
        {
            var previous = before.Exceptions.FirstOrDefault(item => item.Date == exception.Date);
            if (previous is not null && Equals(previous.Demand, exception.Demand))
            {
                continue;
            }

            var description = exception.Demand.IsWorking
                ? localization.Format(
                    "AiDemandWorkingFormat",
                    FormatDayTime(exception.Demand.StartMinute),
                    FormatDayTime(exception.Demand.EndMinute),
                    exception.Demand.MinStaff,
                    exception.Demand.MaxStaff
                )
                : localization["AiDemandNonWorking"];
            yield return localization.Format(
                "AiDemandExceptionLineFormat",
                ScheduleFormatting.FormatDate(exception.Date, culture),
                description
            );
        }
    }

    private static string FormatOptionalRule(int? value, PriorityLevel priority, LocalizationService localization)
    {
        return value is int number ? $"{number} ({PriorityText(priority, localization)})" : "-";
    }

    private static string DescribeRange(int? min, int? max, Func<int, string> format, LocalizationService localization)
    {
        if (min is int lower && max is int upper)
        {
            return localization.Format("AiRuleRangeFormat", format(lower), format(upper));
        }

        if (min is int onlyMin)
        {
            return localization.Format("AiRuleMinOnlyFormat", format(onlyMin));
        }

        return max is int onlyMax ? localization.Format("AiRuleMaxOnlyFormat", format(onlyMax)) : "-";
    }

    private static string DescribeFairness(FairnessWeights weights, LocalizationService localization)
    {
        return string.Join(
            ", ",
            new[]
            {
                localization["PlanningFairHours"] + "=" + weights.Hours,
                localization["PlanningFairNight"] + "=" + weights.Night,
                localization["PlanningFairWeekend"] + "=" + weights.Weekend,
                localization["PlanningFairTotal"] + "=" + weights.TotalHours,
                localization["PlanningFairChanges"] + "=" + weights.Changes,
            }
        );
    }

    private static string SerializeConfig(PlanningConfig config) => JsonSerializer.Serialize(config);

    private static string SerializeConfig(DemandConfig demand) => JsonSerializer.Serialize(demand);

    private static string AssignmentText(ScheduleAssignment assignment, LocalizationService localization)
    {
        if (assignment.Status != AssignmentStatus.Work)
        {
            return ScheduleFormatting.StatusText(assignment.Status, localization);
        }

        var start = assignment.StartMinute ?? 0;
        var duration = assignment.DurationMinutes ?? 0;
        var end = start + duration;
        var endMinute = end % 1440;
        var nextDay = end >= 1440;
        var range = $"{ScheduleFormatting.FormatTime(start)}-{FormatDayTime(endMinute)}";
        return nextDay ? $"{range} {localization["CellNextDaySuffix"]}" : range;
    }

    public static string FormatSummary(AiInterpretedPlan plan, LocalizationService localization)
    {
        var culture = localization.Culture;
        var config = plan.Config;
        var rosterNames = plan.Roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
        var sb = new StringBuilder();

        sb.AppendLine(
            localization.Format(
                "AiSummaryPeriodFormat",
                ScheduleFormatting.FormatPeriodTitle(plan.Year, plan.Month, culture)
            )
        );

        // Demand
        sb.AppendLine(localization["AiSummaryDemandTitle"]);
        foreach (var weekday in config.Demand.Weekdays.Where(item => item.Demand.IsWorking).OrderBy(item => item.Day))
        {
            sb.Append("  ")
                .AppendLine(
                    localization.Format(
                        "AiDemandLineFormat",
                        DayName(weekday.Day, culture),
                        FormatDayTime(weekday.Demand.StartMinute),
                        FormatDayTime(weekday.Demand.EndMinute),
                        weekday.Demand.MinStaff,
                        weekday.Demand.MaxStaff
                    )
                );
        }

        var nonWorkingDays = config
            .Demand.Weekdays.Where(item => !item.Demand.IsWorking)
            .OrderBy(item => item.Day)
            .Select(item => DayName(item.Day, culture))
            .ToArray();
        if (nonWorkingDays.Length > 0)
        {
            sb.Append("  ")
                .AppendLine(localization.Format("AiDemandNonWorkingFormat", string.Join(", ", nonWorkingDays)));
        }

        foreach (var exception in config.Demand.Exceptions.OrderBy(item => item.Date))
        {
            var description = exception.Demand.IsWorking
                ? localization.Format(
                    "AiDemandWorkingFormat",
                    FormatDayTime(exception.Demand.StartMinute),
                    FormatDayTime(exception.Demand.EndMinute),
                    exception.Demand.MinStaff,
                    exception.Demand.MaxStaff
                )
                : localization["AiDemandNonWorking"];
            sb.Append("  ")
                .AppendLine(
                    localization.Format(
                        "AiDemandExceptionLineFormat",
                        ScheduleFormatting.FormatDate(exception.Date, culture),
                        description
                    )
                );
        }

        if (config.Demand.Positions.Count > 0)
        {
            var positions = string.Join(
                "; ",
                config.Demand.Positions.Select(position =>
                    localization.Format("AiPositionFormat", position.Position, position.Minimum)
                )
            );
            sb.Append("  ").AppendLine(localization.Format("AiSummaryPositionsFormat", positions));
        }

        // Rules
        var rules = config.Rules;
        var hasRules =
            rules.MaxConsecutiveDays is not null
            || rules.MinRestMinutes > 0
            || rules.MinWorkMinutes is not null
            || rules.MaxWorkMinutes is not null
            || rules.MinWorkDays is not null
            || rules.MaxWorkDays is not null;
        if (hasRules)
        {
            sb.AppendLine(localization["AiSummaryRulesTitle"]);
            if (rules.MaxConsecutiveDays is int maxConsecutive)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiRuleMaxConsecutiveFormat",
                            maxConsecutive,
                            PriorityText(rules.MaxConsecutivePriority, localization)
                        )
                    );
            }

            if (rules.MinRestMinutes > 0)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiRuleMinRestFormat",
                            ScheduleFormatting.FormatDuration(rules.MinRestMinutes, localization),
                            PriorityText(rules.MinRestPriority, localization)
                        )
                    );
            }

            if (rules.MinWorkMinutes is not null || rules.MaxWorkMinutes is not null)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiRuleHoursFormat",
                            FormatRange(
                                rules.MinWorkMinutes,
                                rules.MaxWorkMinutes,
                                minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                                localization
                            ),
                            PriorityText(rules.HoursPriority, localization)
                        )
                    );
            }

            if (rules.MinWorkDays is not null || rules.MaxWorkDays is not null)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiRuleDaysFormat",
                            FormatRange(
                                rules.MinWorkDays,
                                rules.MaxWorkDays,
                                days => days.ToString(culture),
                                localization
                            ),
                            PriorityText(rules.DaysPriority, localization)
                        )
                    );
            }
        }

        // Criteria
        var weights = config.FairnessWeights;
        var parts = new List<string>();
        if (weights.Hours > 0)
        {
            parts.Add(localization.Format("AiFairnessPartFormat", localization["PlanningFairHours"], weights.Hours));
        }

        if (weights.Night > 0)
        {
            parts.Add(localization.Format("AiFairnessPartFormat", localization["PlanningFairNight"], weights.Night));
        }

        if (weights.Weekend > 0)
        {
            parts.Add(
                localization.Format("AiFairnessPartFormat", localization["PlanningFairWeekend"], weights.Weekend)
            );
        }

        if (weights.TotalHours > 0)
        {
            parts.Add(
                localization.Format("AiFairnessPartFormat", localization["PlanningFairTotal"], weights.TotalHours)
            );
        }

        sb.AppendLine(
            parts.Count == 0
                ? localization["AiSummaryFairnessDisabled"]
                : localization.Format("AiSummaryFairnessFormat", string.Join("; ", parts))
        );
        sb.AppendLine(localization.Format("AiSummaryTimeLimitFormat", config.TimeLimitSeconds));

        // Absences
        if (plan.Absences.Count > 0)
        {
            sb.AppendLine(localization["AiSummaryAbsencesTitle"]);
            foreach (var absence in plan.Absences.OrderBy(item => item.From).ThenBy(item => item.EmployeeDisplayName))
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiAbsenceLineFormat",
                            absence.EmployeeDisplayName,
                            ScheduleFormatting.StatusText(absence.Status, localization),
                            ScheduleFormatting.FormatDate(absence.From, culture),
                            ScheduleFormatting.FormatDate(absence.To, culture)
                        )
                    );
            }
        }

        // Preferences
        if (config.Preferences.Count > 0)
        {
            sb.AppendLine(localization["AiSummaryPreferencesTitle"]);
            foreach (var preference in config.Preferences)
            {
                var description = preference.Type switch
                {
                    PreferenceType.DayOffOnDate => localization.Format(
                        "AiPrefDayOffFormat",
                        preference.Date is DateOnly date ? ScheduleFormatting.FormatDate(date, culture) : string.Empty
                    ),
                    PreferenceType.LatestStart => localization.Format(
                        "AiPrefLatestStartFormat",
                        FormatDayTime(preference.StartMinute ?? 0)
                    ),
                    _ => localization["AiPrefAvoidNight"],
                };
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiPrefLineFormat",
                            NameOf(rosterNames, preference.EmployeeId),
                            description,
                            PriorityText(preference.Priority, localization)
                        )
                    );
            }
        }

        // Cycles
        if (config.Cycles.Count > 0)
        {
            sb.AppendLine(localization["AiSummaryCyclesTitle"]);
            foreach (var cycle in config.Cycles)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiCycleLineFormat",
                            NameOf(rosterNames, cycle.EmployeeId),
                            cycle.WorkDays,
                            cycle.OffDays,
                            ScheduleFormatting.FormatDate(cycle.AnchorDate, culture)
                        )
                    );
            }
        }

        // Joint rules
        if (config.JointRules.Count > 0)
        {
            sb.AppendLine(localization["AiSummaryJointTitle"]);
            foreach (var rule in config.JointRules)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiJointLineFormat",
                            NameOf(rosterNames, rule.FirstEmployeeId),
                            NameOf(rosterNames, rule.SecondEmployeeId),
                            localization[rule.Type == JointRuleType.Together ? "AiJointTogether" : "AiJointApart"],
                            PriorityText(rule.Priority, localization)
                        )
                    );
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatRange(int? min, int? max, Func<int, string> format, LocalizationService localization)
    {
        if (min is int lower && max is int upper)
        {
            return localization.Format("AiRuleRangeFormat", format(lower), format(upper));
        }

        if (min is int onlyMin)
        {
            return localization.Format("AiRuleMinOnlyFormat", format(onlyMin));
        }

        return max is int onlyMax ? localization.Format("AiRuleMaxOnlyFormat", format(onlyMax)) : string.Empty;
    }

    private static string PriorityText(PriorityLevel priority, LocalizationService localization)
    {
        return localization[
            priority switch
            {
                PriorityLevel.Mandatory => "PlanningPriorityMandatory",
                PriorityLevel.High => "PlanningPriorityHigh",
                PriorityLevel.Medium => "PlanningPriorityMedium",
                _ => "PlanningPriorityLow",
            }
        ];
    }

    private static string DayName(DayOfWeek day, CultureInfo culture)
    {
        var name = culture.DateTimeFormat.GetDayName(day);
        return name.Length == 0 ? name : char.ToUpper(name[0], culture) + name[1..];
    }

    private static string FormatDayTime(int minuteOfDay)
    {
        return minuteOfDay >= 1440 ? "24:00" : ScheduleFormatting.FormatTime(minuteOfDay);
    }

    private static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid id)
    {
        return names.TryGetValue(id, out var name) ? name : id.ToString("D");
    }
}
