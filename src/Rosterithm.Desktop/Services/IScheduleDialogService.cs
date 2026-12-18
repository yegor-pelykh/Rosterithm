using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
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
    PeriodParameters Parameters,
    IReadOnlyList<VersionEmployee> Roster,
    IReadOnlyList<Employee> AllEmployees,
    IReadOnlySet<Guid> EmployeesWithAssignments
);

public sealed record PeriodSettingsResult(PeriodParameters Parameters, RosterEdit RosterEdit);

public sealed record RegenerationDialogContext(
    int Year,
    int Month,
    IReadOnlyList<VersionEmployee> Roster,
    string ContextText,
    int SelectedDayFrom,
    int SelectedDayTo,
    IReadOnlyList<Guid> SelectedEmployeeIds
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

public sealed record ScheduleDescriptionOutcome(bool DescriptionSaved);

public interface IScheduleDialogService
{
    NewPeriodRequest? ShowNewPeriod(int defaultYear, int defaultMonth);

    AssignmentEditResult ShowAssignment(AssignmentEditContext context);

    PeriodSettingsResult? ShowPeriodSettings(PeriodSettingsContext context);

    PlanningConfig? ShowPlanningSettings(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster
    );

    AiGenerationOutcome? ShowAiGeneration(int defaultYear, int defaultMonth);

    RegenerationRequest? ShowRegeneration(RegenerationDialogContext context);

    AiCommandApplyOutcome? ShowAiCommand(Guid periodId, Guid versionId);

    void ShowVersionCompare(VersionCompareContext context);

    ScheduleDescriptionOutcome? ShowScheduleDescription(ScheduleDescriptionDialogContext context);
}

public interface IEmployeeDialogService
{
    bool ShowEmployees();
}
