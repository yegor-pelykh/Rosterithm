using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Documents;

/// <summary>
/// An open Rosterithm document backed by a session working copy.
/// The original file is not modified until <see cref="SaveAsync"/> or <see cref="SaveAsAsync"/>.
/// </summary>
public interface IDocumentSession : IAsyncDisposable
{
    string FilePath { get; }

    int SchemaVersion { get; }

    CollectiveInfo Collective { get; }

    bool HasUnsavedChanges { get; }

    Task<CollectiveInfo> RenameCollectiveAsync(string name, CancellationToken cancellationToken = default);

    Task SaveAsync(CancellationToken cancellationToken = default);

    Task SaveAsAsync(string newFilePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the working copy and releases the document lock. Unsave changes are discarded.
    /// </summary>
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

    Task<IReadOnlyList<PeriodSummary>> GetPeriodsAsync(CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> CreatePeriodAsync(int year, int month, CancellationToken cancellationToken = default);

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
        PeriodParameters parameters,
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
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> CreateSolverProposalAsync(
        Guid sourceVersionId,
        PlanningConfig config,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments,
        SolverReport report,
        ScheduleContextInfo? context = null,
        CancellationToken cancellationToken = default
    );

    Task<ScheduleVersionView> RejectVersionAsync(Guid versionId, CancellationToken cancellationToken = default);

    Task<ScheduleVersionView> RestoreVersionAsActiveAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    );

    Task SaveScheduleDescriptionAsync(
        Guid versionId,
        string language,
        string factualText,
        string? narrativeText,
        bool modelUsed,
        CancellationToken cancellationToken = default
    );

    Task<StoredScheduleDescription?> GetLatestScheduleDescriptionAsync(
        Guid versionId,
        string language,
        CancellationToken cancellationToken = default
    );
}
