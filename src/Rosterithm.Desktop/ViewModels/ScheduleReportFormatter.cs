using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record CalculationReportReasonItem(string Text, IReadOnlyList<string> Details);

internal static class ScheduleReportFormatter
{
    public static bool ShouldOfferAiDiagnosis(
        SolverReport report,
        IReadOnlyList<VerificationFinding>? verificationFindings = null
    )
    {
        if (report.Status == OptimizationStatus.Cancelled)
        {
            return false;
        }

        if (report.Status != OptimizationStatus.Optimal)
        {
            return true;
        }

        return report.HardViolationCount > 0
            || report.SoftViolations.Count > 0
            || (verificationFindings?.Count ?? 0) > 0;
    }

    public static IReadOnlyList<CalculationReportReasonItem> FormatFailureReasons(
        SolverReport report,
        LocalizationService localization
    )
    {
        var reasons = report.InfeasibilityReasons ?? [];
        var result = new List<CalculationReportReasonItem>(reasons.Count);
        foreach (var reason in reasons)
        {
            var details = reason.Parameters is { Count: > 0 } parameters
                ? parameters.Select(parameter => FormatInfeasibilityParameter(parameter, localization)).ToArray()
                : [];
            result.Add(new CalculationReportReasonItem(FormatInfeasibilityReason(reason, localization), details));
        }

        return result;
    }

    public static string StatusText(OptimizationStatus status, LocalizationService localization) =>
        status switch
        {
            OptimizationStatus.Optimal => localization["CalculationStatusOptimal"],
            OptimizationStatus.Feasible => localization["CalculationStatusFeasible"],
            OptimizationStatus.Infeasible => localization["CalculationStatusInfeasible"],
            OptimizationStatus.Unknown => localization["CalculationStatusUnknown"],
            OptimizationStatus.Cancelled => localization["CalculationStatusCancelled"],
            _ => localization["CalculationStatusError"],
        };

    public static string FormatSummary(
        SolverReport report,
        IReadOnlyList<VersionEmployee> roster,
        LocalizationService localization
    )
    {
        return FormatSummary(
            report,
            roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName),
            localization
        );
    }

    public static string FormatSummary(
        SolverReport report,
        IReadOnlyDictionary<Guid, string> employeeNames,
        LocalizationService localization
    )
    {
        var lines = new List<string>
        {
            StatusText(report.Status, localization),
            localization.Format("CalculationTimeLineFormat", report.WallTimeSeconds),
        };

        if (report.Fairness is not null)
        {
            lines.Add(FormatFairnessSummary(report.Fairness, localization));
        }

        if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
        {
            lines.Add(report.ErrorMessage);
        }

        if (report.HardViolationCount > 0)
        {
            lines.Add(localization.Format("VerificationFailedFormat", report.HardViolationCount));
        }

        if (report.Status == OptimizationStatus.Infeasible)
        {
            lines.Add(string.Empty);
            lines.Add(localization["CalculationInfeasibleReasonsHeader"]);
            var reasons = report.InfeasibilityReasons ?? [];
            if (reasons.Count == 0)
            {
                lines.Add("- " + localization["CalculationInfeasibleUnknownReason"]);
            }
            else
            {
                foreach (var reason in reasons)
                {
                    lines.Add("- " + FormatInfeasibilityReason(reason, localization));
                    if (reason.Parameters is { Count: > 0 } parameters)
                    {
                        lines.Add("  " + localization["CalculationInfeasibleParametersHeader"]);
                        foreach (var parameter in parameters)
                        {
                            lines.Add("  - " + FormatInfeasibilityParameter(parameter, localization));
                        }
                    }
                }
            }

            return string.Join(Environment.NewLine, lines);
        }

        if (report.Status is OptimizationStatus.Optimal or OptimizationStatus.Feasible)
        {
            lines.Add(string.Empty);
            if (report.SoftViolations.Count == 0)
            {
                lines.Add(localization["CalculationNoSoftViolations"]);
            }
            else
            {
                lines.Add(localization.Format("CalculationSoftViolationsHeaderFormat", report.SoftViolations.Count));
                foreach (var violation in report.SoftViolations)
                {
                    lines.Add("- " + FormatSoftViolation(violation, employeeNames, localization));
                }
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatTechnicalDetails(SolverReport report, LocalizationService localization)
    {
        var culture = localization.Culture;
        var lines = new List<string>
        {
            localization.Format("CalculationTechnicalStatusFormat", report.Status),
            localization.Format("CalculationTechnicalObjectiveFormat", report.Objective.ToString("0.##", culture)),
            localization.Format("CalculationTechnicalBoundFormat", report.BestBound.ToString("0.##", culture)),
            localization.Format("CalculationTechnicalTimeFormat", report.WallTimeSeconds),
            localization.Format("CalculationTechnicalViolationsFormat", report.HardViolationCount),
        };

        if (report.Fairness is not null)
        {
            lines.Add(
                localization.Format(
                    "CalculationFairnessLineFormat",
                    ScheduleFormatting.FormatDuration(report.Fairness.HoursSpreadMinutes, localization),
                    ScheduleFormatting.FormatDuration(report.Fairness.NightSpreadMinutes, localization),
                    report.Fairness.WeekendSpreadDays
                )
            );
        }

        if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
        {
            lines.Add(localization.Format("CalculationTechnicalErrorFormat", report.ErrorMessage));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatFairnessSummary(FairnessSummary fairness, LocalizationService localization)
    {
        if (fairness.HoursSpreadMinutes == 0 && fairness.NightSpreadMinutes == 0 && fairness.WeekendSpreadDays == 0)
        {
            return localization["CalculationFairnessEven"];
        }

        return localization.Format(
            "CalculationFairnessUnevenFormat",
            ScheduleFormatting.FormatDuration(fairness.HoursSpreadMinutes, localization),
            ScheduleFormatting.FormatDuration(fairness.NightSpreadMinutes, localization),
            fairness.WeekendSpreadDays
        );
    }

    private static string FormatInfeasibilityReason(InfeasibilityReason reason, LocalizationService localization)
    {
        var culture = localization.Culture;
        var date = reason.Date is DateOnly day ? ScheduleFormatting.FormatDate(day, culture) : string.Empty;
        return reason.Code switch
        {
            InfeasibilityReasonCode.EmptyRoster => localization["InfeasibleEmptyRoster"],
            InfeasibilityReasonCode.AvailableBelowDemand => localization.Format(
                "InfeasibleAvailableBelowDemandFormat",
                reason.Required ?? 0,
                reason.Actual ?? 0,
                date,
                reason.Count ?? 1
            ),
            InfeasibilityReasonCode.CycleLeavesBelowMinStaff => localization.Format(
                "InfeasibleCycleLeavesBelowMinStaffFormat",
                reason.Actual ?? 0,
                reason.Required ?? 0,
                date,
                reason.Count ?? 1
            ),
            InfeasibilityReasonCode.CycleForcesWorkAboveMaxStaff => localization.Format(
                "InfeasibleCycleForcesWorkAboveMaxStaffFormat",
                reason.Required ?? 0,
                reason.Limit ?? 0,
                date,
                reason.Count ?? 1
            ),
            InfeasibilityReasonCode.CycleRequiresUnavailableWork => localization.Format(
                "InfeasibleCycleRequiresUnavailableWorkFormat",
                reason.Subject ?? string.Empty,
                date,
                reason.Count ?? 1
            ),
            InfeasibilityReasonCode.PositionRequirementExceedsRoster => reason.Date is null
                ? localization.Format(
                    "InfeasiblePositionRequirementRosterFormat",
                    reason.Subject ?? string.Empty,
                    reason.Required ?? 0,
                    reason.Actual ?? 0
                )
                : localization.Format(
                    "InfeasiblePositionRequirementDateFormat",
                    reason.Subject ?? string.Empty,
                    reason.Required ?? 0,
                    reason.Actual ?? 0,
                    date,
                    reason.Count ?? 1
                ),
            InfeasibilityReasonCode.TotalWorkCapacityExceeded => localization.Format(
                "InfeasibleTotalWorkCapacityFormat",
                ScheduleFormatting.FormatDuration(reason.Required ?? 0, localization),
                ScheduleFormatting.FormatDuration(reason.Actual ?? 0, localization)
            ),
            InfeasibilityReasonCode.MinDailyHoursExceedsDemandWindow => localization.Format(
                "InfeasibleMinDailyExceedsDemandFormat",
                ScheduleFormatting.FormatDuration(reason.Required ?? 0, localization),
                ScheduleFormatting.FormatTime(DemandStart(reason)),
                ScheduleFormatting.FormatTime(DemandEnd(reason)),
                ScheduleFormatting.FormatDuration(reason.Actual ?? 0, localization),
                date,
                reason.Count ?? 1
            ),
            InfeasibilityReasonCode.MandatoryMinHoursUnattainable => localization.Format(
                "InfeasibleMandatoryMinHoursUnattainableFormat",
                reason.Subject ?? string.Empty,
                ScheduleFormatting.FormatDuration(reason.Required ?? 0, localization),
                ScheduleFormatting.FormatDuration(reason.Actual ?? 0, localization)
            ),
            InfeasibilityReasonCode.MandatoryMinHoursExceedDemandCapacity => localization.Format(
                "InfeasibleMandatoryMinHoursDemandCapacityFormat",
                ScheduleFormatting.FormatDuration(reason.Required ?? 0, localization),
                ScheduleFormatting.FormatDuration(reason.Actual ?? 0, localization)
            ),
            InfeasibilityReasonCode.MandatoryMinDaysUnattainable => localization.Format(
                "InfeasibleMandatoryMinDaysUnattainableFormat",
                reason.Subject ?? string.Empty,
                reason.Required ?? 0,
                reason.Actual ?? 0
            ),
            InfeasibilityReasonCode.MandatoryMinDaysExceedDemandCapacity => localization.Format(
                "InfeasibleMandatoryMinDaysDemandCapacityFormat",
                reason.Required ?? 0,
                reason.Actual ?? 0
            ),
            InfeasibilityReasonCode.MandatoryMaxDaysInsufficient => localization.Format(
                "InfeasibleMandatoryMaxDaysInsufficientFormat",
                reason.Required ?? 0,
                reason.Limit ?? 0,
                reason.Actual ?? 0
            ),
            InfeasibilityReasonCode.MandatoryMaxConsecutiveConflict => localization.Format(
                "InfeasibleMandatoryMaxConsecutiveFormat",
                date,
                reason.Date2 is DateOnly endDate ? ScheduleFormatting.FormatDate(endDate, culture) : string.Empty,
                reason.Required ?? 0,
                reason.Limit ?? 0,
                reason.Actual ?? 0
            ),
            InfeasibilityReasonCode.FixedAssignmentViolatesRule => FormatFixedAssignmentReason(reason, localization),
            InfeasibilityReasonCode.RelaxationMakesFeasible => FormatRelaxation(reason.Relaxation, localization),
            _ => reason.Code.ToString(),
        };
    }

    private static string FormatRelaxation(InfeasibilityRelaxation? relaxation, LocalizationService localization)
    {
        var key = relaxation switch
        {
            InfeasibilityRelaxation.MandatoryHoursRules => "InfeasibleRelaxMandatoryHoursRules",
            InfeasibilityRelaxation.MandatoryDailyHoursRules => "InfeasibleRelaxMandatoryDailyHoursRules",
            InfeasibilityRelaxation.MandatoryWorkDaysRules => "InfeasibleRelaxMandatoryWorkDaysRules",
            InfeasibilityRelaxation.MandatoryMaxConsecutiveRule => "InfeasibleRelaxMandatoryMaxConsecutiveRule",
            InfeasibilityRelaxation.MandatoryRestRule => "InfeasibleRelaxMandatoryRestRule",
            InfeasibilityRelaxation.JointRules => "InfeasibleRelaxJointRules",
            InfeasibilityRelaxation.Availability => "InfeasibleRelaxAvailability",
            InfeasibilityRelaxation.Cycles => "InfeasibleRelaxCycles",
            InfeasibilityRelaxation.PositionRequirements => "InfeasibleRelaxPositionRequirements",
            InfeasibilityRelaxation.DemandMaxStaff => "InfeasibleRelaxDemandMaxStaff",
            InfeasibilityRelaxation.DemandMinStaff => "InfeasibleRelaxDemandMinStaff",
            InfeasibilityRelaxation.DemandHours => "InfeasibleRelaxDemandHours",
            InfeasibilityRelaxation.FixedArea => "InfeasibleRelaxFixedArea",
            InfeasibilityRelaxation.FixedAbsences => "InfeasibleRelaxFixedAbsences",
            InfeasibilityRelaxation.PreviousContext => "InfeasibleRelaxPreviousContext",
            _ => "CalculationInfeasibleUnknownReason",
        };
        return localization[key];
    }

    private static string FormatFixedAssignmentReason(InfeasibilityReason reason, LocalizationService localization)
    {
        var parameters = reason.Parameters ?? [];
        var ruleText = string.Join(
            "; ",
            parameters
                .Where(parameter => parameter.Code != InfeasibilityParameterCode.FixedAssignment)
                .Select(parameter => FormatInfeasibilityParameter(parameter, localization))
        );
        return reason.Date is DateOnly date
            ? localization.Format(
                "InfeasibleFixedAssignmentDateFormat",
                reason.Subject ?? string.Empty,
                ScheduleFormatting.FormatDate(date, localization.Culture),
                ruleText
            )
            : localization.Format("InfeasibleFixedAssignmentFormat", reason.Subject ?? string.Empty, ruleText);
    }

    private static int DemandStart(InfeasibilityReason reason)
    {
        return reason
            .Parameters?.FirstOrDefault(parameter => parameter.Code == InfeasibilityParameterCode.DemandDay)
            ?.First
            ?? 0;
    }

    private static int DemandEnd(InfeasibilityReason reason)
    {
        return reason
            .Parameters?.FirstOrDefault(parameter => parameter.Code == InfeasibilityParameterCode.DemandDay)
            ?.Second
            ?? 0;
    }

    private static string FormatInfeasibilityParameter(
        InfeasibilityParameter parameter,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        string FormatDate(DateOnly? value) =>
            value is DateOnly day ? ScheduleFormatting.FormatDate(day, culture) : string.Empty;

        return parameter.Code switch
        {
            InfeasibilityParameterCode.DemandGroup => localization.Format(
                "InfeasibleParamDemandGroupFormat",
                parameter.First ?? 0,
                ScheduleFormatting.FormatTime(parameter.Second ?? 0),
                ScheduleFormatting.FormatTime(parameter.Third ?? 0),
                parameter.Fourth ?? 0,
                parameter.Fifth ?? 0
            ),
            InfeasibilityParameterCode.DemandDay => localization.Format(
                "InfeasibleParamDemandDayFormat",
                FormatDate(parameter.Date),
                ScheduleFormatting.FormatTime(parameter.First ?? 0),
                ScheduleFormatting.FormatTime(parameter.Second ?? 0),
                parameter.Third ?? 0,
                parameter.Fourth ?? 0
            ),
            InfeasibilityParameterCode.RosterCount => localization.Format(
                "InfeasibleParamRosterCountFormat",
                parameter.First ?? 0
            ),
            InfeasibilityParameterCode.MaxHoursPerEmployee => localization.Format(
                "InfeasibleParamMaxHoursRuleFormat",
                ScheduleFormatting.FormatDuration(parameter.First ?? 0, localization),
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MinHoursPerEmployee => localization.Format(
                "InfeasibleParamMinHoursRuleFormat",
                ScheduleFormatting.FormatDuration(parameter.First ?? 0, localization),
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MaxHoursPerDay => localization.Format(
                "InfeasibleParamMaxHoursPerDayRuleFormat",
                ScheduleFormatting.FormatDuration(parameter.First ?? 0, localization),
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MinHoursPerDay => localization.Format(
                "InfeasibleParamMinHoursPerDayRuleFormat",
                ScheduleFormatting.FormatDuration(parameter.First ?? 0, localization),
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MinDaysPerEmployee => localization.Format(
                "InfeasibleParamMinDaysRuleFormat",
                parameter.First ?? 0,
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MaxDaysPerEmployee => localization.Format(
                "InfeasibleParamMaxDaysRuleFormat",
                parameter.First ?? 0,
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.MaxConsecutiveDays => localization.Format(
                "InfeasibleParamMaxConsecutiveRuleFormat",
                parameter.First ?? 0,
                PriorityText(parameter.Priority, localization)
            ),
            InfeasibilityParameterCode.FixedAssignment => localization.Format(
                "InfeasibleParamFixedAssignmentFormat",
                parameter.Subject ?? string.Empty,
                FormatDate(parameter.Date),
                ScheduleFormatting.FormatTime(parameter.First ?? 0),
                ScheduleFormatting.FormatDuration(parameter.Second ?? 0, localization)
            ),
            InfeasibilityParameterCode.RuleLimit => FormatRuleLimitParameter(parameter, localization),
            InfeasibilityParameterCode.PositionRequirement => localization.Format(
                "InfeasibleParamPositionRequirementFormat",
                parameter.Subject ?? string.Empty,
                parameter.First ?? 0
            ),
            InfeasibilityParameterCode.PositionStaffCount => localization.Format(
                "InfeasibleParamPositionStaffFormat",
                parameter.Subject ?? string.Empty,
                parameter.First ?? 0
            ),
            InfeasibilityParameterCode.CycleRule => localization.Format(
                "InfeasibleParamCycleRuleFormat",
                parameter.Subject ?? string.Empty,
                parameter.First ?? 0,
                parameter.Second ?? 0,
                FormatDate(parameter.Date)
            ),
            InfeasibilityParameterCode.AvailabilityRange => localization.Format(
                "InfeasibleParamAvailabilityFormat",
                parameter.Subject ?? string.Empty,
                FormatDate(parameter.Date),
                FormatDate(parameter.Date2)
            ),
            _ => parameter.Code.ToString(),
        };
    }

    private static string FormatRuleLimitParameter(InfeasibilityParameter parameter, LocalizationService localization)
    {
        return parameter.Subject switch
        {
            "minRest" => localization.Format(
                "InfeasibleParamMinRestRuleFormat",
                ScheduleFormatting.FormatDuration(parameter.First ?? 0, localization)
            ),
            "jointRule" => localization.Format(
                "InfeasibleParamJointRuleFormat",
                localization[
                    (parameter.First ?? 0) == (int)JointRuleType.Together
                        ? "InfeasibleJointTogether"
                        : "InfeasibleJointApart"
                ]
            ),
            _ => string.Empty,
        };
    }

    private static string PriorityText(PriorityLevel? priority, LocalizationService localization) =>
        priority switch
        {
            PriorityLevel.Mandatory => localization["PlanningPriorityMandatory"],
            PriorityLevel.High => localization["PlanningPriorityHigh"],
            PriorityLevel.Medium => localization["PlanningPriorityMedium"],
            PriorityLevel.Low => localization["PlanningPriorityLow"],
            _ => string.Empty,
        };

    public static string PlanningErrorText(PlanningConfigErrorCode error, LocalizationService localization)
    {
        var key = error switch
        {
            PlanningConfigErrorCode.DemandNotConfigured => "PlanningErrorDemandNotConfigured",
            PlanningConfigErrorCode.InvalidDemandDay => "PlanningErrorInvalidDemand",
            PlanningConfigErrorCode.InvalidPositionRequirement => "PlanningErrorInvalidPosition",
            PlanningConfigErrorCode.InvalidPriorityWeights => "PlanningErrorInvalidPriorityWeights",
            PlanningConfigErrorCode.InvalidFairnessWeights => "PlanningErrorInvalidFairnessWeights",
            PlanningConfigErrorCode.InvalidTimeLimit => "PlanningErrorInvalidTimeLimit",
            PlanningConfigErrorCode.InvalidNumericRules => "PlanningErrorInvalidRules",
            PlanningConfigErrorCode.InvalidNightWindow => "PlanningErrorInvalidNightWindow",
            PlanningConfigErrorCode.InvalidCycle => "PlanningErrorInvalidCycle",
            PlanningConfigErrorCode.InvalidJointRule => "PlanningErrorInvalidJoint",
            PlanningConfigErrorCode.InvalidPreference => "PlanningErrorInvalidPreference",
            _ => "ErrorInvalidPlanningConfig",
        };
        return localization[key];
    }

    private static string FormatSoftViolation(
        SoftViolation violation,
        IReadOnlyDictionary<Guid, string> employeeNames,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var key =
            violation.EmployeeId is Guid id && employeeNames.TryGetValue(id, out var employeeName)
                ? employeeName
                : string.Empty;
        var related =
            violation.RelatedEmployeeId is Guid relatedId && employeeNames.TryGetValue(relatedId, out var otherName)
                ? otherName
                : string.Empty;
        var date = violation.Date is DateOnly day ? ScheduleFormatting.FormatDate(day, culture) : string.Empty;

        return violation.Code switch
        {
            SoftViolationCode.HoursBelowMin => localization.Format(
                "SoftHoursBelowFormat",
                key,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization),
                ScheduleFormatting.FormatDuration(violation.Limit ?? 0, localization)
            ),
            SoftViolationCode.HoursAboveMax => localization.Format(
                "SoftHoursAboveFormat",
                key,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization),
                ScheduleFormatting.FormatDuration(violation.Limit ?? 0, localization)
            ),
            SoftViolationCode.DailyHoursBelowMin => localization.Format(
                "SoftDailyHoursBelowFormat",
                key,
                date,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization),
                ScheduleFormatting.FormatDuration(violation.Limit ?? 0, localization)
            ),
            SoftViolationCode.DailyHoursAboveMax => localization.Format(
                "SoftDailyHoursAboveFormat",
                key,
                date,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization),
                ScheduleFormatting.FormatDuration(violation.Limit ?? 0, localization)
            ),
            SoftViolationCode.WorkDaysBelowMin => localization.Format(
                "SoftDaysBelowFormat",
                key,
                violation.Value ?? 0,
                violation.Limit ?? 0
            ),
            SoftViolationCode.WorkDaysAboveMax => localization.Format(
                "SoftDaysAboveFormat",
                key,
                violation.Value ?? 0,
                violation.Limit ?? 0
            ),
            SoftViolationCode.MaxConsecutiveExceeded => localization.Format(
                "SoftMaxConsecutiveFormat",
                key,
                violation.Value ?? 0,
                violation.Limit ?? 0,
                date
            ),
            SoftViolationCode.RestBelowMin => localization.Format(
                "SoftRestFormat",
                key,
                date,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization),
                ScheduleFormatting.FormatDuration(violation.Limit ?? 0, localization)
            ),
            SoftViolationCode.JointTogetherViolated => localization.Format(
                "SoftJointTogetherFormat",
                key,
                related,
                date
            ),
            SoftViolationCode.JointApartViolated => localization.Format("SoftJointApartFormat", key, related, date),
            SoftViolationCode.PreferenceDayOff => localization.Format("SoftPrefDayOffFormat", key, date),
            SoftViolationCode.PreferenceLatestStart => localization.Format(
                "SoftPrefLatestStartFormat",
                key,
                date,
                ScheduleFormatting.FormatTime(violation.Value ?? 0),
                ScheduleFormatting.FormatTime(violation.Limit ?? 0)
            ),
            SoftViolationCode.PreferenceAvoidNight => localization.Format(
                "SoftPrefAvoidNightFormat",
                key,
                ScheduleFormatting.FormatDuration(violation.Value ?? 0, localization)
            ),
            _ => violation.Code.ToString(),
        };
    }
}
