using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Domain.Planning;

namespace Rosterithm.Desktop.Services;

internal static class SettingsTransferErrorMapper
{
    public static string Describe(SettingsTransferException exception, LocalizationService localization)
    {
        return exception.Code switch
        {
            SettingsTransferErrorCode.InvalidFormat => localization["SettingsImportErrorInvalidFormat"],
            SettingsTransferErrorCode.WrongKind => localization.Format(
                "SettingsImportErrorWrongKindFormat",
                exception.Detail ?? "?"
            ),
            SettingsTransferErrorCode.InvalidEmployeeEntry => localization.Format(
                "SettingsImportErrorInvalidEmployeeEntryFormat",
                exception.Detail ?? "?"
            ),
            SettingsTransferErrorCode.InvalidData => localization.Format(
                "SettingsImportErrorInvalidDataFormat",
                exception.Detail ?? string.Empty
            ),
            SettingsTransferErrorCode.InvalidAvailability => localization.Format(
                "SettingsImportErrorInvalidAvailabilityFormat",
                string.Join(", ", exception.Items)
            ),
            SettingsTransferErrorCode.UnresolvedDirectoryEmployees => localization.Format(
                "SettingsImportErrorUnresolvedDirectoryEmployeesFormat",
                string.Join(", ", exception.Items)
            ),
            SettingsTransferErrorCode.UnresolvedEmployees => localization.Format(
                "SettingsImportErrorUnresolvedEmployeesFormat",
                string.Join(", ", exception.Items)
            ),
            SettingsTransferErrorCode.InvalidConfig => exception.PlanningError is PlanningConfigErrorCode planningError
                ? ScheduleReportFormatter.PlanningErrorText(planningError, localization)
                : localization["ErrorInvalidPlanningConfig"],
            _ => localization.Format("ErrorUnexpected", exception.Message),
        };
    }
}
