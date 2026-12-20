using System.IO;
using Microsoft.Data.Sqlite;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Collectives;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;
using Rosterithm.Infrastructure.Scheduling;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Documents;

internal sealed class SqliteDocumentSession : IDocumentSession
{
    private readonly AppDataPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _workingDatabasePath;
    private readonly string _sessionDirectory;
    private readonly SqliteScheduleRepository _scheduleRepository;

    private FileStream? _lockStream;
    private FileStream? _sessionMarker;
    private DocumentFingerprint _fingerprint;
    private CollectiveInfo _collective;
    private string _filePath;
    private bool _isDirty;
    private bool _disposed;

    public SqliteDocumentSession(
        AppDataPaths paths,
        string filePath,
        string workingDatabasePath,
        string sessionDirectory,
        FileStream sessionMarker,
        FileStream lockStream,
        DocumentFingerprint fingerprint,
        CollectiveInfo collective,
        int schemaVersion,
        bool isDirty
    )
    {
        _paths = paths;
        _filePath = filePath;
        _workingDatabasePath = workingDatabasePath;
        _sessionDirectory = sessionDirectory;
        _sessionMarker = sessionMarker;
        _lockStream = lockStream;
        _fingerprint = fingerprint;
        _collective = collective;
        SchemaVersion = schemaVersion;
        _isDirty = isDirty;
        _scheduleRepository = new SqliteScheduleRepository(workingDatabasePath, () => _isDirty = true);
    }

    public string FilePath => _filePath;

    public int SchemaVersion { get; }

    public CollectiveInfo Collective => _collective;

    public bool HasUnsavedChanges => _isDirty;

    public Task<CollectiveInfo> RenameCollectiveAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!CollectiveNamePolicy.TryNormalize(name, out var normalized))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidCollectiveName);
        }

        return RunAsync(() => RenameCore(normalized), cancellationToken);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(
            () =>
            {
                SaveCore(cancellationToken);
                return true;
            },
            cancellationToken
        );
    }

    public Task SaveAsAsync(string newFilePath, CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizeDocumentPath(newFilePath);
        return RunAsync(
            () =>
            {
                SaveAsCore(fullPath, cancellationToken);
                return true;
            },
            cancellationToken
        );
    }

    public Task<IReadOnlyList<Employee>> GetEmployeesAsync(
        bool includeArchived,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.GetEmployees(includeArchived), cancellationToken);
    }

    public Task<Employee> AddEmployeeAsync(
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.AddEmployee(lastName, firstName, position), cancellationToken);
    }

    public Task<Employee> UpdateEmployeeAsync(
        Guid employeeId,
        string lastName,
        string firstName,
        string position,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(
            () => _scheduleRepository.UpdateEmployee(employeeId, lastName, firstName, position),
            cancellationToken
        );
    }

    public Task<Employee> ArchiveEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        return RunAsync(() => _scheduleRepository.ArchiveEmployee(employeeId), cancellationToken);
    }

    public Task<Employee> RestoreEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        return RunAsync(() => _scheduleRepository.RestoreEmployee(employeeId), cancellationToken);
    }

    public Task ReorderEmployeesAsync(
        IReadOnlyList<Guid> orderedEmployeeIds,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(
            () =>
            {
                _scheduleRepository.ReorderEmployees(orderedEmployeeIds);
                return true;
            },
            cancellationToken
        );
    }

    public Task<IReadOnlyList<PeriodSummary>> GetPeriodsAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(() => _scheduleRepository.GetPeriods(), cancellationToken);
    }

    public Task<ScheduleVersionView> CreatePeriodAsync(
        int year,
        int month,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.CreatePeriod(year, month), cancellationToken);
    }

    public Task<ScheduleVersionView> CreatePeriodWithSetupAsync(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<ScheduleAssignmentEdit> assignments,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(
            () => _scheduleRepository.CreatePeriodWithSetup(year, month, config, assignments),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView?> GetScheduleAsync(
        Guid periodId,
        Guid? versionId = null,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.GetSchedule(periodId, versionId), cancellationToken);
    }

    public Task<ScheduleVersionView> SetAssignmentAsync(
        Guid versionId,
        Guid employeeId,
        DateOnly date,
        ScheduleAssignment? assignment,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(
            () => _scheduleRepository.SetAssignment(versionId, employeeId, date, assignment),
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
        return RunAsync(
            () => _scheduleRepository.SetAssignments(versionId, edits, expectedSourceFingerprint),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView> ClearAssignmentsAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.ClearAssignments(versionId), cancellationToken);
    }

    public Task<ScheduleVersionView> ApproveVersionAsync(
        Guid versionId,
        bool approveWithViolations,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.ApproveVersion(versionId, approveWithViolations), cancellationToken);
    }

    public Task<ScheduleVersionView> CreateDraftFromVersionAsync(
        Guid approvedVersionId,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.CreateDraftFromVersion(approvedVersionId), cancellationToken);
    }

    public Task<ScheduleVersionView> UpdateDraftSettingsAsync(
        Guid versionId,
        RosterEdit rosterEdit,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.UpdateDraftSettings(versionId, rosterEdit), cancellationToken);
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
        return RunAsync(
            () =>
                _scheduleRepository.CreateSolverProposal(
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

    public Task SaveAiRequestAsync(
        Guid versionId,
        string sourceText,
        string interpretationJson,
        string kind = "generation",
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(
            () => _scheduleRepository.SaveAiRequest(versionId, sourceText, interpretationJson, kind),
            cancellationToken
        );
    }

    public Task<ScheduleVersionView?> RejectVersionAsync(Guid versionId, CancellationToken cancellationToken = default)
    {
        return RunAsync(() => _scheduleRepository.RejectVersion(versionId), cancellationToken);
    }

    public Task<ScheduleVersionView> RestoreVersionAsActiveAsync(
        Guid versionId,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(() => _scheduleRepository.RestoreVersionAsActive(versionId), cancellationToken);
    }

    public Task<ScheduleVersionView> SavePlanningConfigAsync(
        Guid versionId,
        PlanningConfig config,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    )
    {
        return RunAsync(
            () => _scheduleRepository.SavePlanningConfig(versionId, config, expectedSourceFingerprint),
            cancellationToken
        );
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            await Task.Run(CloseCore).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
    }

    private CollectiveInfo RenameCore(string normalizedName)
    {
        ThrowIfDisposed();
        var updated = _collective with { Name = normalizedName, UpdatedAtUtc = DateTimeOffset.UtcNow };

        try
        {
            using var connection = OpenWorkingConnection();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE collective
                SET name = $name, updated_at_utc = $updatedAt
                WHERE id = 1;
                """;
            command.Parameters.AddWithValue("$name", updated.Name);
            command.Parameters.AddWithValue("$updatedAt", updated.UpdatedAtUtc.ToString("O"));
            var affected = command.ExecuteNonQuery();
            if (affected != 1)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    _filePath + ": collective row is missing"
                );
            }

            transaction.Commit();
            _collective = updated;
            _isDirty = true;
            return updated;
        }
        catch (DocumentOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, _workingDatabasePath);
        }
    }

    private void SaveCore(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        var fingerprint = WorkingCopyPublisher.Publish(
            _workingDatabasePath,
            _filePath,
            verifyTargetUnchanged: true,
            expectedTarget: _fingerprint,
            cancellationToken
        );
        _fingerprint = fingerprint;
        _isDirty = false;
    }

    private void SaveAsCore(string fullPath, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        if (string.Equals(_filePath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            SaveCore(cancellationToken);
            return;
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            throw new DocumentOperationException(DocumentErrorCode.NotFound, fullPath);
        }

        FileStream? newLock = null;
        try
        {
            newLock = DocumentLock.Acquire(_paths, fullPath);
            var fingerprint = WorkingCopyPublisher.Publish(
                _workingDatabasePath,
                fullPath,
                verifyTargetUnchanged: false,
                expectedTarget: null,
                cancellationToken
            );

            var previousLock = _lockStream;
            _lockStream = newLock;
            newLock = null;
            _filePath = fullPath;
            _fingerprint = fingerprint;
            _isDirty = false;
            previousLock?.Dispose();
        }
        catch (DocumentOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, fullPath);
        }
        finally
        {
            newLock?.Dispose();
        }
    }

    private SqliteConnection OpenWorkingConnection()
    {
        return SqliteFile.Open(_workingDatabasePath);
    }

    private void CloseCore()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isDirty = false;
        try
        {
            var lockStream = _lockStream;
            _lockStream = null;
            lockStream?.Dispose();
        }
        finally
        {
            try
            {
                var sessionMarker = _sessionMarker;
                _sessionMarker = null;
                sessionMarker?.Dispose();
            }
            finally
            {
                TryDeleteDirectory(_sessionDirectory);
            }
        }
    }

    private async Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await Task.Run(action, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(SqliteDocumentSession));
        }
    }

    private static string NormalizeDocumentPath(string path)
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

    private static void TryDeleteDirectory(string directory)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
