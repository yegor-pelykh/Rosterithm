using Microsoft.Data.Sqlite;

namespace Rosterithm.Infrastructure.Storage;

public static class DocumentSchema
{
    public const int Version = 1;

    private static readonly string[] RequiredTables =
    [
        "collective",
        "employees",
        "periods",
        "schedule_versions",
        "version_employees",
        "assignments",
        "ai_requests",
    ];

    private static readonly Dictionary<string, string[]> RequiredColumns = new()
    {
        ["collective"] = ["id", "document_id", "name", "created_at_utc", "updated_at_utc"],
        ["employees"] =
        [
            "id",
            "last_name",
            "first_name",
            "position",
            "created_at_utc",
            "updated_at_utc",
            "archived_at_utc",
            "sort_order",
        ],
        ["periods"] = ["id", "year", "month", "created_at_utc", "updated_at_utc"],
        ["schedule_versions"] =
        [
            "id",
            "period_id",
            "number",
            "status",
            "created_at_utc",
            "approved_at_utc",
            "approved_with_violations",
            "approved_conflict_count",
            "planning_config_json",
            "calculation_report_json",
            "archived_at_utc",
            "archived_reason",
            "context_version_id",
            "context_fingerprint",
        ],
        ["version_employees"] =
        [
            "version_id",
            "employee_id",
            "last_name",
            "first_name",
            "position",
            "available_from",
            "available_to",
            "sort_order",
        ],
        ["assignments"] = ["version_id", "employee_id", "work_date", "status", "start_minute", "duration_minutes"],
        ["ai_requests"] = ["id", "version_id", "source_text", "interpretation_json", "created_at_utc", "kind"],
    };

    public static void CreateInitialSchema(SqliteConnection connection, SqliteTransaction transaction)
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
            CREATE TABLE employees (
                id TEXT NOT NULL PRIMARY KEY,
                last_name TEXT NOT NULL,
                first_name TEXT NOT NULL,
                position TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                archived_at_utc TEXT NULL,
                sort_order INTEGER NOT NULL
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE periods (
                id TEXT NOT NULL PRIMARY KEY,
                year INTEGER NOT NULL CHECK (year BETWEEN 1900 AND 2200),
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
                created_at_utc TEXT NOT NULL,
                approved_at_utc TEXT NULL,
                approved_with_violations INTEGER NOT NULL DEFAULT 0,
                approved_conflict_count INTEGER NOT NULL DEFAULT 0,
                planning_config_json TEXT NOT NULL,
                calculation_report_json TEXT NULL,
                archived_at_utc TEXT NULL,
                archived_reason TEXT NULL,
                context_version_id TEXT NULL,
                context_fingerprint TEXT NULL,
                UNIQUE (period_id, number),
                CHECK (
                    (archived_at_utc IS NULL AND archived_reason IS NULL)
                    OR
                    (archived_at_utc IS NOT NULL AND archived_reason IN ('rejected', 'superseded'))
                )
            );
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

        Execute(
            connection,
            transaction,
            """
            CREATE TABLE ai_requests (
                id TEXT NOT NULL PRIMARY KEY,
                version_id TEXT NOT NULL REFERENCES schedule_versions(id) ON DELETE CASCADE,
                source_text TEXT NOT NULL,
                interpretation_json TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                kind TEXT NOT NULL DEFAULT 'generation' CHECK (kind IN ('generation', 'command'))
            );
            """
        );

        Execute(
            connection,
            transaction,
            """
            CREATE INDEX ix_ai_requests_version
            ON ai_requests(version_id);
            """
        );
    }

    public static bool HasRequiredTables(SqliteConnection connection)
    {
        return RequiredTables.All(table => TableExists(connection, table));
    }

    public static bool HasRequiredSchema(SqliteConnection connection)
    {
        return RequiredTables.All(table =>
            TableExists(connection, table)
            && RequiredColumns[table].All(column => ColumnExists(connection, table, column))
        );
    }

    public static bool IsLegacyPrototype(SqliteConnection connection)
    {
        return TableExists(connection, "schema_migrations");
    }

    public static bool HasTriggersOrViews(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1
            FROM sqlite_master
            WHERE type IN ('trigger', 'view')
            LIMIT 1;
            """;
        return command.ExecuteScalar() is not null;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        command.Parameters.AddWithValue("$name", table);
        return command.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(" + table + ");";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
