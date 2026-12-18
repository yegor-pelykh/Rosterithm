using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

internal static class ScheduleReportFormatter
{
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

    public static string FormatReport(
        SolverReport report,
        IReadOnlyList<VersionEmployee> roster,
        LocalizationService localization
    )
    {
        return FormatReport(
            report,
            roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName),
            localization
        );
    }

    public static string FormatReport(
        SolverReport report,
        IReadOnlyDictionary<Guid, string> employeeNames,
        LocalizationService localization
    )
    {
        var culture = localization.Culture;
        var lines = new List<string>
        {
            localization.Format(
                "CalculationReportHeaderFormat",
                StatusText(report.Status, localization),
                report.Objective.ToString("0.##", culture),
                report.BestBound.ToString("0.##", culture),
                report.WallTimeSeconds
            ),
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

        if (report.HardViolationCount > 0)
        {
            lines.Add(localization.Format("VerificationFailedFormat", report.HardViolationCount));
        }

        if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
        {
            lines.Add(report.ErrorMessage);
        }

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

        return string.Join(Environment.NewLine, lines);
    }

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
