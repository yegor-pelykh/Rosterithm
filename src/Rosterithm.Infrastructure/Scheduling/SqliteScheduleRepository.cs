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
            int sortOrder;
            using (
                var maxSortOrder = Command(
                    connection,
                    transaction,
                    "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM employees;"
                )
            )
            {
                sortOrder = Convert.ToInt32(maxSortOrder.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            using (
                var command = Command(
                    connection,
                    transaction,
                    """
                    INSERT INTO employees (id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc, sort_order)
                    VALUES ($id, $lastName, $firstName, $position, $createdAt, $updatedAt, NULL, $sortOrder);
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
                AddParameter(command, "$sortOrder", sortOrder);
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

            MoveEmployeeInOrder(connection, transaction, employeeId, toFront: false);

            transaction.Commit();
            _markDirty();
            return archived;
        });
    }

    public Employee RestoreEmployee(Guid employeeId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var existing = ReadEmployee(connection, transaction, employeeId)
                ?? throw new DocumentOperationException(DocumentErrorCode.EmployeeNotFound, employeeId.ToString("D"));
            if (!existing.IsArchived)
            {
                return existing;
            }

            var restored = existing.Restore(DateTimeOffset.UtcNow);
            using (
                var command = Command(
                    connection,
                    transaction,
                    """
                    UPDATE employees
                    SET archived_at_utc = NULL, updated_at_utc = $updatedAt
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(command, "$updatedAt", FormatTimestamp(restored.UpdatedAtUtc));
                AddParameter(command, "$id", employeeId.ToString("D"));
                command.ExecuteNonQuery();
            }

            MoveEmployeeInOrder(connection, transaction, employeeId, toFront: true);

            transaction.Commit();
            _markDirty();
            return restored;
        });
    }

    public void ReorderEmployees(IReadOnlyList<Guid> orderedEmployeeIds)
    {
        Wrap(() =>
        {
            var requested = orderedEmployeeIds?.ToList() ?? [];
            if (requested.Distinct().Count() != requested.Count)
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidEmployeeData, "duplicate_employee_order");
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var existingOrder = ReadEmployeeOrder(connection, transaction);

            var existingSet = existingOrder.ToHashSet();
            foreach (var employeeId in requested)
            {
                if (!existingSet.Contains(employeeId))
                {
                    throw new DocumentOperationException(DocumentErrorCode.EmployeeNotFound, employeeId.ToString("D"));
                }
            }

            var requestedSet = requested.ToHashSet();
            var finalOrder = requested
                .Concat(existingOrder.Where(employeeId => !requestedSet.Contains(employeeId)))
                .ToList();
            if (finalOrder.SequenceEqual(existingOrder))
            {
                return true;
            }

            ApplyEmployeeOrder(connection, transaction, finalOrder);

            transaction.Commit();
            _markDirty();
            return true;
        });
    }

    private static List<Guid> ReadEmployeeOrder(SqliteConnection connection, SqliteTransaction transaction)
    {
        var order = new List<Guid>();
        using var select = Command(
            connection,
            transaction,
            """
            SELECT id
            FROM employees
            ORDER BY sort_order, last_name COLLATE NOCASE, first_name COLLATE NOCASE, id;
            """
        );
        using var reader = select.ExecuteReader();
        while (reader.Read())
        {
            order.Add(Guid.Parse(reader.GetString(0)));
        }

        return order;
    }

    private static void MoveEmployeeInOrder(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid employeeId,
        bool toFront
    )
    {
        var order = ReadEmployeeOrder(connection, transaction);
        if (!order.Remove(employeeId))
        {
            return;
        }

        if (toFront)
        {
            order.Insert(0, employeeId);
        }
        else
        {
            order.Add(employeeId);
        }

        ApplyEmployeeOrder(connection, transaction, order);
    }

    private static void ApplyEmployeeOrder(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<Guid> orderedEmployeeIds
    )
    {
        for (var index = 0; index < orderedEmployeeIds.Count; index++)
        {
            using (
                var update = Command(
                    connection,
                    transaction,
                    "UPDATE employees SET sort_order = $sortOrder WHERE id = $id;"
                )
            )
            {
                AddParameter(update, "$sortOrder", index);
                AddParameter(update, "$id", orderedEmployeeIds[index].ToString("D"));
                update.ExecuteNonQuery();
            }
        }

        using (
            var updateRosterOrder = Command(
                connection,
                transaction,
                """
                UPDATE version_employees
                SET sort_order = (
                    SELECT e.sort_order
                    FROM employees e
                    WHERE e.id = version_employees.employee_id
                )
                WHERE version_id IN (
                        SELECT id FROM schedule_versions WHERE archived_at_utc IS NULL
                    )
                  AND EXISTS (
                        SELECT 1 FROM employees e WHERE e.id = version_employees.employee_id
                    );
                """
            )
        )
        {
            updateRosterOrder.ExecuteNonQuery();
        }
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
        return Wrap(() => CreatePeriodCore(year, month, null, null));
    }

    public ScheduleVersionView CreatePeriodWithSetup(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<ScheduleAssignmentEdit> assignments
    )
    {
        return Wrap(() => CreatePeriodCore(year, month, config, assignments ?? []));
    }

    private ScheduleVersionView CreatePeriodCore(
        int year,
        int month,
        PlanningConfig? config,
        IReadOnlyList<ScheduleAssignmentEdit>? assignments
    )
    {
        if (year is < 1900 or > 2200 || month is < 1 or > 12)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPeriodParameters, $"{year}-{month}");
        }

        var now = DateTimeOffset.UtcNow;
        var periodId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var periodStart = ScheduleValidator.GetPeriodStart(year, month);
        var periodEndExclusive = ScheduleValidator.GetPeriodEndExclusive(year, month);
        var periodEnd = periodEndExclusive.AddDays(-1);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        string? existingPeriodId = null;
        using (
            var exists = Command(
                connection,
                transaction,
                "SELECT id FROM periods WHERE year = $year AND month = $month LIMIT 1;"
            )
        )
        {
            AddParameter(exists, "$year", year);
            AddParameter(exists, "$month", month);
            existingPeriodId = exists.ExecuteScalar() as string;
        }

        if (existingPeriodId is not null)
        {
            using (
                var liveVersion = Command(
                    connection,
                    transaction,
                    """
                    SELECT 1 FROM schedule_versions
                    WHERE period_id = $periodId AND archived_at_utc IS NULL
                    LIMIT 1;
                    """
                )
            )
            {
                AddParameter(liveVersion, "$periodId", existingPeriodId);
                if (liveVersion.ExecuteScalar() is not null)
                {
                    throw new DocumentOperationException(DocumentErrorCode.PeriodAlreadyExists, $"{year}-{month:00}");
                }
            }

            using var deleteDeadPeriod = Command(connection, transaction, "DELETE FROM periods WHERE id = $periodId;");
            AddParameter(deleteDeadPeriod, "$periodId", existingPeriodId);
            deleteDeadPeriod.ExecuteNonQuery();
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
            SerializeConfig(PlanningConfig.CreateDefault()),
            now
        );
        InsertRosterSnapshot(connection, transaction, versionId, periodStart, periodEnd, now);
        var roster = ReadRoster(connection, transaction, versionId);
        var rosterIds = roster.Select(employee => employee.EmployeeId).ToHashSet();
        PlanningConfig effectiveConfig;
        if (config is null)
        {
            effectiveConfig = ReadInheritedConfig(connection, transaction, roster, periodStart, periodEnd);
        }
        else
        {
            if (
                !PlanningConfigValidator.TryValidate(
                    config,
                    periodStart.Year,
                    periodStart.Month,
                    rosterIds,
                    out var configError
                )
            )
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, configError.ToString());
            }

            effectiveConfig = config;
        }

        using (
            var updateConfig = Command(
                connection,
                transaction,
                "UPDATE schedule_versions SET planning_config_json = $json WHERE id = $id;"
            )
        )
        {
            AddParameter(updateConfig, "$json", SerializeConfig(effectiveConfig));
            AddParameter(updateConfig, "$id", versionId.ToString("D"));
            updateConfig.ExecuteNonQuery();
        }

        if (assignments is not null)
        {
            foreach (var edit in assignments)
            {
                if (!ScheduleTimeRules.IsValidAssignment(edit.Assignment))
                {
                    throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment);
                }

                if (edit.Date < periodStart || edit.Date >= periodEndExclusive)
                {
                    throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "date_out_of_period");
                }

                if (!rosterIds.Contains(edit.EmployeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeNotFound,
                        edit.EmployeeId.ToString("D")
                    );
                }

                WriteAssignment(connection, transaction, versionId, edit.EmployeeId, edit.Date, edit.Assignment);
            }
        }

        transaction.Commit();
        _markDirty();
        return GetScheduleCore(periodId, versionId);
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
            var periodStart = ScheduleValidator.GetPeriodStart(version.PeriodYear, version.PeriodMonth);
            var periodEndExclusive = ScheduleValidator.GetPeriodEndExclusive(version.PeriodYear, version.PeriodMonth);
            if (date < periodStart || date >= periodEndExclusive)
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "date_out_of_period");
            }

            if (!RosterContains(connection, transaction, version.VersionId, employeeId))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.RosterEmployeeNotFound,
                    employeeId.ToString("D")
                );
            }

            EnsureNotArchivedForEdit(version);
            var existing = ReadAssignment(connection, transaction, version.VersionId, employeeId, date);
            if (Equals(existing, assignment))
            {
                transaction.Commit();
                return GetScheduleCore(version.PeriodId, version.VersionId);
            }

            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            WriteAssignment(connection, transaction, versionId, employeeId, date, assignment);

            using (var clearReport = Command(connection, transaction, ClearCalculationReportSql))
            {
                AddParameter(clearReport, "$versionId", versionId.ToString("D"));
                clearReport.ExecuteNonQuery();
            }

            TouchPeriod(connection, transaction, version.PeriodId, DateTimeOffset.UtcNow);
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView SetAssignments(
        Guid versionId,
        IReadOnlyList<ScheduleAssignmentEdit> edits,
        string? expectedSourceFingerprint = null
    )
    {
        return Wrap(() =>
        {
            var editList = edits?.ToList() ?? [];
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            var periodStart = ScheduleValidator.GetPeriodStart(version.PeriodYear, version.PeriodMonth);
            var periodEndExclusive = ScheduleValidator.GetPeriodEndExclusive(version.PeriodYear, version.PeriodMonth);

            foreach (var edit in editList)
            {
                if (!ScheduleTimeRules.IsValidAssignment(edit.Assignment))
                {
                    throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment);
                }

                if (edit.Date < periodStart || edit.Date >= periodEndExclusive)
                {
                    throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "date_out_of_period");
                }

                if (!RosterContains(connection, transaction, version.VersionId, edit.EmployeeId))
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.RosterEmployeeNotFound,
                        edit.EmployeeId.ToString("D")
                    );
                }
            }

            EnsureNotArchivedForEdit(version);
            EnsureExpectedSourceFingerprint(connection, transaction, version, expectedSourceFingerprint);
            var existing = ReadAssignments(connection, transaction, version.VersionId);
            var proposed = new Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment>(existing);
            foreach (var edit in editList)
            {
                var key = (edit.EmployeeId, edit.Date);
                if (edit.Assignment is null)
                {
                    proposed.Remove(key);
                }
                else
                {
                    proposed[key] = edit.Assignment;
                }
            }

            if (SameAssignments(existing, proposed))
            {
                transaction.Commit();
                return GetScheduleCore(version.PeriodId, version.VersionId);
            }

            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            foreach (var edit in editList)
            {
                WriteAssignment(connection, transaction, versionId, edit.EmployeeId, edit.Date, edit.Assignment);
            }

            using (var clearReport = Command(connection, transaction, ClearCalculationReportSql))
            {
                AddParameter(clearReport, "$versionId", versionId.ToString("D"));
                clearReport.ExecuteNonQuery();
            }

            TouchPeriod(connection, transaction, version.PeriodId, DateTimeOffset.UtcNow);
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(version.PeriodId, versionId);
        });
    }

    public ScheduleVersionView ClearAssignments(Guid versionId)
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            EnsureNotArchivedForEdit(version);
            if (!HasAnyAssignments(connection, transaction, version.VersionId))
            {
                transaction.Commit();
                return GetScheduleCore(version.PeriodId, version.VersionId);
            }

            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;

            using var delete = Command(
                connection,
                transaction,
                "DELETE FROM assignments WHERE version_id = $versionId;"
            );
            AddParameter(delete, "$versionId", versionId.ToString("D"));
            delete.ExecuteNonQuery();

            using (var clearReport = Command(connection, transaction, ClearCalculationReportSql))
            {
                AddParameter(clearReport, "$versionId", versionId.ToString("D"));
                clearReport.ExecuteNonQuery();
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
                source.PlanningConfigJson,
                DateTimeOffset.UtcNow,
                source.ContextVersionId?.ToString("D"),
                source.ContextFingerprint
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

    public ScheduleVersionView UpdateDraftSettings(Guid versionId, RosterEdit rosterEdit)
    {
        return Wrap(() =>
        {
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
                var currentRoster = ReadRoster(connection, transaction, versionId);
                foreach (var entry in currentRoster)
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

            if (rosterEdit.OrderedEmployeeIds is { Count: > 0 } orderedEmployeeIds)
            {
                var currentRoster = ReadRoster(connection, transaction, versionId);
                var currentIds = currentRoster.Select(employee => employee.EmployeeId).ToHashSet();
                var requestedIds = orderedEmployeeIds.ToList();
                if (
                    requestedIds.Distinct().Count() != requestedIds.Count
                    || requestedIds.Any(employeeId => !currentIds.Contains(employeeId))
                )
                {
                    throw new DocumentOperationException(DocumentErrorCode.InvalidRoster);
                }

                var requestedSet = requestedIds.ToHashSet();
                var finalOrder = requestedIds
                    .Concat(
                        currentRoster
                            .Where(employee => !requestedSet.Contains(employee.EmployeeId))
                            .Select(employee => employee.EmployeeId)
                    )
                    .ToList();
                for (var index = 0; index < finalOrder.Count; index++)
                {
                    using var updateOrder = Command(
                        connection,
                        transaction,
                        "UPDATE version_employees SET sort_order = $sortOrder WHERE version_id = $versionId AND employee_id = $employeeId;"
                    );
                    AddParameter(updateOrder, "$sortOrder", index);
                    AddParameter(updateOrder, "$versionId", versionId.ToString("D"));
                    AddParameter(updateOrder, "$employeeId", finalOrder[index].ToString("D"));
                    updateOrder.ExecuteNonQuery();
                }
            }

            var updatedRoster = ReadRoster(connection, transaction, versionId);
            var rosterEmployeeIds = updatedRoster.Select(employee => employee.EmployeeId).ToHashSet();
            var rosterPositions = updatedRoster.Select(employee => employee.Position).ToHashSet(StringComparer.Ordinal);
            var config = version.Config;
            var positions = config
                .Demand.Positions.Where(position => rosterPositions.Contains(position.Position))
                .ToArray();
            var cycles = config.Cycles.Where(cycle => rosterEmployeeIds.Contains(cycle.EmployeeId)).ToArray();
            var jointRules = config
                .JointRules.Where(rule =>
                    rosterEmployeeIds.Contains(rule.FirstEmployeeId)
                    && rosterEmployeeIds.Contains(rule.SecondEmployeeId)
                )
                .ToArray();
            var preferences = config
                .Preferences.Where(preference => rosterEmployeeIds.Contains(preference.EmployeeId))
                .ToArray();
            if (
                positions.Length != config.Demand.Positions.Count
                || cycles.Length != config.Cycles.Count
                || jointRules.Length != config.JointRules.Count
                || preferences.Length != config.Preferences.Count
            )
            {
                var cleanedConfig = config with
                {
                    Demand = config.Demand with { Positions = positions },
                    Cycles = cycles,
                    JointRules = jointRules,
                    Preferences = preferences,
                };
                using var updateConfig = Command(
                    connection,
                    transaction,
                    "UPDATE schedule_versions SET planning_config_json = $json WHERE id = $id;"
                );
                AddParameter(updateConfig, "$json", SerializeConfig(cleanedConfig));
                AddParameter(updateConfig, "$id", versionId.ToString("D"));
                updateConfig.ExecuteNonQuery();
            }

            using (var clearReport = Command(connection, transaction, ClearCalculationReportSql))
            {
                AddParameter(clearReport, "$versionId", versionId.ToString("D"));
                clearReport.ExecuteNonQuery();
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

    public ScheduleVersionView SavePlanningConfig(
        Guid versionId,
        PlanningConfig config,
        string? expectedSourceFingerprint = null
    )
    {
        return Wrap(() =>
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            var version = ReadVersionRow(connection, transaction, versionId);
            EnsureExpectedSourceFingerprint(connection, transaction, version, expectedSourceFingerprint);
            version = EnsureWritableVersion(connection, transaction, version);
            versionId = version.VersionId;
            var rosterIds = ReadRoster(connection, transaction, versionId)
                .Select(employee => employee.EmployeeId)
                .ToHashSet();
            if (
                !PlanningConfigValidator.TryValidate(
                    config,
                    version.PeriodYear,
                    version.PeriodMonth,
                    rosterIds,
                    out var error
                )
            )
            {
                throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, error.ToString());
            }

            using (
                var update = Command(
                    connection,
                    transaction,
                    "UPDATE schedule_versions SET planning_config_json = $json, calculation_report_json = NULL WHERE id = $id;"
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
        ScheduleContextInfo? context = null,
        CancellationToken cancellationToken = default,
        string? expectedSourceFingerprint = null
    )
    {
        return Wrap(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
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

            EnsureExpectedSourceFingerprint(connection, transaction, source, expectedSourceFingerprint);
            var roster = ReadRoster(connection, transaction, sourceVersionId);
            var rosterById = roster.ToDictionary(employee => employee.EmployeeId);
            if (
                !PlanningConfigValidator.TryValidate(
                    config,
                    source.PeriodYear,
                    source.PeriodMonth,
                    rosterById.Keys.ToHashSet(),
                    out var configError
                )
            )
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

            var configJson = SerializeConfig(config);
            var reportJson = JsonSerializer.Serialize(report, JsonOptions);
            if (source.Status == ScheduleVersionStatus.Draft)
            {
                using (
                    var deleteWork = Command(
                        connection,
                        transaction,
                        "DELETE FROM assignments WHERE version_id = $id AND status = 'work';"
                    )
                )
                {
                    AddParameter(deleteWork, "$id", sourceVersionId.ToString("D"));
                    deleteWork.ExecuteNonQuery();
                }

                using (
                    var update = Command(
                        connection,
                        transaction,
                        """
                        UPDATE schedule_versions
                        SET planning_config_json = $configJson,
                            calculation_report_json = $reportJson,
                            context_version_id = $contextVersionId,
                            context_fingerprint = $contextFingerprint
                        WHERE id = $id AND status = 'draft' AND archived_at_utc IS NULL;
                        """
                    )
                )
                {
                    AddParameter(update, "$configJson", configJson);
                    AddParameter(update, "$reportJson", reportJson);
                    AddParameter(
                        update,
                        "$contextVersionId",
                        (object?)context?.SourceVersionId?.ToString("D") ?? DBNull.Value
                    );
                    AddParameter(update, "$contextFingerprint", (object?)context?.SourceFingerprint ?? DBNull.Value);
                    AddParameter(update, "$id", sourceVersionId.ToString("D"));
                    if (update.ExecuteNonQuery() != 1)
                    {
                        throw new DocumentOperationException(
                            DocumentErrorCode.VersionNotEditable,
                            sourceVersionId.ToString("D")
                        );
                    }
                }

                InsertWorkAssignments(connection, transaction, sourceVersionId, workAssignments);
                TouchPeriod(connection, transaction, source.PeriodId, DateTimeOffset.UtcNow);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                _markDirty();
                return GetScheduleCore(source.PeriodId, sourceVersionId);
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
                configJson,
                DateTimeOffset.UtcNow,
                context?.SourceVersionId?.ToString("D"),
                context?.SourceFingerprint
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
                AddParameter(setReport, "$report", reportJson);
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

            InsertWorkAssignments(connection, transaction, newVersionId, workAssignments);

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

            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            _markDirty();
            return GetScheduleCore(source.PeriodId, newVersionId);
        });
    }

    private static void InsertWorkAssignments(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> workAssignments
    )
    {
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
            AddParameter(insert, "$versionId", versionId.ToString("D"));
            AddParameter(insert, "$employeeId", key.EmployeeId.ToString("D"));
            AddParameter(insert, "$date", FormatDate(key.Date));
            AddParameter(insert, "$startMinute", assignment.StartMinute!.Value);
            AddParameter(insert, "$durationMinutes", assignment.DurationMinutes!.Value);
            insert.ExecuteNonQuery();
        }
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

    public ScheduleVersionView? RejectVersion(Guid versionId)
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
                    SET archived_at_utc = $archivedAt, archived_reason = 'rejected'
                    WHERE id = $id;
                    """
                )
            )
            {
                AddParameter(update, "$archivedAt", FormatTimestamp(DateTimeOffset.UtcNow));
                AddParameter(update, "$id", versionId.ToString("D"));
                update.ExecuteNonQuery();
            }

            int remainingVersions;
            using (
                var remaining = Command(
                    connection,
                    transaction,
                    """
                    SELECT COUNT(*) FROM schedule_versions
                    WHERE period_id = $periodId AND archived_at_utc IS NULL;
                    """
                )
            )
            {
                AddParameter(remaining, "$periodId", version.PeriodId.ToString("D"));
                remainingVersions = Convert.ToInt32(remaining.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            if (remainingVersions == 0)
            {
                using var deletePeriod = Command(connection, transaction, "DELETE FROM periods WHERE id = $periodId;");
                AddParameter(deletePeriod, "$periodId", version.PeriodId.ToString("D"));
                deletePeriod.ExecuteNonQuery();
                transaction.Commit();
                _markDirty();
                return null;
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
            if (
                source.Status != ScheduleVersionStatus.Archived
                || source.ArchivedAtUtc is null
                || string.Equals(source.ArchivedReason, "rejected", StringComparison.Ordinal)
            )
            {
                throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
            }

            var now = DateTimeOffset.UtcNow;
            var nextNumber = ReadNextVersionNumber(connection, transaction, source.PeriodId);
            var newVersionId = Guid.NewGuid();
            var roster = ReadRoster(connection, transaction, versionId);
            var assignments = ReadAssignments(connection, transaction, versionId);
            var conflictCount = ScheduleValidator
                .Validate(source.PeriodYear, source.PeriodMonth, roster, assignments)
                .Count;

            ArchiveActiveVersions(connection, transaction, source.PeriodId, null, "superseded", now);
            InsertVersion(
                connection,
                transaction,
                newVersionId,
                source.PeriodId,
                nextNumber,
                source.PlanningConfigJson,
                now,
                source.ContextVersionId?.ToString("D"),
                source.ContextFingerprint,
                source.CalculationReportJson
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
        var rosterIds = roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (
            !PlanningConfigValidator.TryValidateStored(
                version.Config,
                version.PeriodYear,
                version.PeriodMonth,
                rosterIds,
                out var storedConfigError
            )
        )
        {
            throw new DocumentOperationException(
                DocumentErrorCode.Corrupt,
                $"planning_config_json is invalid ({storedConfigError})"
            );
        }

        var conflicts = ScheduleValidator.Validate(version.PeriodYear, version.PeriodMonth, roster, assignments);
        var metrics = ScheduleValidator.CalculateMetrics(
            version.PeriodYear,
            version.PeriodMonth,
            version.Config.NightWindow,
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
            roster,
            assignments,
            conflicts,
            metrics,
            version.Config,
            version.Report,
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
        string planningConfigJson,
        DateTimeOffset now,
        string? contextVersionId = null,
        string? contextFingerprint = null,
        string? calculationReportJson = null
    )
    {
        using var insert = Command(
            connection,
            transaction,
            """
            INSERT INTO schedule_versions
                (id, period_id, number, status,
                 created_at_utc, approved_at_utc, approved_with_violations, approved_conflict_count,
                 planning_config_json, calculation_report_json,
                 archived_at_utc, archived_reason, context_version_id, context_fingerprint)
            VALUES ($id, $periodId, $number, 'draft', $createdAt, NULL, 0, 0,
                    $configJson, $reportJson,
                    NULL, NULL, $contextVersionId, $contextFingerprint);
            """
        );
        AddParameter(insert, "$id", versionId.ToString("D"));
        AddParameter(insert, "$periodId", periodId.ToString("D"));
        AddParameter(insert, "$number", number);
        AddParameter(insert, "$createdAt", FormatTimestamp(now));
        AddParameter(insert, "$configJson", planningConfigJson);
        AddParameter(insert, "$reportJson", (object?)calculationReportJson ?? DBNull.Value);
        AddParameter(insert, "$contextVersionId", (object?)contextVersionId ?? DBNull.Value);
        AddParameter(insert, "$contextFingerprint", (object?)contextFingerprint ?? DBNull.Value);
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

    private static PlanningConfig ReadInheritedConfig(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<VersionEmployee> roster,
        DateOnly periodStart,
        DateOnly periodEnd
    )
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
            ORDER BY p.year DESC, p.month DESC, v.number DESC
            LIMIT 1;
            """
        );
        var config =
            command.ExecuteScalar() is string json && !string.IsNullOrWhiteSpace(json)
                ? DeserializeConfig(json)
                : PlanningConfig.CreateDefault();
        return NormalizeInheritedConfig(config, roster, periodStart, periodEnd);
    }

    private static PlanningConfig NormalizeInheritedConfig(
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster,
        DateOnly periodStart,
        DateOnly periodEnd
    )
    {
        var defaults = PlanningConfig.CreateDefault();
        var rosterIds = roster.Select(employee => employee.EmployeeId).ToHashSet();
        var rosterPositions = roster.Select(employee => employee.Position).ToHashSet(StringComparer.Ordinal);
        var positions = config
            .Demand.Positions.Where(position => rosterPositions.Contains(position.Position))
            .ToArray();
        var exceptions = config
            .Demand.Exceptions.Where(item => item.Date >= periodStart && item.Date <= periodEnd)
            .ToArray();
        var cycles = config
            .Cycles.Where(cycle => rosterIds.Contains(cycle.EmployeeId))
            .Select(cycle => cycle with { AnchorDate = ShiftCycleAnchor(cycle, periodStart, periodEnd) })
            .ToArray();
        var jointRules = config
            .JointRules.Where(rule =>
                rosterIds.Contains(rule.FirstEmployeeId) && rosterIds.Contains(rule.SecondEmployeeId)
            )
            .ToArray();
        var preferences = config
            .Preferences.Where(preference =>
                rosterIds.Contains(preference.EmployeeId)
                && (
                    preference.Type != PreferenceType.DayOffOnDate
                    || (preference.Date is DateOnly date && date >= periodStart && date <= periodEnd)
                )
            )
            .ToArray();
        var normalized = config with
        {
            Demand = config.Demand with { Positions = positions, Exceptions = exceptions },
            Cycles = cycles,
            JointRules = jointRules,
            Preferences = preferences,
        };
        if (!normalized.Demand.IsConfigured)
        {
            return defaults;
        }

        return PlanningConfigValidator.TryValidate(normalized, periodStart.Year, periodStart.Month, rosterIds, out _)
            ? normalized
            : defaults;
    }

    private static DateOnly ShiftCycleAnchor(CycleRule cycle, DateOnly periodStart, DateOnly periodEnd)
    {
        var cycleLength = cycle.WorkDays + cycle.OffDays;
        var anchor = cycle.AnchorDate;
        if (anchor < periodStart)
        {
            var daysBefore = periodStart.DayNumber - anchor.DayNumber;
            var shift = ((daysBefore + cycleLength - 1) / cycleLength) * cycleLength;
            anchor = anchor.AddDays(shift);
        }
        else if (anchor > periodEnd)
        {
            var offset = (anchor.DayNumber - periodStart.DayNumber) % cycleLength;
            anchor = periodStart.AddDays(offset);
        }

        return anchor;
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
                archived_reason = $reason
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

    private const string ClearCalculationReportSql =
        "UPDATE schedule_versions SET calculation_report_json = NULL WHERE id = $versionId AND calculation_report_json IS NOT NULL;";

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

        var now = DateTimeOffset.UtcNow;
        var newVersionId = Guid.NewGuid();
        var nextNumber = ReadNextVersionNumber(connection, transaction, version.PeriodId);
        InsertVersion(
            connection,
            transaction,
            newVersionId,
            version.PeriodId,
            nextNumber,
            version.PlanningConfigJson,
            now,
            version.ContextVersionId?.ToString("D"),
            version.ContextFingerprint
        );
        CopyRoster(connection, transaction, version.VersionId, newVersionId);
        CopyAssignments(connection, transaction, version.VersionId, newVersionId);
        TouchPeriod(connection, transaction, version.PeriodId, now);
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
                   calculation_report_json IS NOT NULL, archived_at_utc, archived_reason
            FROM schedule_versions
            WHERE period_id = $periodId
            ORDER BY number DESC;
            """
        );
        AddParameter(command, "$periodId", periodId.ToString("D"));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var archivedAt = reader.IsDBNull(8) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(8));
            var archivedReason = reader.IsDBNull(9) ? null : reader.GetString(9);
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
                   v.created_at_utc, v.approved_at_utc, v.approved_with_violations, v.approved_conflict_count,
                   v.planning_config_json, v.calculation_report_json,
                   v.archived_at_utc, v.archived_reason,
                   v.context_version_id, v.context_fingerprint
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

        var periodYear = reader.GetInt32(2);
        var periodMonth = reader.GetInt32(3);
        var configJson = reader.GetString(10);
        var config = DeserializeConfig(configJson, periodYear, periodMonth);
        var reportJson = reader.IsDBNull(11) ? null : reader.GetString(11);
        var report = reportJson is null ? null : DeserializeReport(reportJson);
        var archivedAt = reader.IsDBNull(12) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(12));
        var rawStatus = ParseVersionStatus(reader.GetString(5));
        var status = archivedAt is not null ? ScheduleVersionStatus.Archived : rawStatus;

        return new VersionRow(
            Guid.Parse(reader.GetString(0)),
            Guid.Parse(reader.GetString(1)),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            status,
            ParseTimestamp(reader.GetString(6)),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.GetInt32(8) != 0,
            reader.GetInt32(9),
            configJson,
            config,
            reportJson,
            report,
            archivedAt,
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? (Guid?)null : Guid.Parse(reader.GetString(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15)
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

    private static ScheduleAssignment? ReadAssignment(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid versionId,
        Guid employeeId,
        DateOnly date
    )
    {
        using var command = Command(
            connection,
            transaction,
            """
            SELECT status, start_minute, duration_minutes
            FROM assignments
            WHERE version_id = $versionId AND employee_id = $employeeId AND work_date = $date;
            """
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        AddParameter(command, "$employeeId", employeeId.ToString("D"));
        AddParameter(command, "$date", FormatDate(date));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var status = ParseAssignmentStatus(reader.GetString(0));
        int? start = reader.IsDBNull(1) ? null : reader.GetInt32(1);
        int? duration = reader.IsDBNull(2) ? null : reader.GetInt32(2);
        return new ScheduleAssignment(status, start, duration);
    }

    private static void WriteAssignment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid versionId,
        Guid employeeId,
        DateOnly date,
        ScheduleAssignment? assignment
    )
    {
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
            return;
        }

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

    private static bool SameAssignments(
        Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> left,
        Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> right
    )
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value) || !Equals(value, pair.Value))
            {
                return false;
            }
        }

        return true;
    }

    private void EnsureExpectedSourceFingerprint(
        SqliteConnection connection,
        SqliteTransaction transaction,
        VersionRow version,
        string? expectedSourceFingerprint
    )
    {
        if (string.IsNullOrWhiteSpace(expectedSourceFingerprint))
        {
            return;
        }

        var roster = ReadRoster(connection, transaction, version.VersionId);
        var assignments = ReadAssignments(connection, transaction, version.VersionId);
        var view = new ScheduleVersionView(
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
            roster,
            assignments,
            [],
            new Dictionary<Guid, EmployeeScheduleMetrics>(),
            version.Config,
            version.Report,
            version.ArchivedAtUtc,
            version.ArchivedReason,
            version.ContextVersionId,
            version.ContextFingerprint
        );
        var currentFingerprint = ScheduleFingerprint.Compute(view);
        if (!string.Equals(currentFingerprint, expectedSourceFingerprint, StringComparison.Ordinal))
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionChanged, version.VersionId.ToString("D"));
        }
    }

    private static Dictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> ReadAssignments(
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
            + " ORDER BY sort_order, last_name COLLATE NOCASE, first_name COLLATE NOCASE, id;";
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

    private static bool HasAnyAssignments(SqliteConnection connection, SqliteTransaction transaction, Guid versionId)
    {
        using var command = Command(
            connection,
            transaction,
            "SELECT 1 FROM assignments WHERE version_id = $versionId LIMIT 1;"
        );
        AddParameter(command, "$versionId", versionId.ToString("D"));
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureNotArchivedForEdit(VersionRow version)
    {
        if (version.ArchivedAtUtc is not null || version.Status == ScheduleVersionStatus.Archived)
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
        return SqliteFile.Open(_databasePath);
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
            _ => throw new InvalidOperationException("Unknown version status: " + value),
        };

    private static string SerializeConfig(PlanningConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    private static PlanningConfig DeserializeConfig(string? json, int? year = null, int? month = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return PlanningConfig.CreateDefault();
        }

        var config = JsonSerializer.Deserialize<PlanningConfig>(json, JsonOptions) ?? PlanningConfig.CreateDefault();
        if (config.NightWindow is null)
        {
            config = config with { NightWindow = NightWindow.Default };
        }

        if (!PlanningConfigValidator.TryValidateStored(config, year, month, null, out var error))
        {
            throw new DocumentOperationException(
                DocumentErrorCode.Corrupt,
                $"planning_config_json is invalid ({error})"
            );
        }

        return config;
    }

    private static SolverReport? DeserializeReport(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var report = JsonSerializer.Deserialize<SolverReport>(json, JsonOptions);
        if (report is null)
        {
            return null;
        }

        if (
            !Enum.IsDefined(report.Status)
            || !double.IsFinite(report.Objective)
            || !double.IsFinite(report.BestBound)
            || !double.IsFinite(report.WallTimeSeconds)
            || report.SoftViolations is null
            || report.SoftViolations.Any(item => item is null)
            || (report.InfeasibilityReasons is not null && report.InfeasibilityReasons.Any(item => item is null))
        )
        {
            throw new DocumentOperationException(DocumentErrorCode.Corrupt, "calculation_report_json is invalid");
        }

        return report;
    }

    private sealed record VersionRow(
        Guid VersionId,
        Guid PeriodId,
        int PeriodYear,
        int PeriodMonth,
        int Number,
        ScheduleVersionStatus Status,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset? ApprovedAtUtc,
        bool ApprovedWithViolations,
        int ApprovedConflictCount,
        string PlanningConfigJson,
        PlanningConfig Config,
        string? CalculationReportJson,
        SolverReport? Report,
        DateTimeOffset? ArchivedAtUtc,
        string? ArchivedReason,
        Guid? ContextVersionId,
        string? ContextFingerprint
    );
}
