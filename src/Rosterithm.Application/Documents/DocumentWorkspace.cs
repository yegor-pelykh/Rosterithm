using System.IO;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Collectives;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Documents;

/// <summary>
/// Application-level coordinator for the open document. All operations are serialized,
/// and every state transition is returned as an immutable snapshot for the UI.
/// </summary>
public sealed class DocumentWorkspace : IAsyncDisposable, IDisposable
{
    private readonly IDocumentStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDocumentSession? _session;

    public DocumentWorkspace(IDocumentStore store)
    {
        _store = store;
    }

    public DocumentSnapshot? Current { get; private set; }

    public bool HasDocument => Current is not null;

    public bool HasUnsavedChanges => _session?.HasUnsavedChanges == true;

    public async Task<DocumentSnapshot> CreateAsync(
        string filePath,
        string collectiveName,
        CancellationToken cancellationToken = default
    )
    {
        var fullPath = NormalizePath(filePath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureNoUnsavedChanges();
            if (_session is not null && IsSamePath(_session.FilePath, fullPath))
            {
                // Replacing the currently open document requires releasing its lock first.
                var previousSamePath = _session;
                _session = null;
                Current = null;
                await previousSamePath.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }

            var created = await _store.CreateAsync(fullPath, collectiveName, cancellationToken).ConfigureAwait(false);
            var previous = _session;
            _session = created;
            Current = Snapshot(created);
            if (previous is not null)
            {
                await previous.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocumentSnapshot> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizePath(filePath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureNoUnsavedChanges();
            if (_session is not null && IsSamePath(_session.FilePath, fullPath))
            {
                return Current ?? Snapshot(_session);
            }

            var opened = await _store.OpenAsync(fullPath, cancellationToken).ConfigureAwait(false);
            var previous = _session;
            _session = opened;
            Current = Snapshot(opened);
            if (previous is not null)
            {
                await previous.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocumentSnapshot> RenameCollectiveAsync(
        string name,
        CancellationToken cancellationToken = default
    )
    {
        if (!CollectiveNamePolicy.TryNormalize(name, out var normalized))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidCollectiveName);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            await session.RenameCollectiveAsync(normalized, cancellationToken).ConfigureAwait(false);
            Current = Snapshot(session);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocumentSnapshot> SaveAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            await session.SaveAsync(cancellationToken).ConfigureAwait(false);
            Current = Snapshot(session);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocumentSnapshot> SaveAsAsync(string newFilePath, CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizePath(newFilePath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            await session.SaveAsAsync(fullPath, cancellationToken).ConfigureAwait(false);
            Current = Snapshot(session);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseAsync(bool discardChanges, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is null)
            {
                Current = null;
                return;
            }

            if (!discardChanges && _session.HasUnsavedChanges)
            {
                throw new DocumentOperationException(DocumentErrorCode.UnsavedChanges);
            }

            var session = _session;
            _session = null;
            Current = null;
            await session.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<IReadOnlyList<Employee>> GetEmployeesAsync(
        bool includeArchived,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.GetEmployeesAsync(includeArchived, cancellationToken),
            cancellationToken
        );
    }

    public Task<Employee> AddEmployeeAsync(
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.AddEmployeeAsync(lastName, firstName, position, cancellationToken),
            cancellationToken
        );
    }

    public Task<Employee> UpdateEmployeeAsync(
        Guid employeeId,
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.UpdateEmployeeAsync(employeeId, lastName, firstName, position, cancellationToken),
            cancellationToken
        );
    }

    public Task<Employee> ArchiveEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        return ExecuteSessionOperationAsync(
            session => session.ArchiveEmployeeAsync(employeeId, cancellationToken),
            cancellationToken
        );
    }

    public Task<IReadOnlyList<PeriodSummary>> GetPeriodsAsync(CancellationToken cancellationToken = default)
    {
        return ExecuteSessionOperationAsync(session => session.GetPeriodsAsync(cancellationToken), cancellationToken);
    }

    public Task<ScheduleVersionView> CreatePeriodAsync(
        int year,
        int month,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.CreatePeriodAsync(year, month, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView?> GetScheduleAsync(
        Guid periodId,
        Guid? versionId = null,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.GetScheduleAsync(periodId, versionId, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> SetAssignmentAsync(
        Guid versionId,
        Guid employeeId,
        DateOnly date,
        ScheduleAssignment? assignment,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.SetAssignmentAsync(versionId, employeeId, date, assignment, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> ApproveVersionAsync(
        Guid versionId,
        bool approveWithViolations,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.ApproveVersionAsync(versionId, approveWithViolations, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> CreateDraftFromVersionAsync(
        Guid approvedVersionId,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.CreateDraftFromVersionAsync(approvedVersionId, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> UpdateDraftSettingsAsync(
        Guid versionId,
        PeriodParameters parameters,
        RosterEdit rosterEdit,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.UpdateDraftSettingsAsync(versionId, parameters, rosterEdit, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> SavePlanningConfigAsync(
        Guid versionId,
        PlanningConfig config,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.SavePlanningConfigAsync(versionId, config, cancellationToken),
            cancellationToken
        );
    }

    public async Task SaveAiRequestAsync(
        Guid versionId,
        string sourceText,
        string interpretationJson,
        string kind = "generation",
        CancellationToken cancellationToken = default
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            await session
                .SaveAiRequestAsync(versionId, sourceText, interpretationJson, kind, cancellationToken)
                .ConfigureAwait(false);
            if (ReferenceEquals(_session, session))
            {
                Current = Snapshot(session);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ScheduleVersionView> CreateSolverProposalAsync(
        Guid sourceVersionId,
        PlanningConfig config,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments,
        SolverReport report,
        ScheduleContextInfo? context = null,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session =>
                session.CreateSolverProposalAsync(
                    sourceVersionId,
                    config,
                    workAssignments,
                    report,
                    context,
                    cancellationToken
                ),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> RejectVersionAsync(Guid versionId, CancellationToken cancellationToken = default)
    {
        return ExecuteSessionOperationAsync(
            session => session.RejectVersionAsync(versionId, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> RestoreVersionAsActiveAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.RestoreVersionAsActiveAsync(versionId, cancellationToken),
            cancellationToken
        );
    }

    public Task SaveScheduleDescriptionAsync(
        Guid versionId,
        string language,
        string factualText,
        string? narrativeText,
        bool modelUsed,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            async session =>
            {
                await session
                    .SaveScheduleDescriptionAsync(
                        versionId,
                        language,
                        factualText,
                        narrativeText,
                        modelUsed,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                return true;
            },
            cancellationToken
        );
    }

    public Task<StoredScheduleDescription?> GetLatestScheduleDescriptionAsync(
        Guid versionId,
        string language,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.GetLatestScheduleDescriptionAsync(versionId, language, cancellationToken),
            cancellationToken
        );
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await CloseAsync(discardChanges: true).ConfigureAwait(false);
        }
        catch
        {
            // Shutdown cleanup is best effort; the original documents are never modified by closing.
        }

        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private IDocumentSession RequireSession()
    {
        return _session ?? throw new DocumentOperationException(DocumentErrorCode.NoDocumentOpen);
    }

    private async Task<T> ExecuteSessionOperationAsync<T>(
        Func<IDocumentSession, Task<T>> operation,
        CancellationToken cancellationToken
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            var result = await operation(session).ConfigureAwait(false);
            if (ReferenceEquals(_session, session))
            {
                Current = Snapshot(session);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureNoUnsavedChanges()
    {
        if (_session?.HasUnsavedChanges == true)
        {
            throw new DocumentOperationException(DocumentErrorCode.UnsavedChanges);
        }
    }

    private static DocumentSnapshot Snapshot(IDocumentSession session)
    {
        return new DocumentSnapshot(
            session.FilePath,
            session.SchemaVersion,
            session.HasUnsavedChanges,
            session.Collective
        );
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPath);
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPath, path, innerException: ex);
        }
    }

    private static bool IsSamePath(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    }
}
