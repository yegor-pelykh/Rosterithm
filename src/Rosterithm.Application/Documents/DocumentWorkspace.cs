using System.IO;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Collectives;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Documents;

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
            var previous = _session;
            if (previous is not null && IsSamePath(previous.FilePath, fullPath))
            {
                _session = null;
                Current = null;
                await previous.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    var recreated = await _store
                        .CreateAsync(fullPath, collectiveName, cancellationToken)
                        .ConfigureAwait(false);
                    _session = recreated;
                    Current = Snapshot(recreated);
                    return Current;
                }
                catch
                {
                    try
                    {
                        var restored = await _store.OpenAsync(fullPath, CancellationToken.None).ConfigureAwait(false);
                        _session = restored;
                        Current = Snapshot(restored);
                    }
                    catch { }

                    throw;
                }
            }

            var created = await _store.CreateAsync(fullPath, collectiveName, cancellationToken).ConfigureAwait(false);
            try
            {
                if (previous is not null)
                {
                    await previous.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch
            {
                await created.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            _session = created;
            Current = Snapshot(created);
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
            try
            {
                if (previous is not null)
                {
                    await previous.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch
            {
                await opened.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            _session = opened;
            Current = Snapshot(opened);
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

    public Task<Employee> RestoreEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        return ExecuteSessionOperationAsync(
            session => session.RestoreEmployeeAsync(employeeId, cancellationToken),
            cancellationToken
        );
    }

    public async Task ReorderEmployeesAsync(
        IReadOnlyList<Guid> orderedEmployeeIds,
        CancellationToken cancellationToken = default
    )
    {
        await ExecuteSessionOperationAsync(
                async session =>
                {
                    await session.ReorderEmployeesAsync(orderedEmployeeIds, cancellationToken).ConfigureAwait(false);
                    return true;
                },
                cancellationToken
            )
            .ConfigureAwait(false);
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

    public Task<ScheduleVersionView> CreatePeriodWithSetupAsync(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<ScheduleAssignmentEdit> assignments,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.CreatePeriodWithSetupAsync(year, month, config, assignments, cancellationToken),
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

    public Task<ScheduleVersionView> SetAssignmentsAsync(
        Guid versionId,
        IReadOnlyList<ScheduleAssignmentEdit> edits,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.SetAssignmentsAsync(versionId, edits, cancellationToken, expectedSourceFingerprint),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> ClearAssignmentsAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.ClearAssignmentsAsync(versionId, cancellationToken),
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
        RosterEdit rosterEdit,
        CancellationToken cancellationToken = default
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.UpdateDraftSettingsAsync(versionId, rosterEdit, cancellationToken),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> SavePlanningConfigAsync(
        Guid versionId,
        PlanningConfig config,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    )
    {
        return ExecuteSessionOperationAsync(
            session => session.SavePlanningConfigAsync(versionId, config, cancellationToken, expectedSourceFingerprint),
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
            Current = Snapshot(session);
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
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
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
                    cancellationToken,
                    expectedSourceFingerprint
                ),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView?> RejectVersionAsync(Guid versionId, CancellationToken cancellationToken = default)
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

    public async ValueTask DisposeAsync()
    {
        try
        {
            await CloseAsync(discardChanges: true).ConfigureAwait(false);
        }
        catch { }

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
            Current = Snapshot(session);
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
