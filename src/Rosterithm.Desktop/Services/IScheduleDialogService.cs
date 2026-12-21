using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.Services;

public sealed record NewPeriodRequest(int Year, int Month);

public sealed record AssignmentEditContext(
    Guid EmployeeId,
    string EmployeeDisplayName,
    DateOnly Date,
    ScheduleAssignment? Assignment
);

public sealed record AssignmentEditResult(bool Saved, ScheduleAssignment? Assignment);

public sealed record PeriodSettingsContext(
    Guid VersionId,
    int Year,
    int Month,
    VersionSummary Version,
    IReadOnlyList<VersionEmployee> Roster,
    IReadOnlyList<Employee> AllEmployees,
    IReadOnlySet<Guid> EmployeesWithAssignments,
    IReadOnlySet<Guid> EmployeesWithPlanningRules
);

public sealed record PeriodSettingsResult(RosterEdit RosterEdit, bool HasChanges);

public sealed record PlanningSettingsContext(
    Guid VersionId,
    int Year,
    int Month,
    VersionSummary Version,
    PlanningConfig Config,
    IReadOnlyList<VersionEmployee> Roster
);

public sealed record PlanningSettingsResult(PlanningConfig Config, bool HasChanges);

public sealed record RegenerationDialogContext(
    int Year,
    int Month,
    VersionSummary Version,
    IReadOnlyList<VersionEmployee> Roster,
    string ContextText,
    bool HasWorkAssignments
);

public sealed record VersionCompareContext(
    Guid PeriodId,
    int Year,
    int Month,
    IReadOnlyList<VersionSummary> Versions,
    Guid? PreferredVersionId
);

public sealed record ScheduleDescriptionDialogContext(
    Guid PeriodId,
    Guid VersionId,
    int Year,
    int Month,
    int VersionNumber
);

public sealed record ScheduleExportDialogContext(ScheduleVersionView View, AppearanceSettings Appearance);

public enum CalculationResultFollowUp
{
    Close,
    OpenPlanningSettings,
    OpenPeriodSettings,
}

public sealed record CalculationResultDialogContext(
    SolverReport Report,
    ScheduleOptimizationRequest Request,
    IReadOnlyList<VerificationFinding> VerificationFindings,
    bool AllowSettingsNavigation = true
);

public interface IScheduleDialogService
{
    NewPeriodRequest? ShowNewPeriod(int defaultYear, int defaultMonth);

    AssignmentEditResult ShowAssignment(AssignmentEditContext context);

    PeriodSettingsResult? ShowPeriodSettings(PeriodSettingsContext context);

    PlanningSettingsResult? ShowPlanningSettings(PlanningSettingsContext context);

    AiGenerationOutcome? ShowAiGeneration(int defaultYear, int defaultMonth);

    RegenerationRequest? ShowRegeneration(RegenerationDialogContext context);

    AiCommandApplyOutcome? ShowAiCommand(Guid periodId, Guid versionId);

    void ShowVersionCompare(VersionCompareContext context);

    void ShowScheduleDescription(ScheduleDescriptionDialogContext context);

    void ShowScheduleExport(ScheduleExportDialogContext context);

    ExportPalette? ShowScheduleExportColors(ExportPalette palette);

    CalculationResultFollowUp ShowCalculationResult(CalculationResultDialogContext context);
}

public interface IEmployeeDialogService
{
    bool ShowEmployees();
}
