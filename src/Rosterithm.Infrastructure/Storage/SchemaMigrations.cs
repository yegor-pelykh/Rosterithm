using Microsoft.Data.Sqlite;

namespace Rosterithm.Infrastructure.Storage;

internal static class SchemaMigrations
{
    public const int Version1 = 1;
    public const int Version2 = 2;
    public const int Version3 = 3;
    public const int Version4 = 4;
    public const int Version5 = 5;
    public const int Version6 = 6;

    public static void CreateInitialSchema(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DateTimeOffset now
    )
    {
        CreateVersion1Tables(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version1, now);
        CreateVersion2Objects(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version2, now);
        ApplyVersion3(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version3, now);
        ApplyVersion4(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version4, now);
        ApplyVersion5(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version5, now);
        ApplyVersion6(connection, transaction);
        InsertMigrationRecord(connection, transaction, Version6, now);
    }

    public static void ApplyVersion2(SqliteConnection connection, SqliteTransaction transaction)
    {
        CreateVersion2Objects(connection, transaction);
    }

    public static void ApplyVersion3(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN planning_config_json TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN calculation_report_json TEXT NULL;");
        Execute(
            connection,
            transaction,
            "ALTER TABLE schedule_versions ADD COLUMN is_proposal INTEGER NOT NULL DEFAULT 0;"
        );
        Execute(connection, transaction, "DROP INDEX IF EXISTS ux_schedule_versions_one_draft;");
    }

    public static void ApplyVersion4(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE ai_requests (
                id TEXT NOT NULL PRIMARY KEY,
                version_id TEXT NOT NULL REFERENCES schedule_versions(id) ON DELETE CASCADE,
                source_text TEXT NOT NULL,
                interpretation_json TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );
            """
        );
        Execute(
            connection,
            transaction,
            """
            CREATE INDEX ix_ai_requests_version ON ai_requests(version_id);
            """
        );
    }

    public static void ApplyVersion5(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(
            connection,
            transaction,
            "ALTER TABLE schedule_versions ADD COLUMN revision_open INTEGER NOT NULL DEFAULT 0;"
        );
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN archived_at_utc TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN archived_reason TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN context_version_id TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN context_fingerprint TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE schedule_versions ADD COLUMN context_state TEXT NULL;");
        Execute(connection, transaction, "ALTER TABLE ai_requests ADD COLUMN kind TEXT NOT NULL DEFAULT 'generation';");
    }

    public static void ApplyVersion6(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE schedule_descriptions (
                id TEXT NOT NULL PRIMARY KEY,
                version_id TEXT NOT NULL REFERENCES schedule_versions(id) ON DELETE CASCADE,
                language TEXT NOT NULL CHECK (language IN ('ru', 'uk', 'en')),
                factual_text TEXT NOT NULL,
                narrative_text TEXT NULL,
                model_used INTEGER NOT NULL DEFAULT 0,
                created_at_utc TEXT NOT NULL
            );
            """
        );
        Execute(
            connection,
            transaction,
            """
            CREATE INDEX ix_schedule_descriptions_version
            ON schedule_descriptions(version_id, language, created_at_utc);
            """
        );
    }

    private static void CreateVersion1Tables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE collective (
                id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                document_id TEXT NOT NULL,
                name TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );
            """
        );
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE schema_migrations (
                version INTEGER NOT NULL PRIMARY KEY,
                applied_at_utc TEXT NOT NULL
            );
            """
        );
    }

    private static void CreateVersion2Objects(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE employees (
                id TEXT NOT NULL PRIMARY KEY,
                last_name TEXT NOT NULL,
                first_name TEXT NOT NULL,
                position TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                archived_at_utc TEXT NULL
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE periods (
                id TEXT NOT NULL PRIMARY KEY,
                year INTEGER NOT NULL,
                month INTEGER NOT NULL CHECK (month BETWEEN 1 AND 12),
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                UNIQUE (year, month)
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE schedule_versions (
                id TEXT NOT NULL PRIMARY KEY,
                period_id TEXT NOT NULL REFERENCES periods(id) ON DELETE CASCADE,
                number INTEGER NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('draft', 'approved')),
                max_shift_minutes INTEGER NOT NULL,
                night_start_minute INTEGER NOT NULL,
                night_end_minute INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL,
                approved_at_utc TEXT NULL,
                approved_with_violations INTEGER NOT NULL DEFAULT 0,
                approved_conflict_count INTEGER NOT NULL DEFAULT 0,
                UNIQUE (period_id, number)
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE UNIQUE INDEX ux_schedule_versions_one_draft
            ON schedule_versions(period_id)
            WHERE status = 'draft';
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE version_employees (
                version_id TEXT NOT NULL REFERENCES schedule_versions(id) ON DELETE CASCADE,
                employee_id TEXT NOT NULL,
                last_name TEXT NOT NULL,
                first_name TEXT NOT NULL,
                position TEXT NOT NULL,
                available_from TEXT NOT NULL,
                available_to TEXT NOT NULL,
                sort_order INTEGER NOT NULL,
                PRIMARY KEY (version_id, employee_id)
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE assignments (
                version_id TEXT NOT NULL,
                employee_id TEXT NOT NULL,
                work_date TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('work', 'day_off', 'vacation', 'sick_leave')),
                start_minute INTEGER NULL,
                duration_minutes INTEGER NULL,
                PRIMARY KEY (version_id, employee_id, work_date),
                FOREIGN KEY (version_id, employee_id)
                    REFERENCES version_employees(version_id, employee_id) ON DELETE CASCADE,
                CHECK (
                    (status = 'work' AND start_minute IS NOT NULL AND duration_minutes IS NOT NULL)
                    OR
                    (status IN ('day_off', 'vacation', 'sick_leave') AND start_minute IS NULL AND duration_minutes IS NULL)
                )
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE INDEX ix_assignments_version
            ON assignments(version_id);
            """
        );
    }

    private static void InsertMigrationRecord(
        SqliteConnection connection,
        SqliteTransaction transaction,
        int version,
        DateTimeOffset now
    )
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO schema_migrations (version, applied_at_utc) VALUES ($version, $appliedAt);";
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$appliedAt", now.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
