using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Scheduling;

internal sealed class SqliteScheduleRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _databasePath;
    private readonly Action _markDirty;

    public SqliteScheduleRepository(string databasePath, Action markDirty)
    {
        _databasePath = databasePath;
        _markDirty = markDirty;
    }

    public IReadOnlyList<Employee> GetEmployees(bool includeArchived)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            return ReadEmployees(connection, null, includeArchived);
        });
    }

    public Employee AddEmployee(string lastName, string firstName, string position)
    {
        return Wrap(() =>
        {
            ValidateEmployeeFields(lastName, firstName, position);
            var now = DateTimeOffset.UtcNow;
            var employee = Employee.Create(lastName, firstName, position, now);

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            using (
                var command = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO employees (id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc)
                    VALUES ($id, $lastName, $firstName, $position, $createdAt, $updatedAt, NULL);
                    """
                )
            )
            {
                AddParameter(command, "$id", employee.Id.ToString("D"));
                AddParameter(command, "$lastName", employee.LastName);
                AddParameter(command, "$firstName", employee.FirstName);
                AddParameter(command, "$position", employee.Position);
                AddParameter(command, "$createdAt", FormatTimestamp(employee.CreatedAtUtc));
                AddParameter(command, "$updatedAt", FormatTimestamp(employee.UpdatedAtUtc));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return employee;
        });
    }

    public Employee UpdateEmployee(Guid employeeId, string lastName, string firstName, string position)
    {
        return Wrap(() =>
        {
            ValidateEmployeeFields(lastName, firstName, position);
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var existing = ReadEmployee(connection, transaction, employeeId)
                ?? throw new DocumentOperationException(DocumentErrorCode.EmployeeNotFound, employeeId.ToString("D"));
            if (existing.IsArchived)
            {
                throw new DocumentOperationException(DocumentErrorCode.EmployeeArchived, employeeId.ToString("D"));
            }

            var updated = existing.Update(lastName, firstName, position, DateTimeOffset.UtcNow);
            using (
                var command = Command(
                    connection,
                    transaction,
                    """
                    UPDATE employees
                    SET last_name = $lastName, first_name = $firstName, position = $position, updated_at_utc = $updatedAt
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(command, "$lastName", updated.LastName);
                AddParameter(command, "$firstName", updated.FirstName);
                AddParameter(command, "$position", updated.Position);
                AddParameter(command, "$updatedAt", FormatTimestamp(updated.UpdatedAtUtc));
                AddParameter(command, "$id", employeeId.ToString("D"));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return updated;
        });
    }

    public Employee ArchiveEmployee(Guid employeeId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var existing = ReadEmployee(connection, transaction, employeeId)
                ?? throw new DocumentOperationException(DocumentErrorCode.EmployeeNotFound, employeeId.ToString("D"));
            if (existing.IsArchived)
            {
                return existing;
            }

            var archived = existing.Archive(DateTimeOffset.UtcNow);
            using (
                var command = Command(
                    connection,
                    transaction,
                    """
                    UPDATE employees
                    SET archived_at_utc = $archivedAt, updated_at_utc = $updatedAt
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(command, "$archivedAt", FormatTimestamp(archived.ArchivedAtUtc!.Value));
                AddParameter(command, "$updatedAt", FormatTimestamp(archived.UpdatedAtUtc));
                AddParameter(command, "$id", employeeId.ToString("D"));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return archived;
        });
    }

    public IReadOnlyList<PeriodSummary> GetPeriods()
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            var periods = new List<PeriodSummary>();
            using (
                var command = Command(
                    connection,
                    null,
                    "SELECT id, year, month FROM periods ORDER BY year DESC, month DESC;"
                )
            )
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    periods.Add(
                        new PeriodSummary(Guid.Parse(reader.GetString(0)), reader.GetInt32(1), reader.GetInt32(2), [])
                    );
                }
            }

            var result = new List<PeriodSummary>(periods.Count);
            foreach (var period in periods)
            {
                result.Add(period with { Versions = ReadVersionSummaries(connection, null, period.Id) });
            }

            return result;
        });
    }

    public ScheduleVersionView CreatePeriod(int year, int month)
    {
        return Wrap(() =>
        {
            if (year is < 1900 or > 2200 || month is < 1 or > 12)
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPeriodParameters, $"{year}-{month}");
            }

            var now = DateTimeOffset.UtcNow;
            var periodId = Guid.NewGuid();
            var versionId = Guid.NewGuid();
            var parameters = PeriodParameters.Default;
            var periodStart = ScheduleValidator.GetPeriodStart(year, month);
            var periodEnd = ScheduleValidator.GetPeriodEndExclusive(year, month).AddDays(-1);

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            using (
                var exists = Command(
                    connection,
                    transaction,
                    "SELECT 1 FROM periods WHERE year = $year AND month = $month LIMIT 1;"
                )
            )
            {
                AddParameter(exists, "$year", year);
                AddParameter(exists, "$month", month);
                if (exists.ExecuteScalar() is not null)
                {
                    throw new DocumentOperationException(DocumentErrorCode.PeriodAlreadyExists, $"{year}-{month:00}");
                }
            }

            using (
                var insertPeriod = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO periods (id, year, month, created_at_utc, updated_at_utc)
                    VALUES ($id, $year, $month, $createdAt, $updatedAt);
                    """
                )
            )
            {
                AddParameter(insertPeriod, "$id", periodId.ToString("D"));
                AddParameter(insertPeriod, "$year", year);
                AddParameter(insertPeriod, "$month", month);
                AddParameter(insertPeriod, "$createdAt", FormatTimestamp(now));
                AddParameter(insertPeriod, "$updatedAt", FormatTimestamp(now));
                insertPeriod.ExecuteNonQuery();
            }

            InsertVersion(
                connection,
                transaction,
                versionId,
                periodId,
                1,
                parameters,
                ReadInheritedConfigJson(connection, transaction),
                isProposal: false,
                now
            );
            InsertRosterSnapshot(connection, transaction, versionId, periodStart, periodEnd, now);

            transaction.Commit();
            _markDirty();
            return GetScheduleCore(periodId, versionId);
        });
    }

    public ScheduleVersionView? GetSchedule(Guid periodId, Guid? versionId)
    {
        return Wrap(() => GetScheduleCore(periodId, versionId));
    }

    public ScheduleVersionView SetAssignment(
        Guid versionId,
        Guid employeeId,
        DateOnly date,
        ScheduleAssignment? assignment
    )
    {
        return Wrap(() =>
        {
            if (!ScheduleTimeRules.IsValidAssignment(assignment))
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment);
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            var periodStart = ScheduleValidator.GetPeriodStart(version.PeriodYear, version.PeriodMonth);
            var periodEnd = ScheduleValidator.GetPeriodEndExclusive(version.PeriodYear, version.PeriodMonth);
            if (date < periodStart || date >= periodEnd)
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "date_out_of_period");
            }

            if (!RosterContains(connection, transaction, versionId, employeeId))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.RosterEmployeeNotFound,
                    employeeId.ToString("D")
                );
            }

            if (assignment is null)
            {
                using var delete = Command(
                    connection,
                    transaction,
                    """
                    DELETE FROM assignments WHERE version_id = $versionId AND employee_id = $employeeId AND work_date = $date;
                    """
                );
                AddParameter(delete, "$versionId", versionId.ToString("D"));
                AddParameter(delete, "$employeeId", employeeId.ToString("D"));
                AddParameter(delete, "$date", FormatDate(date));
                delete.ExecuteNonQuery();
            }
            else
            {
                using var upsert = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO assignments (version_id, employee_id, work_date, status, start_minute, duration_minutes)
                    VALUES ($versionId, $employeeId, $date, $status, $startMinute, $durationMinutes)
                    ON CONFLICT(version_id, employee_id, work_date) DO UPDATE SET
                        status = excluded.status,
                        start_minute = excluded.start_minute,
                        duration_minutes = excluded.duration_minutes;
                    """
                );
                AddParameter(upsert, "$versionId", versionId.ToString("D"));
                AddParameter(upsert, "$employeeId", employeeId.ToString("D"));
                AddParameter(upsert, "$date", FormatDate(date));
                AddParameter(upsert, "$status", ToStorage(assignment.Status));
                AddParameter(upsert, "$startMinute", (object?)assignment.StartMinute ?? DBNull.Value);
                AddParameter(upsert, "$durationMinutes", (object?)assignment.DurationMinutes ?? DBNull.Value);
                upsert.ExecuteNonQuery();
            }

            TouchPeriod(connection, transaction, version.PeriodId, DateTimeOffset.UtcNow);
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView ApproveVersion(Guid versionId, bool approveWithViolations)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            string status;
            bool archived;
            using (
                var read = Command(
                    connection,
                    null,
                    "SELECT status, archived_at_utc FROM schedule_versions WHERE id = $id;"
                )
            )
            {
                AddParameter(read, "$id", versionId.ToString("D"));
                using var reader = read.ExecuteReader();
                if (!reader.Read())
                {
                    throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, versionId.ToString("D"));
                }

                status = reader.GetString(0);
                archived = !reader.IsDBNull(1);
            }

            if (archived)
            {
                throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
            }

            if (status == "approved")
            {
                return BuildVersionView(connection, null, ReadVersionRow(connection, null, versionId));
            }

            var version = ReadVersionRow(connection, null, versionId);
            if (version.Status != ScheduleVersionStatus.Draft || version.ArchivedAtUtc is not null)
            {
                throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
            }

            var preview = BuildVersionView(connection, null, version);
            var conflictCount = preview.Conflicts.Count;
            if (conflictCount > 0 && !approveWithViolations)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.ScheduleViolationsNotConfirmed,
                    conflictCount.ToString(CultureInfo.InvariantCulture)
                );
            }

            var now = DateTimeOffset.UtcNow;
            using (var transaction = connection.BeginTransaction())
            {
                ArchiveActiveVersions(connection, transaction, version.PeriodId, versionId, "superseded", now);
                using (
                    var command = Command(
                        connection,
                        transaction,
                        """
                        UPDATE schedule_versions
                        SET status = 'approved',
                            approved_at_utc = $approvedAt,
                            approved_with_violations = $withViolations,
                            approved_conflict_count = $conflictCount,
                            is_proposal = 0,
                            revision_open = 0,
                            archived_at_utc = NULL,
                            archived_reason = NULL
                        WHERE id = $id AND status = 'draft' AND archived_at_utc IS NULL;
                        """
                    )
                )
                {
                    AddParameter(command, "$approvedAt", FormatTimestamp(now));
                    AddParameter(command, "$withViolations", conflictCount > 0 ? 1 : 0);
                    AddParameter(command, "$conflictCount", conflictCount);
                    AddParameter(command, "$id", versionId.ToString("D"));
                    if (command.ExecuteNonQuery() != 1)
                    {
                        throw new DocumentOperationException(
                            DocumentErrorCode.VersionNotEditable,
                            versionId.ToString("D")
                        );
                    }
                }

                TouchPeriod(connection, transaction, version.PeriodId, now);
                transaction.Commit();
            }

            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView CreateDraftFromVersion(Guid approvedVersionId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var source = ReadVersionRow(connection, transaction, approvedVersionId);
            if (source.Status == ScheduleVersionStatus.Draft || source.ArchivedReason == "rejected")
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.VersionNotEditable,
                    approvedVersionId.ToString("D")
                );
            }

            int nextNumber;
            using (
                var maxNumber = Command(
                    connection,
                    transaction,
                    """
                    SELECT COALESCE(MAX(number), 0) + 1 FROM schedule_versions WHERE period_id = $periodId;
                    """
                )
            )
            {
                AddParameter(maxNumber, "$periodId", source.PeriodId.ToString("D"));
                nextNumber = Convert.ToInt32(maxNumber.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var newVersionId = Guid.NewGuid();
            InsertVersion(
                connection,
                transaction,
                newVersionId,
                source.PeriodId,
                nextNumber,
                source.Parameters,
                source.PlanningConfigJson,
                isProposal: false,
                DateTimeOffset.UtcNow
            );

            using (
                var copyRoster = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO version_employees
                        (version_id, employee_id, last_name, first_name, position, available_from, available_to, sort_order)
                    SELECT $newVersionId, employee_id, last_name, first_name, position, available_from, available_to, sort_order
                    FROM version_employees
                    WHERE version_id = $sourceVersionId;
                    """
                )
            )
            {
                AddParameter(copyRoster, "$newVersionId", newVersionId.ToString("D"));
                AddParameter(copyRoster, "$sourceVersionId", approvedVersionId.ToString("D"));
                copyRoster.ExecuteNonQuery();
            }

            using (
                var copyAssignments = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO assignments (version_id, employee_id, work_date, status, start_minute, duration_minutes)
                    SELECT $newVersionId, employee_id, work_date, status, start_minute, duration_minutes
                    FROM assignments
                    WHERE version_id = $sourceVersionId;
                    """
                )
            )
            {
                AddParameter(copyAssignments, "$newVersionId", newVersionId.ToString("D"));
                AddParameter(copyAssignments, "$sourceVersionId", approvedVersionId.ToString("D"));
                copyAssignments.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return GetScheduleCore(source.PeriodId, newVersionId);
        });
    }

    public ScheduleVersionView UpdateDraftSettings(Guid versionId, PeriodParameters parameters, RosterEdit rosterEdit)
    {
        return Wrap(() =>
        {
            if (!PeriodParameters.TryValidate(parameters, out var normalizedParameters))
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPeriodParameters);
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            var periodStart = ScheduleValidator.GetPeriodStart(version.PeriodYear, version.PeriodMonth);
            var periodEndExclusive = ScheduleValidator.GetPeriodEndExclusive(version.PeriodYear, version.PeriodMonth);
            var periodEnd = periodEndExclusive.AddDays(-1);
            var now = DateTimeOffset.UtcNow;

            var currentMaxSort = -1;
            using (
                var maxSort = Command(
                    connection,
                    transaction,
                    "SELECT COALESCE(MAX(sort_order), -1) FROM version_employees WHERE version_id = $versionId;"
                )
            )
            {
                AddParameter(maxSort, "$versionId", versionId.ToString("D"));
                currentMaxSort = Convert.ToInt32(maxSort.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            foreach (var employeeId in rosterEdit.AddEmployeeIds.Distinct())
            {
                if (RosterContains(connection, transaction, versionId, employeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeAlreadyPresent,
                        employeeId.ToString("D")
                    );
                }

                var employee = ReadEmployee(connection, transaction, employeeId)
                    ?? throw new DocumentOperationException(
                        DocumentErrorCode.EmployeeNotFound,
                        employeeId.ToString("D")
                    );
                if (employee.IsArchived)
                {
                    throw new DocumentOperationException(DocumentErrorCode.EmployeeArchived, employeeId.ToString("D"));
                }

                using var insert = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO version_employees
                        (version_id, employee_id, last_name, first_name, position, available_from, available_to, sort_order)
                    VALUES ($versionId, $employeeId, $lastName, $firstName, $position, $from, $to, $sortOrder);
                    """
                );
                AddParameter(insert, "$versionId", versionId.ToString("D"));
                AddParameter(insert, "$employeeId", employeeId.ToString("D"));
                AddParameter(insert, "$lastName", employee.LastName);
                AddParameter(insert, "$firstName", employee.FirstName);
                AddParameter(insert, "$position", employee.Position);
                AddParameter(insert, "$from", FormatDate(periodStart));
                AddParameter(insert, "$to", FormatDate(periodEnd));
                AddParameter(insert, "$sortOrder", ++currentMaxSort);
                insert.ExecuteNonQuery();
            }

            foreach (var employeeId in rosterEdit.RemoveEmployeeIds.Distinct())
            {
                if (!RosterContains(connection, transaction, versionId, employeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeNotFound,
                        employeeId.ToString("D")
                    );
                }

                if (HasAssignments(connection, transaction, versionId, employeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeHasAssignments,
                        employeeId.ToString("D")
                    );
                }

                using var delete = Command(
                    connection,
                    transaction,
                    """
                    DELETE FROM version_employees WHERE version_id = $versionId AND employee_id = $employeeId;
                    """
                );
                AddParameter(delete, "$versionId", versionId.ToString("D"));
                AddParameter(delete, "$employeeId", employeeId.ToString("D"));
                delete.ExecuteNonQuery();
            }

            foreach (var update in rosterEdit.Updates)
            {
                if (!RosterContains(connection, transaction, versionId, update.EmployeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeNotFound,
                        update.EmployeeId.ToString("D")
                    );
                }

                if (
                    update.AvailableFrom < periodStart
                    || update.AvailableTo > periodEnd
                    || update.AvailableFrom > update.AvailableTo
                )
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.InvalidRoster,
                        update.EmployeeId.ToString("D")
                    );
                }

                using var command = Command(
                    connection,
                    transaction,
                    """
                    UPDATE version_employees
                    SET available_from = $from, available_to = $to
                    WHERE version_id = $versionId AND employee_id = $employeeId;
                    """
                );
                AddParameter(command, "$from", FormatDate(update.AvailableFrom));
                AddParameter(command, "$to", FormatDate(update.AvailableTo));
                AddParameter(command, "$versionId", versionId.ToString("D"));
                AddParameter(command, "$employeeId", update.EmployeeId.ToString("D"));
                command.ExecuteNonQuery();
            }

            if (rosterEdit.RefreshSnapshotFromEmployees)
            {
                var roster = ReadRoster(connection, transaction, versionId);
                foreach (var entry in roster)
                {
                    var employee = ReadEmployee(connection, transaction, entry.EmployeeId);
                    if (employee is null)
                    {
                        continue;
                    }

                    using var refresh = Command(
                        connection,
                        transaction,
                        """
                        UPDATE version_employees
                        SET last_name = $lastName, first_name = $firstName, position = $position
                        WHERE version_id = $versionId AND employee_id = $employeeId;
                        """
                    );
                    AddParameter(refresh, "$lastName", employee.LastName);
                    AddParameter(refresh, "$firstName", employee.FirstName);
                    AddParameter(refresh, "$position", employee.Position);
                    AddParameter(refresh, "$versionId", versionId.ToString("D"));
                    AddParameter(refresh, "$employeeId", entry.EmployeeId.ToString("D"));
                    refresh.ExecuteNonQuery();
                }
            }

            using (
                var updateParameters = Command(
                    connection,
                    transaction,
                    """
                    UPDATE schedule_versions
                    SET max_shift_minutes = $maxShift,
                        night_start_minute = $nightStart,
                        night_end_minute = $nightEnd
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(updateParameters, "$maxShift", normalizedParameters.MaxShiftMinutes);
                AddParameter(updateParameters, "$nightStart", normalizedParameters.NightStartMinute);
                AddParameter(updateParameters, "$nightEnd", normalizedParameters.NightEndMinute);
                AddParameter(updateParameters, "$id", versionId.ToString("D"));
                updateParameters.ExecuteNonQuery();
            }

            using (
                var touchPeriod = Command(
                    connection,
                    transaction,
                    "UPDATE periods SET updated_at_utc = $updatedAt WHERE id = $id;"
                )
            )
            {
                AddParameter(touchPeriod, "$updatedAt", FormatTimestamp(now));
                AddParameter(touchPeriod, "$id", version.PeriodId.ToString("D"));
                touchPeriod.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView SavePlanningConfig(Guid versionId, PlanningConfig config)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            var rosterIds = ReadRoster(connection, transaction, versionId)
                .Select(employee => employee.EmployeeId)
                .ToHashSet();
            if (!PlanningConfigValidator.TryValidate(config, rosterIds, out var error))
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, error.ToString());
            }

            using (
                var update = Command(
                    connection,
                    transaction,
                    "UPDATE schedule_versions SET planning_config_json = $json WHERE id = $id;"
                )
            )
            {
                AddParameter(update, "$json", SerializeConfig(config));
                AddParameter(update, "$id", versionId.ToString("D"));
                update.ExecuteNonQuery();
            }

            using (
                var touch = Command(
                    connection,
                    transaction,
                    "UPDATE periods SET updated_at_utc = $updatedAt WHERE id = $id;"
                )
            )
            {
                AddParameter(touch, "$updatedAt", FormatTimestamp(DateTimeOffset.UtcNow));
                AddParameter(touch, "$id", version.PeriodId.ToString("D"));
                touch.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView CreateSolverProposal(
        Guid sourceVersionId,
        PlanningConfig config,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments,
        SolverReport report,
        ScheduleContextInfo? context = null
    )
    {
        return Wrap(() =>
        {
            if (
                report.Status is not (OptimizationStatus.Optimal or OptimizationStatus.Feasible)
                || report.HardViolationCount != 0
            )
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "solver_report_not_accepted");
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var source = ReadVersionRow(connection, transaction, sourceVersionId);
            if (source.Status == ScheduleVersionStatus.Archived || source.ArchivedAtUtc is not null)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.VersionNotEditable,
                    sourceVersionId.ToString("D")
                );
            }

            var roster = ReadRoster(connection, transaction, sourceVersionId);
            var rosterById = roster.ToDictionary(employee => employee.EmployeeId);
            if (!PlanningConfigValidator.TryValidate(config, rosterById.Keys.ToHashSet(), out var configError))
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, configError.ToString());
            }

            var periodStart = ScheduleValidator.GetPeriodStart(source.PeriodYear, source.PeriodMonth);
            var periodEnd = ScheduleValidator.GetPeriodEndExclusive(source.PeriodYear, source.PeriodMonth);
            var fixedAssignments = ReadAssignments(connection, transaction, sourceVersionId)
                .Where(pair => pair.Value.Status != AssignmentStatus.Work)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            foreach (var (key, assignment) in workAssignments)
            {
                if (
                    !rosterById.ContainsKey(key.EmployeeId)
                    || key.Date < periodStart
                    || key.Date >= periodEnd
                    || assignment.Status != AssignmentStatus.Work
                    || !ScheduleTimeRules.IsValidAssignment(assignment)
                    || fixedAssignments.ContainsKey(key)
                )
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.InvalidAssignment,
                        "solver_assignment_invalid"
                    );
                }
            }

            int nextNumber;
            using (
                var maxNumber = Command(
                    connection,
                    transaction,
                    """
                    SELECT COALESCE(MAX(number), 0) + 1 FROM schedule_versions WHERE period_id = $periodId;
                    """
                )
            )
            {
                AddParameter(maxNumber, "$periodId", source.PeriodId.ToString("D"));
                nextNumber = Convert.ToInt32(maxNumber.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var newVersionId = Guid.NewGuid();
            InsertVersion(
                connection,
                transaction,
                newVersionId,
                source.PeriodId,
                nextNumber,
                source.Parameters,
                SerializeConfig(config),
                isProposal: true,
                DateTimeOffset.UtcNow,
                context?.SourceVersionId?.ToString("D"),
                context?.SourceFingerprint,
                context?.State
            );

            using (
                var setReport = Command(
                    connection,
                    transaction,
                    """
                    UPDATE schedule_versions SET calculation_report_json = $report WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(setReport, "$report", JsonSerializer.Serialize(report, JsonOptions));
                AddParameter(setReport, "$id", newVersionId.ToString("D"));
                setReport.ExecuteNonQuery();
            }

            using (
                var copyRoster = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO version_employees
                        (version_id, employee_id, last_name, first_name, position, available_from, available_to, sort_order)
                    SELECT $newVersionId, employee_id, last_name, first_name, position, available_from, available_to, sort_order
                    FROM version_employees
                    WHERE version_id = $sourceVersionId;
                    """
                )
            )
            {
                AddParameter(copyRoster, "$newVersionId", newVersionId.ToString("D"));
                AddParameter(copyRoster, "$sourceVersionId", sourceVersionId.ToString("D"));
                copyRoster.ExecuteNonQuery();
            }

            using (
                var copyAbsences = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO assignments (version_id, employee_id, work_date, status, start_minute, duration_minutes)
                    SELECT $newVersionId, employee_id, work_date, status, start_minute, duration_minutes
                    FROM assignments
                    WHERE version_id = $sourceVersionId AND status <> 'work';
                    """
                )
            )
            {
                AddParameter(copyAbsences, "$newVersionId", newVersionId.ToString("D"));
                AddParameter(copyAbsences, "$sourceVersionId", sourceVersionId.ToString("D"));
                copyAbsences.ExecuteNonQuery();
            }

            foreach (var (key, assignment) in workAssignments)
            {
                using var insert = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO assignments (version_id, employee_id, work_date, status, start_minute, duration_minutes)
                    VALUES ($versionId, $employeeId, $date, 'work', $startMinute, $durationMinutes);
                    """
                );
                AddParameter(insert, "$versionId", newVersionId.ToString("D"));
                AddParameter(insert, "$employeeId", key.EmployeeId.ToString("D"));
                AddParameter(insert, "$date", FormatDate(key.Date));
                AddParameter(insert, "$startMinute", assignment.StartMinute!.Value);
                AddParameter(insert, "$durationMinutes", assignment.DurationMinutes!.Value);
                insert.ExecuteNonQuery();
            }

            using (
                var touch = Command(
                    connection,
                    transaction,
                    "UPDATE periods SET updated_at_utc = $updatedAt WHERE id = $id;"
                )
            )
            {
                AddParameter(touch, "$updatedAt", FormatTimestamp(DateTimeOffset.UtcNow));
                AddParameter(touch, "$id", source.PeriodId.ToString("D"));
                touch.ExecuteNonQuery();
            }

            transaction.Commit();
            _markDirty();
            return GetScheduleCore(source.PeriodId, newVersionId);
        });
    }

    public bool SaveAiRequest(Guid versionId, string sourceText, string interpretationJson, string kind = "generation")
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            ReadVersionRow(connection, transaction, versionId);
            using var insert = Command(
                connection,
                transaction,
                """
                INSERT INTO ai_requests (id, version_id, source_text, interpretation_json, created_at_utc, kind)
                VALUES ($id, $versionId, $sourceText, $interpretation, $createdAt, $kind);
                """
            );
            AddParameter(insert, "$id", Guid.NewGuid().ToString("D"));
            AddParameter(insert, "$versionId", versionId.ToString("D"));
            AddParameter(insert, "$sourceText", sourceText);
            AddParameter(insert, "$interpretation", interpretationJson);
            AddParameter(insert, "$createdAt", FormatTimestamp(DateTimeOffset.UtcNow));
            AddParameter(insert, "$kind", string.IsNullOrWhiteSpace(kind) ? "generation" : kind);
            insert.ExecuteNonQuery();
            transaction.Commit();
            _markDirty();
            return true;
        });
    }

    public void SaveScheduleDescription(
        Guid versionId,
        string language,
        string factualText,
        string? narrativeText,
        bool modelUsed
    )
    {
        var normalizedLanguage = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedLanguage is not ("ru" or "uk" or "en"))
        {
            throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported description language.");
        }

        if (string.IsNullOrWhiteSpace(factualText))
        {
            throw new ArgumentException("Factual text is required.", nameof(factualText));
        }

        Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            ReadVersionRow(connection, transaction, versionId);
            using var insert = Command(
                connection,
                transaction,
                """
                INSERT INTO schedule_descriptions (id, version_id, language, factual_text, narrative_text, model_used, created_at_utc)
                VALUES ($id, $versionId, $language, $factualText, $narrativeText, $modelUsed, $createdAt);
                """
            );
            AddParameter(insert, "$id", Guid.NewGuid().ToString("D"));
            AddParameter(insert, "$versionId", versionId.ToString("D"));
            AddParameter(insert, "$language", normalizedLanguage);
            AddParameter(insert, "$factualText", factualText);
            AddParameter(
                insert,
                "$narrativeText",
                string.IsNullOrWhiteSpace(narrativeText) ? DBNull.Value : narrativeText
            );
            AddParameter(insert, "$modelUsed", modelUsed ? 1 : 0);
            AddParameter(insert, "$createdAt", FormatTimestamp(DateTimeOffset.UtcNow));
            insert.ExecuteNonQuery();
            transaction.Commit();
            _markDirty();
            return true;
        });
    }

    public StoredScheduleDescription? GetLatestScheduleDescription(Guid versionId, string language)
    {
        var normalizedLanguage = (language ?? string.Empty).Trim().ToLowerInvariant();
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var select = Command(
                connection,
                null,
                """
                SELECT id, version_id, language, factual_text, narrative_text, model_used, created_at_utc
                FROM schedule_descriptions
                WHERE version_id = $versionId AND language = $language
                ORDER BY created_at_utc DESC, rowid DESC
                LIMIT 1;
                """
            );
            AddParameter(select, "$versionId", versionId.ToString("D"));
            AddParameter(select, "$language", normalizedLanguage);
            using var reader = select.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return new StoredScheduleDescription(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5) != 0,
                ParseTimestamp(reader.GetString(6))
            );
        });
    }

    public IReadOnlyList<Guid> PrepareRevisionSave()
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            var ids = new List<Guid>();
            using (var select = Command(connection, null, "SELECT id FROM schedule_versions WHERE revision_open = 1;"))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(Guid.Parse(reader.GetString(0)));
                }
            }

            if (ids.Count == 0)
            {
                return (IReadOnlyList<Guid>)ids;
            }

            using var transaction = connection.BeginTransaction();
            using (
                var update = Command(
                    connection,
                    transaction,
                    "UPDATE schedule_versions SET revision_open = 0 WHERE revision_open = 1;"
                )
            )
            {
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return ids;
        });
    }

    public void RestoreOpenRevisions(IReadOnlyList<Guid> versionIds)
    {
        if (versionIds.Count == 0)
        {
            return;
        }

        Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            foreach (var versionId in versionIds.Distinct())
            {
                using var update = Command(
                    connection,
                    transaction,
                    "UPDATE schedule_versions SET revision_open = 1 WHERE id = $id;"
                );
                AddParameter(update, "$id", versionId.ToString("D"));
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return true;
        });
    }

    public ScheduleVersionView RejectVersion(Guid versionId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            if (version.Status != ScheduleVersionStatus.Draft || version.ArchivedAtUtc is not null)
            {
                throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
            }

            using (
                var update = Command(
                    connection,
                    transaction,
                    """
                    UPDATE schedule_versions
                    SET archived_at_utc = $archivedAt, archived_reason = 'rejected', revision_open = 0
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(update, "$archivedAt", FormatTimestamp(DateTimeOffset.UtcNow));
                AddParameter(update, "$id", versionId.ToString("D"));
                update.ExecuteNonQuery();
            }

            TouchPeriod(connection, transaction, version.PeriodId, DateTimeOffset.UtcNow);
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView RestoreVersionAsActive(Guid versionId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var source = ReadVersionRow(connection, transaction, versionId);
            if (source.Status != ScheduleVersionStatus.Archived || source.ArchivedAtUtc is null)
            {
                throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
            }

            var now = DateTimeOffset.UtcNow;
            var nextNumber = ReadNextVersionNumber(connection, transaction, source.PeriodId);
            var newVersionId = Guid.NewGuid();
            var roster = ReadRoster(connection, transaction, versionId);
            var assignments = ReadAssignments(connection, transaction, versionId);
            var conflictCount = ScheduleValidator
                .Validate(source.PeriodYear, source.PeriodMonth, source.Parameters, roster, assignments)
                .Count;

            ArchiveActiveVersions(connection, transaction, source.PeriodId, null, "superseded", now);
            InsertVersion(
                connection,
                transaction,
                newVersionId,
                source.PeriodId,
                nextNumber,
                source.Parameters,
                source.PlanningConfigJson,
                isProposal: false,
                now,
                source.ContextVersionId?.ToString("D"),
                source.ContextFingerprint,
                source.ContextState,
                revisionOpen: true
            );
            CopyRoster(connection, transaction, versionId, newVersionId);
            CopyAssignments(connection, transaction, versionId, newVersionId);
            using (
                var approve = Command(
                    connection,
                    transaction,
                    """
                    UPDATE schedule_versions
                    SET status = 'approved',
                        approved_at_utc = $approvedAt,
                        approved_with_violations = $withViolations,
                        approved_conflict_count = $conflictCount
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(approve, "$approvedAt", FormatTimestamp(now));
                AddParameter(approve, "$withViolations", conflictCount > 0 ? 1 : 0);
                AddParameter(approve, "$conflictCount", conflictCount);
                AddParameter(approve, "$id", newVersionId.ToString("D"));
                approve.ExecuteNonQuery();
            }

            TouchPeriod(connection, transaction, source.PeriodId, now);
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(source.PeriodId, newVersionId);
        });
    }

    private ScheduleVersionView GetScheduleCore(Guid periodId, Guid? versionId)
    {
        using var connection = OpenConnection();
        using (var periodExists = Command(connection, null, "SELECT 1 FROM periods WHERE id = $id LIMIT 1;"))
        {
            AddParameter(periodExists, "$id", periodId.ToString("D"));
            if (periodExists.ExecuteScalar() is null)
            {
                throw new DocumentOperationException(DocumentErrorCode.PeriodNotFound, periodId.ToString("D"));
            }
        }

        Guid targetVersionId;
        if (versionId is Guid explicitVersionId)
        {
            using var check = Command(
                connection,
                null,
                """
                SELECT 1 FROM schedule_versions WHERE id = $versionId AND period_id = $periodId LIMIT 1;
                """
            );
            AddParameter(check, "$versionId", explicitVersionId.ToString("D"));
            AddParameter(check, "$periodId", periodId.ToString("D"));
            if (check.ExecuteScalar() is null)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.VersionNotFound,
                    explicitVersionId.ToString("D")
                );
            }

            targetVersionId = explicitVersionId;
        }
        else
        {
            using var select = Command(
                connection,
                null,
                """
                SELECT id FROM schedule_versions
                WHERE period_id = $periodId
                ORDER BY number DESC
                LIMIT 1;
                """
            );
            AddParameter(select, "$periodId", periodId.ToString("D"));
            var value = select.ExecuteScalar();
            if (value is not string text)
            {
                return null!;
            }

            targetVersionId = Guid.Parse(text);
        }

        var version = ReadVersionRow(connection, null, targetVersionId);
        return BuildVersionView(connection, null, version);
    }

    private ScheduleVersionView BuildVersionView(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        VersionRow version
    )
    {
        return BuildVersionView(connection, transaction, version, new HashSet<Guid>());
    }

    private ScheduleVersionView BuildVersionView(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        VersionRow version,
        HashSet<Guid> visiting
    )
    {
        var roster = ReadRoster(connection, transaction, version.VersionId);
        var assignments = ReadAssignments(connection, transaction, version.VersionId);
        var conflicts = ScheduleValidator.Validate(
            version.PeriodYear,
            version.PeriodMonth,
            version.Parameters,
            roster,
            assignments
        );
        var metrics = ScheduleValidator.CalculateMetrics(
            version.PeriodYear,
            version.PeriodMonth,
            version.Parameters,
            roster,
            assignments
        );

        int? sourceYear = null;
        int? sourceMonth = null;
        int? sourceNumber = null;
        var contextStale = false;
        if (version.ContextVersionId is Guid sourceId)
        {
            if (!visiting.Add(version.VersionId))
            {
                contextStale = true;
            }
            else
            {
                try
                {
                    var sourceRow = TryReadVersionRow(connection, transaction, sourceId);
                    if (sourceRow is null)
                    {
                        contextStale = true;
                    }
                    else
                    {
                        // Compare with the current active schedule of the source period: editing an active
                        // schedule creates a new revision, so the original source row itself stays unchanged.
                        var effectiveRow = ReadActiveVersionRow(connection, transaction, sourceRow.PeriodId)
                            ?? sourceRow;
                        var effectiveView = BuildVersionView(connection, transaction, effectiveRow, visiting);
                        sourceYear = sourceRow.PeriodYear;
                        sourceMonth = sourceRow.PeriodMonth;
                        sourceNumber = sourceRow.Number;
                        var currentFingerprint = ScheduleFingerprint.Compute(effectiveView);
                        contextStale =
                            version.ContextFingerprint is null
                            || !string.Equals(currentFingerprint, version.ContextFingerprint, StringComparison.Ordinal)
                            || effectiveView.IsContextStale;
                    }
                }
                finally
                {
                    visiting.Remove(version.VersionId);
                }
            }
        }

        return new ScheduleVersionView(
            version.PeriodId,
            version.PeriodYear,
            version.PeriodMonth,
            version.VersionId,
            version.Number,
            version.Status,
            version.CreatedAtUtc,
            version.ApprovedAtUtc,
            version.ApprovedWithViolations,
            version.ApprovedConflictCount,
            version.Parameters,
            roster,
            assignments,
            conflicts,
            metrics,
            version.Config,
            version.Report,
            version.IsProposal,
            version.ArchivedAtUtc,
            version.ArchivedReason,
            version.ContextVersionId,
            version.ContextFingerprint,
            sourceYear,
            sourceMonth,
            sourceNumber,
            contextStale
        );
    }

    private void InsertRosterSnapshot(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        DateOnly availableFrom,
        DateOnly availableTo,
        DateTimeOffset now
    )
    {
        var employees = ReadEmployees(connection, transaction, includeArchived: false);
        var sortOrder = 0;
        foreach (var employee in employees)
        {
            using var insert = Command(
                connection,
                transaction,
                """
                INSERT INTO version_employees
                    (version_id, employee_id, last_name, first_name, position, available_from, available_to, sort_order)
                VALUES ($versionId, $employeeId, $lastName, $firstName, $position, $from, $to, $sortOrder);
                """
            );
            AddParameter(insert, "$versionId", versionId.ToString("D"));
            AddParameter(insert, "$employeeId", employee.Id.ToString("D"));
            AddParameter(insert, "$lastName", employee.LastName);
            AddParameter(insert, "$firstName", employee.FirstName);
            AddParameter(insert, "$position", employee.Position);
            AddParameter(insert, "$from", FormatDate(availableFrom));
            AddParameter(insert, "$to", FormatDate(availableTo));
            AddParameter(insert, "$sortOrder", sortOrder++);
            insert.ExecuteNonQuery();
        }
    }

    private static void InsertVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        Guid periodId,
        int number,
        PeriodParameters parameters,
        string planningConfigJson,
        bool isProposal,
        DateTimeOffset now,
        string? contextVersionId = null,
        string? contextFingerprint = null,
        string? contextState = null,
        bool revisionOpen = false
    )
    {
        using var insert = Command(
            connection,
            transaction,
            """
            INSERT INTO schedule_versions
                (id, period_id, number, status, max_shift_minutes, night_start_minute, night_end_minute,
                 created_at_utc, approved_at_utc, approved_with_violations, approved_conflict_count,
                 planning_config_json, calculation_report_json, is_proposal,
                 revision_open, archived_at_utc, archived_reason,
                 context_version_id, context_fingerprint, context_state)
            VALUES ($id, $periodId, $number, 'draft', $maxShift, $nightStart, $nightEnd, $createdAt, NULL, 0, 0,
                    $configJson, NULL, $isProposal,
                    $revisionOpen, NULL, NULL,
                    $contextVersionId, $contextFingerprint, $contextState);
            """
        );
        AddParameter(insert, "$id", versionId.ToString("D"));
        AddParameter(insert, "$periodId", periodId.ToString("D"));
        AddParameter(insert, "$number", number);
        AddParameter(insert, "$maxShift", parameters.MaxShiftMinutes);
        AddParameter(insert, "$nightStart", parameters.NightStartMinute);
        AddParameter(insert, "$nightEnd", parameters.NightEndMinute);
        AddParameter(insert, "$createdAt", FormatTimestamp(now));
        AddParameter(insert, "$configJson", planningConfigJson);
        AddParameter(insert, "$isProposal", isProposal ? 1 : 0);
        AddParameter(insert, "$revisionOpen", revisionOpen ? 1 : 0);
        AddParameter(insert, "$contextVersionId", (object?)contextVersionId ?? DBNull.Value);
        AddParameter(insert, "$contextFingerprint", (object?)contextFingerprint ?? DBNull.Value);
        AddParameter(insert, "$contextState", (object?)contextState ?? DBNull.Value);
        insert.ExecuteNonQuery();
    }

    private static int ReadNextVersionNumber(SqliteConnection connection, SqliteTransaction transaction, Guid periodId)
    {
        using var maxNumber = Command(
            connection,
            transaction,
            """
            SELECT COALESCE(MAX(number), 0) + 1 FROM schedule_versions WHERE period_id = $periodId;
            """
        );
        AddParameter(maxNumber, "$periodId", periodId.ToString("D"));
        return Convert.ToInt32(maxNumber.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string ReadInheritedConfigJson(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT v.planning_config_json
            FROM schedule_versions v
            JOIN periods p ON p.id = v.period_id
            WHERE v.status = 'approved'
              AND v.archived_at_utc IS NULL
              AND v.planning_config_json IS NOT NULL
            ORDER BY p.year DESC, p.month DESC, v.number DESC
            LIMIT 1;
            """
        );
        return command.ExecuteScalar() is string json && !string.IsNullOrWhiteSpace(json)
            ? json
            : SerializeConfig(PlanningConfig.CreateDefault());
    }

    private static void ArchiveActiveVersions(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid periodId,
        Guid? exceptVersionId,
        string reason,
        DateTimeOffset now
    )
    {
        using var command = Command(
            connection,
            transaction,
            """
            UPDATE schedule_versions
            SET archived_at_utc = $archivedAt,
                archived_reason = $reason,
                revision_open = 0
            WHERE period_id = $periodId
              AND status = 'approved'
              AND archived_at_utc IS NULL
              AND ($exceptId IS NULL OR id <> $exceptId);
            """
        );
        AddParameter(command, "$archivedAt", FormatTimestamp(now));
        AddParameter(command, "$reason", reason);
        AddParameter(command, "$periodId", periodId.ToString("D"));
        AddParameter(command, "$exceptId", exceptVersionId is Guid id ? id.ToString("D") : DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static void TouchPeriod(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid periodId,
        DateTimeOffset now
    )
    {
        using var command = Command(
            connection,
            transaction,
            "UPDATE periods SET updated_at_utc = $updatedAt WHERE id = $id;"
        );
        AddParameter(command, "$updatedAt", FormatTimestamp(now));
        AddParameter(command, "$id", periodId.ToString("D"));
        command.ExecuteNonQuery();
    }

    private static void CopyRoster(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid sourceVersionId,
        Guid targetVersionId
    )
    {
        using var copyRoster = Command(
            connection,
            transaction,
            """
            INSERT INTO version_employees
                (version_id, employee_id, last_name, first_name, position, available_from, available_to, sort_order)
            SELECT $newVersionId, employee_id, last_name, first_name, position, available_from, available_to, sort_order
            FROM version_employees
            WHERE version_id = $sourceVersionId;
            """
        );
        AddParameter(copyRoster, "$newVersionId", targetVersionId.ToString("D"));
        AddParameter(copyRoster, "$sourceVersionId", sourceVersionId.ToString("D"));
        copyRoster.ExecuteNonQuery();
    }

    private static void CopyAssignments(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid sourceVersionId,
        Guid targetVersionId
    )
    {
        using var copyAssignments = Command(
            connection,
            transaction,
            """
            INSERT INTO assignments (version_id, employee_id, work_date, status, start_minute, duration_minutes)
            SELECT $newVersionId, employee_id, work_date, status, start_minute, duration_minutes
            FROM assignments
            WHERE version_id = $sourceVersionId;
            """
        );
        AddParameter(copyAssignments, "$newVersionId", targetVersionId.ToString("D"));
        AddParameter(copyAssignments, "$sourceVersionId", sourceVersionId.ToString("D"));
        copyAssignments.ExecuteNonQuery();
    }

    /// <summary>
    /// Drafts are edited in place. An active (approved) version is editable too; before the first
    /// edit after a save it is cloned into a new active revision, and the previous state is archived.
    /// </summary>
    private static VersionRow EnsureWritableVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        VersionRow version
    )
    {
        if (version.ArchivedAtUtc is not null || version.Status == ScheduleVersionStatus.Archived)
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, version.VersionId.ToString("D"));
        }

        if (version.Status == ScheduleVersionStatus.Draft)
        {
            return version;
        }

        if (version.RevisionOpen)
        {
            return version;
        }

        var now = DateTimeOffset.UtcNow;
        var newVersionId = Guid.NewGuid();
        var nextNumber = ReadNextVersionNumber(connection, transaction, version.PeriodId);
        using (
            var insert = Command(
                connection,
                transaction,
                """
                INSERT INTO schedule_versions
                    (id, period_id, number, status, max_shift_minutes, night_start_minute, night_end_minute,
                     created_at_utc, approved_at_utc, approved_with_violations, approved_conflict_count,
                     planning_config_json, calculation_report_json, is_proposal,
                     revision_open, archived_at_utc, archived_reason,
                     context_version_id, context_fingerprint, context_state)
                VALUES ($id, $periodId, $number, 'approved', $maxShift, $nightStart, $nightEnd,
                        $createdAt, $approvedAt, $withViolations, $conflictCount,
                        $configJson, NULL, 0,
                        1, NULL, NULL,
                        $contextVersionId, $contextFingerprint, $contextState);
                """
            )
        )
        {
            AddParameter(insert, "$id", newVersionId.ToString("D"));
            AddParameter(insert, "$periodId", version.PeriodId.ToString("D"));
            AddParameter(insert, "$number", nextNumber);
            AddParameter(insert, "$maxShift", version.Parameters.MaxShiftMinutes);
            AddParameter(insert, "$nightStart", version.Parameters.NightStartMinute);
            AddParameter(insert, "$nightEnd", version.Parameters.NightEndMinute);
            AddParameter(insert, "$createdAt", FormatTimestamp(now));
            AddParameter(insert, "$approvedAt", FormatTimestamp(version.ApprovedAtUtc ?? now));
            AddParameter(insert, "$withViolations", version.ApprovedWithViolations ? 1 : 0);
            AddParameter(insert, "$conflictCount", version.ApprovedConflictCount);
            AddParameter(insert, "$configJson", version.PlanningConfigJson);
            AddParameter(
                insert,
                "$contextVersionId",
                version.ContextVersionId is Guid contextId ? contextId.ToString("D") : DBNull.Value
            );
            AddParameter(insert, "$contextFingerprint", (object?)version.ContextFingerprint ?? DBNull.Value);
            AddParameter(insert, "$contextState", (object?)version.ContextState ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        CopyRoster(connection, transaction, version.VersionId, newVersionId);
        CopyAssignments(connection, transaction, version.VersionId, newVersionId);

        using (
            var archive = Command(
                connection,
                transaction,
                """
                UPDATE schedule_versions
                SET archived_at_utc = $archivedAt, archived_reason = 'revision', revision_open = 0
                WHERE id = $id;
                """
            )
        )
        {
            AddParameter(archive, "$archivedAt", FormatTimestamp(now));
            AddParameter(archive, "$id", version.VersionId.ToString("D"));
            archive.ExecuteNonQuery();
        }

        return ReadVersionRow(connection, transaction, newVersionId);
    }

    private List<VersionSummary> ReadVersionSummaries(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid periodId
    )
    {
        var versions = new List<VersionSummary>();
        using var command = Command(
            connection,
            transaction,
            """
            SELECT id, number, status, created_at_utc, approved_at_utc, approved_with_violations, approved_conflict_count,
                   is_proposal, calculation_report_json IS NOT NULL, archived_at_utc, archived_reason
            FROM schedule_versions
            WHERE period_id = $periodId
            ORDER BY number DESC;
            """
        );
        AddParameter(command, "$periodId", periodId.ToString("D"));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var archivedAt = reader.IsDBNull(9) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(9));
            var archivedReason = reader.IsDBNull(10) ? null : reader.GetString(10);
            var status = archivedAt is not null
                ? ScheduleVersionStatus.Archived
                : ParseVersionStatus(reader.GetString(2));
            versions.Add(
                new VersionSummary(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetInt32(1),
                    status,
                    ParseTimestamp(reader.GetString(3)),
                    reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
                    reader.GetInt32(5) != 0,
                    reader.GetInt32(6),
                    reader.GetInt32(7) != 0,
                    reader.GetInt32(8) != 0,
                    archivedAt,
                    archivedReason
                )
            );
        }

        return versions;
    }

    private static VersionRow ReadVersionRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid versionId
    )
    {
        return TryReadVersionRow(connection, transaction, versionId)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, versionId.ToString("D"));
    }

    private static VersionRow? ReadActiveVersionRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid periodId
    )
    {
        using var select = Command(
            connection,
            transaction,
            """
            SELECT id FROM schedule_versions
            WHERE period_id = $periodId AND status = 'approved' AND archived_at_utc IS NULL
            ORDER BY number DESC
            LIMIT 1;
            """
        );
        AddParameter(select, "$periodId", periodId.ToString("D"));
        return select.ExecuteScalar() is string id ? TryReadVersionRow(connection, transaction, Guid.Parse(id)) : null;
    }

    private static VersionRow? TryReadVersionRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid versionId
    )
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT v.id, v.period_id, p.year, p.month, v.number, v.status,
                   v.max_shift_minutes, v.night_start_minute, v.night_end_minute,
                   v.created_at_utc, v.approved_at_utc, v.approved_with_violations, v.approved_conflict_count,
                   v.planning_config_json, v.calculation_report_json, v.is_proposal,
                   v.archived_at_utc, v.archived_reason, v.revision_open,
                   v.context_version_id, v.context_fingerprint, v.context_state
            FROM schedule_versions v
            JOIN periods p ON p.id = v.period_id
            WHERE v.id = $id;
            """
        );
        AddParameter(command, "$id", versionId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var configJson = reader.IsDBNull(13) ? SerializeConfig(PlanningConfig.CreateDefault()) : reader.GetString(13);
        var config = DeserializeConfig(configJson);
        var report = reader.IsDBNull(14) ? null : DeserializeReport(reader.GetString(14));
        var archivedAt = reader.IsDBNull(16) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(16));
        var rawStatus = ParseVersionStatus(reader.GetString(5));
        var status = archivedAt is not null ? ScheduleVersionStatus.Archived : rawStatus;

        return new VersionRow(
            Guid.Parse(reader.GetString(0)),
            Guid.Parse(reader.GetString(1)),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            status,
            new PeriodParameters(reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8)),
            ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
            reader.GetInt32(11) != 0,
            reader.GetInt32(12),
            configJson,
            config,
            report,
            reader.GetInt32(15) != 0,
            archivedAt,
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.GetInt32(18) != 0,
            reader.IsDBNull(19) ? (Guid?)null : Guid.Parse(reader.GetString(19)),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : reader.GetString(21)
        );
    }

    private List<VersionEmployee> ReadRoster(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid versionId
    )
    {
        var roster = new List<VersionEmployee>();
        using var command = Command(
            connection,
            transaction,
            """
            SELECT employee_id, last_name, first_name, position, available_from, available_to, sort_order
            FROM version_employees
            WHERE version_id = $versionId
            ORDER BY sort_order, employee_id;
            """
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            roster.Add(
                new VersionEmployee(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    ParseDate(reader.GetString(4)),
                    ParseDate(reader.GetString(5)),
                    reader.GetInt32(6)
                )
            );
        }

        return roster;
    }

    private Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> ReadAssignments(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid versionId
    )
    {
        var assignments = new Dictionary<(Guid, DateOnly), ScheduleAssignment>();
        using var command = Command(
            connection,
            transaction,
            """
            SELECT employee_id, work_date, status, start_minute, duration_minutes
            FROM assignments
            WHERE version_id = $versionId;
            """
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var employeeId = Guid.Parse(reader.GetString(0));
            var date = ParseDate(reader.GetString(1));
            var status = ParseAssignmentStatus(reader.GetString(2));
            int? start = reader.IsDBNull(3) ? null : reader.GetInt32(3);
            int? duration = reader.IsDBNull(4) ? null : reader.GetInt32(4);
            assignments[(employeeId, date)] = new ScheduleAssignment(status, start, duration);
        }

        return assignments;
    }

    private static List<Employee> ReadEmployees(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        bool includeArchived
    )
    {
        var employees = new List<Employee>();
        var sql =
            """
                SELECT id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc
                FROM employees
                """
            + (includeArchived ? string.Empty : " WHERE archived_at_utc IS NULL")
            + " ORDER BY last_name COLLATE NOCASE, first_name COLLATE NOCASE, id;";
        using var command = Command(connection, transaction, sql);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            employees.Add(ReadEmployeeFromReader(reader));
        }

        return employees;
    }

    private static Employee? ReadEmployee(SqliteConnection connection, SqliteTransaction? transaction, Guid employeeId)
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc
            FROM employees
            WHERE id = $id;
            """
        );
        AddParameter(command, "$id", employeeId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadEmployeeFromReader(reader) : null;
    }

    private static Employee ReadEmployeeFromReader(SqliteDataReader reader)
    {
        return new Employee(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            ParseTimestamp(reader.GetString(4)),
            ParseTimestamp(reader.GetString(5)),
            reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6))
        );
    }

    private static bool RosterContains(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        Guid employeeId
    )
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT 1 FROM version_employees WHERE version_id = $versionId AND employee_id = $employeeId LIMIT 1;
            """
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        AddParameter(command, "$employeeId", employeeId.ToString("D"));
        return command.ExecuteScalar() is not null;
    }

    private static bool HasAssignments(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        Guid employeeId
    )
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT 1 FROM assignments WHERE version_id = $versionId AND employee_id = $employeeId LIMIT 1;
            """
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        AddParameter(command, "$employeeId", employeeId.ToString("D"));
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureDraft(VersionRow version)
    {
        if (version.Status != ScheduleVersionStatus.Draft)
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, version.VersionId.ToString("D"));
        }
    }

    private static void ValidateEmployeeFields(string lastName, string firstName, string position)
    {
        if (
            !EmployeeFieldPolicy.TryNormalize(lastName, out _)
            || !EmployeeFieldPolicy.TryNormalize(firstName, out _)
            || !EmployeeFieldPolicy.TryNormalize(position, out _)
        )
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidEmployeeData);
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(SqliteFile.ConnectionString(_databasePath));
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void AddParameter(SqliteCommand command, string name, object value)
    {
        command.Parameters.AddWithValue(name, value);
    }

    private T Wrap<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (DocumentOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, _databasePath);
        }
    }

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatTimestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    private static string ToStorage(AssignmentStatus status) =>
        status switch
        {
            AssignmentStatus.Work => "work",
            AssignmentStatus.DayOff => "day_off",
            AssignmentStatus.Vacation => "vacation",
            AssignmentStatus.SickLeave => "sick_leave",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };

    private static AssignmentStatus ParseAssignmentStatus(string value) =>
        value switch
        {
            "work" => AssignmentStatus.Work,
            "day_off" => AssignmentStatus.DayOff,
            "vacation" => AssignmentStatus.Vacation,
            "sick_leave" => AssignmentStatus.SickLeave,
            _ => throw new InvalidOperationException("Unknown assignment status: " + value),
        };

    private static ScheduleVersionStatus ParseVersionStatus(string value) =>
        value switch
        {
            "draft" => ScheduleVersionStatus.Draft,
            "approved" => ScheduleVersionStatus.Approved,
            "archived" => ScheduleVersionStatus.Archived,
            _ => throw new InvalidOperationException("Unknown version status: " + value),
        };

    private static string SerializeConfig(PlanningConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    private static PlanningConfig DeserializeConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return PlanningConfig.CreateDefault();
        }

        return JsonSerializer.Deserialize<PlanningConfig>(json, JsonOptions) ?? PlanningConfig.CreateDefault();
    }

    private static SolverReport? DeserializeReport(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<SolverReport>(json, JsonOptions);
    }

    private sealed record VersionRow(
        Guid VersionId,
        Guid PeriodId,
        int PeriodYear,
        int PeriodMonth,
        int Number,
        ScheduleVersionStatus Status,
        PeriodParameters Parameters,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset? ApprovedAtUtc,
        bool ApprovedWithViolations,
        int ApprovedConflictCount,
        string PlanningConfigJson,
        PlanningConfig Config,
        SolverReport? Report,
        bool IsProposal,
        DateTimeOffset? ArchivedAtUtc,
        string? ArchivedReason,
        bool RevisionOpen,
        Guid? ContextVersionId,
        string? ContextFingerprint,
        string? ContextState
    );
}
