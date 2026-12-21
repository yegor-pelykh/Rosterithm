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

internal enum AiFormatKind
{
    Generation,
    Command,
}

internal sealed record AiFormatContext(
    AiFormatKind Kind,
    string PeriodTitle,
    IReadOnlyList<string> RosterNames,
    IReadOnlyList<string> Positions
);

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
            _ => localization["AiFailureDetailUnknown"],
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
                _ => localization["AiErrorGenerationFailed"],
            };
        }

        if (exception is DocumentOperationException or Rosterithm.Application.Settings.SettingsValidationException)
        {
            return UiErrorMapper.Describe(exception, localization);
        }

        return UiErrorMapper.Describe(exception, localization);
    }

    public static string ClarificationText(
        AiClarification clarification,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        var code = clarification.Code ?? string.Empty;
        var detail = (clarification.Detail ?? string.Empty).Trim();
        var (prefix, value) = SplitDetail(detail);
        var options = clarification.ChoiceOptions;
        return code switch
        {
            "empty_text" => Compose(
                localization,
                localization["AiClarifyEmptyTextTitle"],
                string.Empty,
                localization[
                    context.Kind == AiFormatKind.Command
                        ? "AiClarifyEmptyCommandAction"
                        : "AiClarifyEmptyGenerationAction"
                ]
            ),
            "text_too_long" => Compose(
                localization,
                localization["AiClarifyTextTooLongTitle"],
                string.Empty,
                localization.Format("AiClarifyTooLongActionFormat", AiTextPolicy.MaxTextLength)
            ),
            "no_employees" => Compose(
                localization,
                localization[
                    context.Kind == AiFormatKind.Command
                        ? "AiClarifyNoEmployeesCommandTitle"
                        : "AiClarifyNoEmployeesTitle"
                ],
                string.Empty,
                localization[
                    context.Kind == AiFormatKind.Command
                        ? "AiClarifyNoEmployeesCommandAction"
                        : "AiClarifyNoEmployeesGenerationAction"
                ]
            ),
            "model" => Compose(
                localization,
                localization["AiClarifyModelTitle"],
                detail,
                localization["AiClarifyModelAction"]
            ),
            "model_timeout" => Compose(
                localization,
                localization["AiClarifyModelTimeoutTitle"],
                string.Empty,
                localization["AiClarifyModelTimeoutAction"]
            ),
            "invalid_model_output" => Compose(
                localization,
                localization["AiClarifyInvalidModelOutputTitle"],
                string.Empty,
                localization["AiClarifyInvalidModelOutputAction"]
            ),
            "demand_missing" => FormatDemandMissing(prefix, value, localization),
            "invalid_demand" => FormatInvalidDemand(prefix, value, localization, context),
            "exception_outside_period" => Compose(
                localization,
                localization["AiClarifyOutsidePeriodTitle"],
                localization.Format(
                    "AiClarifyOutsidePeriodDetailFormat",
                    FormatDetailDate(detail, localization),
                    context.PeriodTitle
                ),
                OutsidePeriodAction(localization)
            ),
            "unknown_position" => Compose(
                localization,
                localization["AiClarifyUnknownPositionTitle"],
                localization.Format("AiClarifyUnknownPositionDetailFormat", value.Length > 0 ? value : detail),
                context.Positions.Count > 0
                    ? localization.Format(
                        "AiClarifyUnknownPositionActionWithListFormat",
                        string.Join(", ", context.Positions)
                    )
                    : localization["AiClarifyUnknownPositionAction"]
            ),
            "unknown_employee" => FormatUnknownEmployee(detail, options, localization, context),
            "ambiguous_employee" => FormatAmbiguousEmployee(detail, options, localization),
            "invalid_rule" => FormatInvalidRule(prefix, value, localization),
            "invalid_night_window" => Compose(
                localization,
                localization["AiClarifyInvalidNightWindowTitle"],
                localization["AiClarifyInvalidNightWindowDetail"],
                localization["AiClarifyInvalidNightWindowAction"]
            ),
            "invalid_cycle" => FormatInvalidCycle(prefix, value, detail, localization),
            "invalid_joint" => FormatInvalidJoint(prefix, value, detail, localization),
            "invalid_preference" => FormatInvalidPreference(prefix, value, detail, localization, context),
            "preference_outside_period" => FormatNamedDateOutside(
                detail,
                localization,
                context,
                "AiClarifyPreferenceOutsideTitle",
                "AiClarifyPreferenceOutsideDetailFormat"
            ),
            "invalid_absence" => FormatInvalidAbsence(prefix, value, detail, localization, context),
            "absence_outside_period" => FormatRangeOutside(
                detail,
                localization,
                context,
                "AiClarifyAbsenceOutsideTitle",
                "AiClarifyAbsenceOutsideDetailFormat",
                "AiClarifyAbsenceOutsideNamedDetailFormat"
            ),
            "invalid_config" => FormatInvalidConfig(detail, localization),
            "invalid_edit" => FormatInvalidEdit(prefix, value, localization, context),
            "edit_outside_availability" => FormatEditOutsideAvailability(detail, localization),
            "edit_outside_period" => FormatRangeOutside(
                detail,
                localization,
                context,
                "AiClarifyEditOutsideTitle",
                "AiClarifyEditOutsideDetailFormat"
            ),
            "invalid_area" => Compose(
                localization,
                localization["AiClarifyInvalidAreaTitle"],
                localization["AiClarifyInvalidAreaDetail"],
                localization.Format("AiClarifyInvalidAreaActionFormat", context.PeriodTitle)
            ),
            "area_outside_period" => FormatRangeOutside(
                detail,
                localization,
                context,
                "AiClarifyAreaOutsideTitle",
                "AiClarifyAreaOutsideDetailFormat"
            ),
            "nothing_to_apply" => Compose(
                localization,
                localization["AiClarifyNothingToApplyTitle"],
                string.Empty,
                localization["AiClarifyNothingToApplyAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyUnknownTitle"],
                string.Empty,
                localization["AiClarifyUnknownAction"]
            ),
        };
    }

    private static string Compose(LocalizationService localization, string title, string detail, string action)
    {
        return string.IsNullOrWhiteSpace(detail)
            ? localization.Format("AiIssueTwoPartFormat", title, action)
            : localization.Format("AiIssueThreePartFormat", title, detail, action);
    }

    private static (string Prefix, string Value) SplitDetail(string detail)
    {
        if (string.IsNullOrEmpty(detail))
        {
            return (string.Empty, string.Empty);
        }

        var index = detail.IndexOf(':');
        return index < 0 ? (detail, string.Empty) : (detail[..index], detail[(index + 1)..]);
    }

    private static string FormatDetailDate(string value, LocalizationService localization)
    {
        if (TryParseDate(value, out var date))
        {
            return ScheduleFormatting.FormatDate(date, localization.Culture);
        }

        return value;
    }

    private static bool TryParseDate(string text, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        string[] formats = ["yyyy-MM-dd", "yyyy-M-d", "dd.MM.yyyy", "d.M.yyyy", "dd/MM/yyyy", "d/M/yyyy"];
        return DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string FormatDateValue(string value, LocalizationService localization)
    {
        return value.Length == 0 ? localization["AiDateUnknownPlaceholder"] : FormatDetailDate(value, localization);
    }

    private static string OutsidePeriodAction(LocalizationService localization)
    {
        return localization["AiClarifyOutsidePeriodAction"];
    }

    private static string FormatDemandMissing(string prefix, string value, LocalizationService localization)
    {
        return prefix switch
        {
            "days" => Compose(
                localization,
                localization["AiClarifyDemandMissingDaysTitle"],
                string.Empty,
                localization["AiClarifyDemandMissingDaysAction"]
            ),
            "hours" => Compose(
                localization,
                localization["AiClarifyDemandMissingHoursTitle"],
                string.Empty,
                localization["AiClarifyDemandMissingHoursAction"]
            ),
            "staff" => Compose(
                localization,
                localization["AiClarifyDemandMissingStaffTitle"],
                string.Empty,
                localization["AiClarifyDemandMissingStaffAction"]
            ),
            "exception_working" => Compose(
                localization,
                localization["AiClarifyDemandMissingExceptionTitle"],
                string.Empty,
                localization.Format("AiClarifyDemandMissingExceptionActionFormat", FormatDateValue(value, localization))
            ),
            _ => Compose(
                localization,
                localization["AiClarifyDemandMissingTitle"],
                string.Empty,
                localization["AiClarifyDemandMissingAction"]
            ),
        };
    }

    private static string FormatInvalidDemand(
        string prefix,
        string value,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        var date = FormatDateValue(value, localization);
        return prefix switch
        {
            "day" => Compose(
                localization,
                localization["AiClarifyInvalidDemandDayTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidDemandValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidDemandDayAction"]
            ),
            "hours" => Compose(
                localization,
                localization["AiClarifyInvalidDemandHoursTitle"],
                localization["AiClarifyInvalidDemandHoursDetail"],
                localization["AiClarifyInvalidDemandHoursAction"]
            ),
            "staff" => Compose(
                localization,
                localization["AiClarifyInvalidDemandStaffTitle"],
                localization["AiClarifyInvalidDemandStaffDetail"],
                localization["AiClarifyInvalidDemandStaffAction"]
            ),
            "exception_date" => Compose(
                localization,
                localization["AiClarifyInvalidDemandExceptionDateTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidDemandValueDetailFormat", value) : string.Empty,
                localization.Format("AiClarifyDemandDateActionFormat", context.PeriodTitle)
            ),
            "exception_hours" or "exception_staff" or "exception" => Compose(
                localization,
                localization["AiClarifyInvalidDemandExceptionTitle"],
                localization.Format("AiClarifyDemandExceptionDetailFormat", date),
                localization["AiClarifyInvalidDemandExceptionAction"]
            ),
            "duplicate_date" => Compose(
                localization,
                localization["AiClarifyDuplicateDateTitle"],
                localization.Format("AiClarifyDuplicateDateDetailFormat", date),
                localization["AiClarifyDuplicateDateAction"]
            ),
            "position_minimum" => Compose(
                localization,
                localization["AiClarifyPositionMinimumTitle"],
                value.Length > 0 ? localization.Format("AiClarifyPositionMinimumDetailFormat", value) : string.Empty,
                localization["AiClarifyPositionMinimumAction"]
            ),
            "duplicate_position" => Compose(
                localization,
                localization["AiClarifyDuplicatePositionTitle"],
                value.Length > 0 ? localization.Format("AiClarifyDuplicatePositionDetailFormat", value) : string.Empty,
                localization["AiClarifyDuplicatePositionAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidDemandTitle"],
                localization["AiClarifyInvalidDemandDetail"],
                localization["AiClarifyInvalidDemandAction"]
            ),
        };
    }

    private static string FormatUnknownEmployee(
        string detail,
        IReadOnlyList<string> options,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        var name = detail;
        if (context.Kind == AiFormatKind.Command)
        {
            var detailText =
                context.RosterNames.Count > 0
                    ? localization.Format(
                        "AiClarifyUnknownEmployeeCommandDetailFormat",
                        name,
                        string.Join(", ", context.RosterNames)
                    )
                    : localization.Format("AiClarifyUnknownEmployeeCommandEmptyDetailFormat", name);
            var action = localization["AiClarifyUnknownEmployeeCommandAction"];
            if (options.Count > 0)
            {
                action = localization.Format(
                    "AiClarifyUnknownEmployeeWithOptionsActionFormat",
                    string.Join(", ", options),
                    action
                );
            }

            return Compose(localization, localization["AiClarifyUnknownEmployeeTitle"], detailText, action);
        }

        var generationDetail = localization.Format("AiClarifyUnknownEmployeeDetailFormat", name);
        var generationAction = localization["AiClarifyUnknownEmployeeGenerationAction"];
        if (options.Count > 0)
        {
            generationAction = localization.Format(
                "AiClarifyUnknownEmployeeWithOptionsActionFormat",
                string.Join(", ", options),
                generationAction
            );
        }

        return Compose(localization, localization["AiClarifyUnknownEmployeeTitle"], generationDetail, generationAction);
    }

    private static string FormatAmbiguousEmployee(
        string detail,
        IReadOnlyList<string> options,
        LocalizationService localization
    )
    {
        var action =
            options.Count > 0
                ? localization.Format("AiClarifyAmbiguousEmployeeOptionsActionFormat", string.Join(", ", options))
                : localization["AiClarifyAmbiguousEmployeeAction"];
        return Compose(
            localization,
            localization["AiClarifyAmbiguousEmployeeTitle"],
            localization.Format("AiClarifyEmployeeValueDetailFormat", detail),
            action
        );
    }

    private static string FormatInvalidRule(string prefix, string value, LocalizationService localization)
    {
        return prefix switch
        {
            "maxConsecutiveDays" => Compose(
                localization,
                localization["AiClarifyInvalidRuleConsecutiveTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidRuleConsecutiveAction"]
            ),
            "minRestUnit" => Compose(
                localization,
                localization["AiClarifyInvalidRuleRestUnitTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidRuleRestUnitAction"]
            ),
            "minRest" => Compose(
                localization,
                localization["AiClarifyInvalidRuleMinRestTitle"],
                localization["AiClarifyInvalidRuleMinRestDetail"],
                localization["AiClarifyInvalidRuleMinRestAction"]
            ),
            "hours" => FormatMonthlyHoursRuleError(value, localization),
            "dailyHours" => FormatDailyHoursRuleError(value, localization),
            "days" => FormatDaysRuleError(value, localization),
            "priority" => Compose(
                localization,
                localization["AiClarifyInvalidRulePriorityTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidRulePriorityAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidRuleTitle"],
                string.Empty,
                localization["AiClarifyInvalidRuleAction"]
            ),
        };
    }

    private static string FormatMonthlyHoursRuleError(string value, LocalizationService localization)
    {
        var parts = value.Split('|', StringSplitOptions.None);
        if (parts.Length >= 3 && parts[0] == "max")
        {
            var requested = FormatRuleValue(parts[1], localization);
            var maximum = FormatRuleValue(parts[2], localization);
            if (parts.Length >= 6)
            {
                return Compose(
                    localization,
                    localization["AiClarifyInvalidRuleHoursTitle"],
                    localization.Format(
                        "AiClarifyInvalidRuleHoursExceedsWithDailyDetailFormat",
                        requested,
                        maximum,
                        FormatRuleValue(parts[3], localization),
                        FormatRuleValue(parts[4], localization),
                        parts[5]
                    ),
                    localization["AiClarifyInvalidRuleHoursExceedsWithDailyAction"]
                );
            }

            return Compose(
                localization,
                localization["AiClarifyInvalidRuleHoursTitle"],
                localization.Format("AiClarifyInvalidRuleHoursExceedsDetailFormat", requested, maximum),
                localization["AiClarifyInvalidRuleOptionalAction"]
            );
        }

        if (parts.Length >= 3 && parts[0] == "range")
        {
            return Compose(
                localization,
                localization["AiClarifyInvalidRuleHoursTitle"],
                localization.Format(
                    "AiClarifyInvalidRuleHoursRangeDetailFormat",
                    FormatRuleValue(parts[1], localization),
                    FormatRuleValue(parts[2], localization)
                ),
                localization["AiClarifyInvalidRuleRangeAction"]
            );
        }

        if (parts.Length >= 5 && parts[0] == "daily_conflict")
        {
            return Compose(
                localization,
                localization["AiClarifyInvalidRuleHoursConflictTitle"],
                localization.Format(
                    "AiClarifyInvalidRuleHoursConflictDetailFormat",
                    FormatRuleValue(parts[1], localization),
                    FormatRuleValue(parts[2], localization),
                    FormatRuleValue(parts[3], localization),
                    parts[4]
                ),
                localization["AiClarifyInvalidRuleHoursConflictAction"]
            );
        }

        return Compose(
            localization,
            localization["AiClarifyInvalidRuleHoursTitle"],
            localization["AiClarifyInvalidRuleHoursDetail"],
            localization["AiClarifyInvalidRuleOptionalAction"]
        );
    }

    private static string FormatDailyHoursRuleError(string value, LocalizationService localization)
    {
        var parts = value.Split('|', StringSplitOptions.None);
        if (parts.Length >= 3 && parts[0] == "max")
        {
            return Compose(
                localization,
                localization["AiClarifyInvalidRuleDailyHoursTitle"],
                localization.Format(
                    "AiClarifyInvalidRuleDailyHoursExceedsDetailFormat",
                    FormatRuleValue(parts[1], localization),
                    FormatRuleValue(parts[2], localization)
                ),
                localization["AiClarifyInvalidRuleOptionalAction"]
            );
        }

        if (parts.Length >= 3 && parts[0] == "range")
        {
            return Compose(
                localization,
                localization["AiClarifyInvalidRuleDailyHoursTitle"],
                localization.Format(
                    "AiClarifyInvalidRuleDailyHoursRangeDetailFormat",
                    FormatRuleValue(parts[1], localization),
                    FormatRuleValue(parts[2], localization)
                ),
                localization["AiClarifyInvalidRuleRangeAction"]
            );
        }

        return Compose(
            localization,
            localization["AiClarifyInvalidRuleDailyHoursTitle"],
            localization["AiClarifyInvalidRuleDailyHoursDetail"],
            localization["AiClarifyInvalidRuleOptionalAction"]
        );
    }

    private static string FormatDaysRuleError(string value, LocalizationService localization)
    {
        var parts = value.Split('|', StringSplitOptions.None);
        if (parts.Length >= 3 && parts[0] == "range")
        {
            return Compose(
                localization,
                localization["AiClarifyInvalidRuleDaysTitle"],
                localization.Format(
                    "AiClarifyInvalidRuleDaysRangeDetailFormat",
                    FormatRuleValue(parts[1], localization),
                    FormatRuleValue(parts[2], localization)
                ),
                localization["AiClarifyInvalidRuleRangeAction"]
            );
        }

        return Compose(
            localization,
            localization["AiClarifyInvalidRuleDaysTitle"],
            localization["AiClarifyInvalidRuleDaysDetail"],
            localization["AiClarifyInvalidRuleOptionalAction"]
        );
    }

    private static string FormatRuleValue(string value, LocalizationService localization)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number.ToString("0.##", localization.Culture)
            : value;
    }

    private static string FormatInvalidCycle(
        string prefix,
        string value,
        string detail,
        LocalizationService localization
    )
    {
        var name = value.Length > 0 ? value : detail;
        var detailText = localization.Format("AiClarifyInvalidCycleDetailFormat", name);
        return Compose(
            localization,
            localization["AiClarifyInvalidCycleTitle"],
            detailText,
            localization["AiClarifyInvalidCycleAction"]
        );
    }

    private static string FormatInvalidJoint(
        string prefix,
        string value,
        string detail,
        LocalizationService localization
    )
    {
        var detailText = prefix switch
        {
            "same_employee" => localization["AiClarifyInvalidJointSameEmployeeDetail"],
            "type" => localization.Format("AiClarifyInvalidJointTypeDetailFormat", value),
            "priority" => localization.Format("AiClarifyInvalidJointPriorityDetailFormat", value),
            "duplicate" => localization.Format("AiClarifyInvalidJointDuplicateDetailFormat", value),
            _ => localization["AiClarifyInvalidJointDetail"],
        };
        return Compose(
            localization,
            localization["AiClarifyInvalidJointTitle"],
            detailText,
            localization["AiClarifyInvalidJointAction"]
        );
    }

    private static string FormatInvalidPreference(
        string prefix,
        string value,
        string detail,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        return prefix switch
        {
            "type" => Compose(
                localization,
                localization["AiClarifyInvalidPreferenceTypeTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidPreferenceTypeAction"]
            ),
            "priority" => Compose(
                localization,
                localization["AiClarifyInvalidPreferencePriorityTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidPreferencePriorityAction"]
            ),
            "date" => Compose(
                localization,
                localization["AiClarifyInvalidPreferenceDateTitle"],
                localization.Format("AiClarifyDateInsidePeriodDetailFormat", context.PeriodTitle),
                localization["AiClarifyInvalidPreferenceDateAction"]
            ),
            "time" => Compose(
                localization,
                localization["AiClarifyInvalidPreferenceTimeTitle"],
                localization["AiClarifyInvalidPreferenceTimeDetail"],
                localization["AiClarifyInvalidPreferenceTimeAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidPreferenceTitle"],
                string.Empty,
                localization["AiClarifyInvalidPreferenceAction"]
            ),
        };
    }

    private static string FormatInvalidAbsence(
        string prefix,
        string value,
        string detail,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        return prefix switch
        {
            "status" => Compose(
                localization,
                localization["AiClarifyInvalidAbsenceStatusTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidAbsenceStatusAction"]
            ),
            "dates" => Compose(
                localization,
                localization["AiClarifyInvalidAbsenceDatesTitle"],
                localization.Format("AiClarifyInvalidAbsenceEmployeeDetailFormat", value.Length > 0 ? value : detail),
                localization.Format("AiClarifyAbsenceDatesActionFormat", context.PeriodTitle)
            ),
            "reversed_dates" => Compose(
                localization,
                localization["AiClarifyInvalidAbsenceReversedTitle"],
                localization.Format("AiClarifyInvalidAbsenceEmployeeDetailFormat", value.Length > 0 ? value : detail),
                localization["AiClarifyInvalidAbsenceReversedAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidAbsenceTitle"],
                string.Empty,
                localization["AiClarifyInvalidAbsenceAction"]
            ),
        };
    }

    private static string FormatNamedDateOutside(
        string detail,
        LocalizationService localization,
        AiFormatContext context,
        string titleKey,
        string detailKey
    )
    {
        var separator = detail.IndexOf(':');
        var name = separator > 0 ? detail[..separator].Trim() : detail;
        var dateText = separator > 0 ? detail[(separator + 1)..].Trim() : string.Empty;
        return Compose(
            localization,
            localization[titleKey],
            localization.Format(detailKey, name, FormatDateValue(dateText, localization), context.PeriodTitle),
            OutsidePeriodAction(localization)
        );
    }

    private static string FormatRangeOutside(
        string detail,
        LocalizationService localization,
        AiFormatContext context,
        string titleKey,
        string detailKey,
        string? namedDetailKey = null
    )
    {
        var separator = detail.IndexOf(':');
        var name = separator > 0 ? detail[..separator].Trim() : string.Empty;
        var range = separator > 0 ? detail[(separator + 1)..].Trim() : detail;
        var rangeParts = range.Split("..", StringSplitOptions.None);
        var from = FormatDateValue(rangeParts.Length > 0 ? rangeParts[0] : string.Empty, localization);
        var to = FormatDateValue(rangeParts.Length > 1 ? rangeParts[1] : rangeParts[0], localization);
        var detailText =
            name.Length > 0 && namedDetailKey is not null
                ? localization.Format(namedDetailKey, name, from, to, context.PeriodTitle)
                : localization.Format(detailKey, from, to, context.PeriodTitle);
        return Compose(localization, localization[titleKey], detailText, OutsidePeriodAction(localization));
    }

    private static string FormatInvalidConfig(string detail, LocalizationService localization)
    {
        return detail switch
        {
            "DemandNotConfigured" => Compose(
                localization,
                localization["AiClarifyInvalidConfigDemandTitle"],
                localization["AiClarifyInvalidConfigDemandDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidDemandDay" => Compose(
                localization,
                localization["AiClarifyInvalidConfigDemandDayTitle"],
                localization["AiClarifyInvalidConfigDemandDayDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidPositionRequirement" => Compose(
                localization,
                localization["AiClarifyInvalidConfigPositionTitle"],
                localization["AiClarifyInvalidConfigPositionDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidNumericRules" => Compose(
                localization,
                localization["AiClarifyInvalidConfigRulesTitle"],
                localization["AiClarifyInvalidConfigRulesDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidNightWindow" => Compose(
                localization,
                localization["AiClarifyInvalidNightWindowTitle"],
                localization["AiClarifyInvalidNightWindowDetail"],
                localization["AiClarifyInvalidConfigSettingsAction"]
            ),
            "InvalidCycle" => Compose(
                localization,
                localization["AiClarifyInvalidConfigCycleTitle"],
                localization["AiClarifyInvalidConfigCycleDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidJointRule" => Compose(
                localization,
                localization["AiClarifyInvalidConfigJointTitle"],
                localization["AiClarifyInvalidConfigJointDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidPreference" => Compose(
                localization,
                localization["AiClarifyInvalidConfigPreferenceTitle"],
                localization["AiClarifyInvalidConfigPreferenceDetail"],
                localization["AiClarifyInvalidConfigAction"]
            ),
            "InvalidPriorityWeights" => Compose(
                localization,
                localization["AiClarifyInvalidConfigPriorityWeightsTitle"],
                localization["AiClarifyInvalidConfigPriorityWeightsDetail"],
                localization["AiClarifyInvalidConfigSettingsAction"]
            ),
            "InvalidFairnessWeights" => Compose(
                localization,
                localization["AiClarifyInvalidConfigFairnessWeightsTitle"],
                localization["AiClarifyInvalidConfigFairnessWeightsDetail"],
                localization["AiClarifyInvalidConfigSettingsAction"]
            ),
            "InvalidTimeLimit" => Compose(
                localization,
                localization["AiClarifyInvalidConfigTimeLimitTitle"],
                localization["AiClarifyInvalidConfigTimeLimitDetail"],
                localization["AiClarifyInvalidConfigSettingsAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidConfigTitle"],
                localization["AiClarifyInvalidConfigGenericDetail"],
                localization["AiClarifyInvalidConfigSettingsAction"]
            ),
        };
    }

    private static string FormatEditOutsideAvailability(string detail, LocalizationService localization)
    {
        var separator = detail.IndexOf(':');
        var name = separator > 0 ? detail[..separator].Trim() : detail;
        var range = separator > 0 ? detail[(separator + 1)..].Trim() : string.Empty;
        var rangeParts = range.Split("..", StringSplitOptions.None);
        var from = FormatDateValue(rangeParts.Length > 0 ? rangeParts[0] : string.Empty, localization);
        var to = FormatDateValue(rangeParts.Length > 1 ? rangeParts[1] : rangeParts[0], localization);
        return Compose(
            localization,
            localization["AiClarifyEditOutsideAvailabilityTitle"],
            localization.Format("AiClarifyEditOutsideAvailabilityDetailFormat", name, from, to),
            localization["AiClarifyEditOutsideAvailabilityAction"]
        );
    }

    private static string FormatInvalidEdit(
        string prefix,
        string value,
        LocalizationService localization,
        AiFormatContext context
    )
    {
        return prefix switch
        {
            "date" => Compose(
                localization,
                localization["AiClarifyInvalidEditDateTitle"],
                string.Empty,
                localization.Format("AiClarifyEditDateActionFormat", context.PeriodTitle)
            ),
            "to_date" => Compose(
                localization,
                localization["AiClarifyInvalidEditToDateTitle"],
                string.Empty,
                localization.Format("AiClarifyEditDateRangeActionFormat", context.PeriodTitle)
            ),
            "time" => Compose(
                localization,
                localization["AiClarifyInvalidEditTimeTitle"],
                localization["AiClarifyInvalidEditTimeDetail"],
                localization["AiClarifyInvalidEditTimeAction"]
            ),
            "status" => Compose(
                localization,
                localization["AiClarifyInvalidEditStatusTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidEditStatusAction"]
            ),
            "action" => Compose(
                localization,
                localization["AiClarifyInvalidEditActionTitle"],
                value.Length > 0 ? localization.Format("AiClarifyInvalidRuleValueDetailFormat", value) : string.Empty,
                localization["AiClarifyInvalidEditActionAction"]
            ),
            _ => Compose(
                localization,
                localization["AiClarifyInvalidEditTitle"],
                string.Empty,
                localization["AiClarifyInvalidEditAction"]
            ),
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
            lines.AddRange(DescribeConfigChanges(source.Config, plan.ProposedConfig, plan.Roster, localization));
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
        IReadOnlyList<AiEmployeeRef> roster,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        if (before.NightWindow != after.NightWindow)
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeNightWindowFormat",
                    ScheduleFormatting.FormatTime(before.NightWindow.StartMinute),
                    ScheduleFormatting.FormatTime(before.NightWindow.EndMinute),
                    ScheduleFormatting.FormatTime(after.NightWindow.StartMinute),
                    ScheduleFormatting.FormatTime(after.NightWindow.EndMinute)
                );
        }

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
            before.Rules.MinDailyWorkMinutes != after.Rules.MinDailyWorkMinutes
            || before.Rules.MaxDailyWorkMinutes != after.Rules.MaxDailyWorkMinutes
            || before.Rules.DailyHoursPriority != after.Rules.DailyHoursPriority
        )
        {
            yield return "  • "
                + localization.Format(
                    "AiChangeDailyHoursFormat",
                    DescribeRange(
                        before.Rules.MinDailyWorkMinutes,
                        before.Rules.MaxDailyWorkMinutes,
                        minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                        localization
                    ),
                    DescribeRange(
                        after.Rules.MinDailyWorkMinutes,
                        after.Rules.MaxDailyWorkMinutes,
                        minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                        localization
                    ),
                    PriorityText(after.Rules.DailyHoursPriority, localization)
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

        foreach (var position in after.Demand.Positions)
        {
            var previous = before.Demand.Positions.FirstOrDefault(item =>
                string.Equals(item.Position, position.Position, StringComparison.Ordinal)
            );
            if (previous is not null && previous.Minimum == position.Minimum)
            {
                continue;
            }

            yield return "  • " + localization.Format("AiChangePositionFormat", position.Position, position.Minimum);
        }

        foreach (var position in before.Demand.Positions)
        {
            if (
                !after.Demand.Positions.Any(item =>
                    string.Equals(item.Position, position.Position, StringComparison.Ordinal)
                )
            )
            {
                yield return "  • " + localization.Format("AiChangePositionRemovedFormat", position.Position);
            }
        }

        if (after.Preferences.Count > before.Preferences.Count)
        {
            var preferenceNames = roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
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
                names.Add(
                    NameOf(preferenceNames, preference.EmployeeId)
                        + ": "
                        + description
                        + " ("
                        + PriorityText(preference.Priority, localization)
                        + ")"
                );
            }

            if (names.Count > 0)
            {
                yield return "  • " + localization.Format("AiChangePreferencesAddedFormat", string.Join("; ", names));
            }
        }

        var cycleNames = roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
        foreach (var cycle in after.Cycles)
        {
            var previous = before.Cycles.FirstOrDefault(item => item.EmployeeId == cycle.EmployeeId);
            if (previous is not null && Equals(previous, cycle))
            {
                continue;
            }

            yield return "  • "
                + localization.Format(
                    "AiChangeCycleFormat",
                    cycleNames.GetValueOrDefault(cycle.EmployeeId, cycle.EmployeeId.ToString("D")),
                    cycle.WorkDays,
                    cycle.OffDays,
                    ScheduleFormatting.FormatDate(cycle.AnchorDate, culture)
                );
        }

        foreach (var rule in after.JointRules)
        {
            var previous = before.JointRules.FirstOrDefault(item => SameJointPair(item, rule));
            if (previous is not null && previous.Type == rule.Type && previous.Priority == rule.Priority)
            {
                continue;
            }

            yield return "  • "
                + localization.Format(
                    "AiChangeJointFormat",
                    cycleNames.GetValueOrDefault(rule.FirstEmployeeId, rule.FirstEmployeeId.ToString("D")),
                    cycleNames.GetValueOrDefault(rule.SecondEmployeeId, rule.SecondEmployeeId.ToString("D")),
                    localization[rule.Type == JointRuleType.Together ? "AiJointTogether" : "AiJointApart"],
                    PriorityText(rule.Priority, localization)
                );
        }
    }

    private static bool SameJointPair(JointRule left, JointRule right) =>
        (left.FirstEmployeeId == right.FirstEmployeeId && left.SecondEmployeeId == right.SecondEmployeeId)
        || (left.FirstEmployeeId == right.SecondEmployeeId && left.SecondEmployeeId == right.FirstEmployeeId);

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
        var nextDay = ScheduleTimeRules.CrossesIntoNextDay(start, duration);
        var endMinute = ScheduleTimeRules.GetEndMinuteOfDay(start, duration);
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

        var rules = config.Rules;
        var hasRules =
            rules.MaxConsecutiveDays is not null
            || rules.MinRestMinutes > 0
            || rules.MinWorkMinutes is not null
            || rules.MaxWorkMinutes is not null
            || rules.MinDailyWorkMinutes is not null
            || rules.MaxDailyWorkMinutes is not null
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

            if (rules.MinDailyWorkMinutes is not null || rules.MaxDailyWorkMinutes is not null)
            {
                sb.Append("  ")
                    .AppendLine(
                        localization.Format(
                            "AiRuleDailyHoursFormat",
                            FormatRange(
                                rules.MinDailyWorkMinutes,
                                rules.MaxDailyWorkMinutes,
                                minutes => ScheduleFormatting.FormatDuration(minutes, localization),
                                localization
                            ),
                            PriorityText(rules.DailyHoursPriority, localization)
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

        sb.AppendLine(
            localization.Format(
                "AiSummaryNightWindowFormat",
                ScheduleFormatting.FormatTime(config.NightWindow.StartMinute),
                ScheduleFormatting.FormatTime(config.NightWindow.EndMinute)
            )
        );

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

        if (weights.Changes > 0)
        {
            parts.Add(
                localization.Format("AiFairnessPartFormat", localization["PlanningFairChanges"], weights.Changes)
            );
        }

        sb.AppendLine(
            parts.Count == 0
                ? localization["AiSummaryFairnessDisabled"]
                : localization.Format("AiSummaryFairnessFormat", string.Join("; ", parts))
        );
        sb.AppendLine(localization.Format("AiSummaryTimeLimitFormat", config.TimeLimitSeconds));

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
        return minuteOfDay == 1440 ? "24:00" : ScheduleFormatting.FormatTime(minuteOfDay);
    }

    private static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid id)
    {
        return names.TryGetValue(id, out var name) ? name : id.ToString("D");
    }
}
