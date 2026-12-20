using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Documents;

public interface IDocumentSession : IAsyncDisposable
{
    string FilePath { get; }

    int SchemaVersion { get; }

    CollectiveInfo Collective { get; }

    bool HasUnsavedChanges { get; }

    Task<CollectiveInfo> RenameCollectiveAsync(string name, CancellationToken cancellationToken = default);

    Task SaveAsync(CancellationToken cancellationToken = default);

    Task SaveAsAsync(string newFilePath, CancellationToken cancellationToken = default);

    Task CloseAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Employee>> GetEmployeesAsync(
        bool includeArchived,
        CancellationToken cancellationToken = default
    );

    Task<Employee> AddEmployeeAsync(
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    );

    Task<Employee> UpdateEmployeeAsync(
        Guid employeeId,
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    );

    Task<Employee> ArchiveEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default);

    Task<Employee> RestoreEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default);

    Task ReorderEmployeesAsync(IReadOnlyList<Guid> orderedEmployeeIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PeriodSummary>> GetPeriodsAsync(CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> CreatePeriodAsync(int year, int month, CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> CreatePeriodWithSetupAsync(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<ScheduleAssignmentEdit> assignments,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView?> GetScheduleAsync(
        Guid periodId,
        Guid? versionId = null,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> SetAssignmentAsync(
        Guid versionId,
        Guid employeeId,
        DateOnly date,
        ScheduleAssignment? assignment,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> SetAssignmentsAsync(
        Guid versionId,
        IReadOnlyList<ScheduleAssignmentEdit> edits,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    );

    Task<ScheduleVersionView> ClearAssignmentsAsync(Guid versionId, CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> ApproveVersionAsync(
        Guid versionId,
        bool approveWithViolations,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> CreateDraftFromVersionAsync(
        Guid approvedVersionId,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> UpdateDraftSettingsAsync(
        Guid versionId,
        RosterEdit rosterEdit,
        CancellationToken cancellationToken = default
    );

    Task SaveAiRequestAsync(
        Guid versionId,
        string sourceText,
        string interpretationJson,
        string kind = "generation",
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> SavePlanningConfigAsync(
        Guid versionId,
        PlanningConfig config,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    );

    Task<ScheduleVersionView> CreateSolverProposalAsync(
        Guid sourceVersionId,
        PlanningConfig config,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments,
        SolverReport report,
        ScheduleContextInfo? context = null,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    );

    Task<ScheduleVersionView?> RejectVersionAsync(Guid versionId, CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> RestoreVersionAsActiveAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    );
}
