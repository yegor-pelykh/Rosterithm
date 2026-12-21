using Rosterithm.Application.Documents;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Domain.Planning;

namespace Rosterithm.Desktop.Services;

public static class UiErrorMapper
{
    public static string Describe(Exception exception, LocalizationService localization)
    {
        if (exception is DocumentOperationException documentException)
        {
            return DescribeDocumentError(documentException, localization);
        }

        if (exception is SettingsValidationException settingsException)
        {
            return DescribeSettingsError(settingsException, localization);
        }

        return localization.Format("ErrorUnexpected", exception.Message);
    }

    private static string DescribeDocumentError(DocumentOperationException exception, LocalizationService localization)
    {
        var detail = exception.Detail ?? string.Empty;
        return exception.Code switch
        {
            DocumentErrorCode.Locked => localization.Format("ErrorDocumentLocked", detail),
            DocumentErrorCode.NotFound => localization.Format("ErrorDocumentNotFound", detail),
            DocumentErrorCode.NotRosterithmDocument => localization.Format("ErrorNotRosterithmDocument", detail),
            DocumentErrorCode.UnsupportedSchema => localization.Format(
                "ErrorUnsupportedSchema",
                exception.ActualSchemaVersion ?? 0,
                exception.SupportedSchemaVersion ?? 0
            ),
            DocumentErrorCode.NewerSchema => localization.Format(
                "ErrorNewerSchema",
                exception.ActualSchemaVersion ?? 0,
                exception.SupportedSchemaVersion ?? 0
            ),
            DocumentErrorCode.Corrupt => localization.Format("ErrorCorruptDocument", detail),
            DocumentErrorCode.AccessDenied => localization.Format("ErrorAccessDenied", detail),
            DocumentErrorCode.InsufficientStorage => localization["ErrorInsufficientStorage"],
            DocumentErrorCode.ExternalChange => localization["ErrorExternalChange"],
            DocumentErrorCode.UnsavedChanges => localization["ErrorUnsavedChanges"],
            DocumentErrorCode.InvalidCollectiveName => localization["ErrorInvalidCollectiveName"],
            DocumentErrorCode.NoDocumentOpen => localization["ErrorNoDocument"],
            DocumentErrorCode.InvalidPath => localization["ErrorInvalidPath"],
            DocumentErrorCode.PeriodAlreadyExists => localization["ErrorPeriodAlreadyExists"],
            DocumentErrorCode.PeriodNotFound => localization["ErrorPeriodNotFound"],
            DocumentErrorCode.VersionNotFound => localization["ErrorVersionNotFound"],
            DocumentErrorCode.VersionNotEditable => localization["ErrorVersionNotEditable"],
            DocumentErrorCode.VersionChanged => localization["ErrorVersionChanged"],
            DocumentErrorCode.EmployeeNotFound => localization["ErrorEmployeeNotFound"],
            DocumentErrorCode.EmployeeArchived => localization["ErrorEmployeeArchived"],
            DocumentErrorCode.InvalidEmployeeData => localization["ErrorInvalidEmployeeData"],
            DocumentErrorCode.RosterEmployeeAlreadyPresent => localization["ErrorRosterEmployeeAlreadyPresent"],
            DocumentErrorCode.RosterEmployeeNotFound => localization["ErrorRosterEmployeeNotFound"],
            DocumentErrorCode.RosterEmployeeHasAssignments => localization["ErrorRosterEmployeeHasAssignments"],
            DocumentErrorCode.InvalidRoster => localization["ErrorInvalidRoster"],
            DocumentErrorCode.InvalidPeriodParameters => localization["ErrorInvalidPeriodParameters"],
            DocumentErrorCode.InvalidAssignment => localization["ErrorInvalidAssignment"],
            DocumentErrorCode.InvalidPlanningConfig => Enum.TryParse<PlanningConfigErrorCode>(
                detail,
                out var planningError
            )
                ? ScheduleReportFormatter.PlanningErrorText(planningError, localization)
                : localization["ErrorInvalidPlanningConfig"],
            DocumentErrorCode.ScheduleViolationsNotConfirmed => localization["ErrorScheduleViolationsNotConfirmed"],
            DocumentErrorCode.InvalidRegenerationArea => localization["ErrorInvalidRegenerationArea"],
            DocumentErrorCode.RegenerationBoundaryCrossed => localization["ErrorRegenerationBoundaryCrossed"],
            DocumentErrorCode.Io => localization.Format("ErrorIo", detail),
            _ => localization.Format("ErrorUnexpected", exception.Message),
        };
    }

    private static string DescribeSettingsError(SettingsValidationException exception, LocalizationService localization)
    {
        return exception.Code switch
        {
            SettingsErrorCode.InvalidLanguage => localization["SettingsErrorInvalidLanguage"],
            SettingsErrorCode.InvalidContextSize => localization["SettingsErrorInvalidContextSize"],
            SettingsErrorCode.InvalidThreads => localization.Format(
                "SettingsErrorInvalidThreads",
                exception.Detail ?? "?"
            ),
            SettingsErrorCode.InvalidBackend => localization["SettingsErrorInvalidBackend"],
            SettingsErrorCode.ModelFileNotFound => localization["SettingsErrorModelFileNotFound"],
            SettingsErrorCode.InvalidAppearance => localization["SettingsErrorInvalidAppearance"],
            SettingsErrorCode.InvalidExport => localization["SettingsErrorInvalidExport"],
            _ => localization.Format("ErrorUnexpected", exception.Message),
        };
    }
}
