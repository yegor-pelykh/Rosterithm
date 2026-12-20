using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Rosterithm.Domain.Planning;
using Rosterithm.Infrastructure.Storage;

const int ApplicationId = 0x52535448;

var sourcePath = string.Empty;
var outputPath = string.Empty;
var force = false;
for (var index = 0; index < args.Length; index++)
{
    var argument = args[index];
    if (argument is "-o" or "--output")
    {
        if (index + 1 >= args.Length)
        {
            Console.Error.WriteLine("Missing value after " + argument);
            return 1;
        }

        outputPath = args[++index];
    }
    else if (argument is "-f" or "--force")
    {
        force = true;
    }
    else if (argument is "-h" or "--help")
    {
        PrintUsage();
        return 0;
    }
    else if (sourcePath.Length == 0)
    {
        sourcePath = argument;
    }
    else
    {
        Console.Error.WriteLine("Unexpected argument: " + argument);
        PrintUsage();
        return 1;
    }
}

if (string.IsNullOrWhiteSpace(sourcePath))
{
    PrintUsage();
    return 1;
}

try
{
    sourcePath = Path.GetFullPath(sourcePath);
    if (string.IsNullOrWhiteSpace(outputPath))
    {
        var directory = Path.GetDirectoryName(sourcePath) ?? Directory.GetCurrentDirectory();
        var extension = Path.GetExtension(sourcePath);
        if (string.IsNullOrEmpty(extension))
        {
            extension = ".rosterithm";
        }

        outputPath = Path.Combine(directory, Path.GetFileNameWithoutExtension(sourcePath) + ".v1" + extension);
    }
    else
    {
        outputPath = Path.GetFullPath(outputPath);
    }

    if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Output path must differ from the source path.");
    }

    if (!File.Exists(sourcePath))
    {
        throw new FileNotFoundException("Source document not found.", sourcePath);
    }

    if (File.Exists(outputPath) && !force)
    {
        throw new IOException("Output already exists. Pass --force to overwrite it: " + outputPath);
    }

    ConvertDocument(sourcePath, outputPath);
    Console.WriteLine("Converted document written to " + outputPath);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Conversion failed: " + ex.Message);
    return 1;
}

void ConvertDocument(string source, string destination)
{
    var options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    var directory = Path.GetDirectoryName(destination) ?? Directory.GetCurrentDirectory();
    Directory.CreateDirectory(directory);
    var temporaryPath = Path.Combine(
        directory,
        "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp"
    );

    try
    {
        using var sourceConnection = OpenDatabase(source, SqliteOpenMode.ReadOnly);

        var applicationId = ReadPragma(sourceConnection, "PRAGMA application_id;");
        if (applicationId != ApplicationId)
        {
            throw new InvalidOperationException("The source is not a Rosterithm document.");
        }

        var version = ReadPragma(sourceConnection, "PRAGMA user_version;");
        if (version == DocumentSchema.Version && !DocumentSchema.IsLegacyPrototype(sourceConnection))
        {
            throw new InvalidOperationException("The source already uses schema version 1.");
        }

        if (version is < 1 or > 9 || !DocumentSchema.IsLegacyPrototype(sourceConnection))
        {
            throw new InvalidOperationException("Unsupported development schema version: " + version);
        }

        using var destinationConnection = OpenDatabase(temporaryPath, SqliteOpenMode.ReadWriteCreate);
        using (var pragma = destinationConnection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
        }

        using var transaction = destinationConnection.BeginTransaction();
        DocumentSchema.CreateInitialSchema(destinationConnection, transaction);

        var written = new Dictionary<string, int>(StringComparer.Ordinal);
        CopyCollective(sourceConnection, destinationConnection, transaction);
        written["collective"] = 1;
        written["employees"] = CopyEmployees(sourceConnection, destinationConnection, transaction);
        written["periods"] = CopySimple(
            sourceConnection,
            destinationConnection,
            transaction,
            "periods",
            ["id", "year", "month", "created_at_utc", "updated_at_utc"]
        );
        written["schedule_versions"] = CopyVersions(sourceConnection, destinationConnection, transaction, options);
        written["version_employees"] = CopySimple(
            sourceConnection,
            destinationConnection,
            transaction,
            "version_employees",
            [
                "version_id",
                "employee_id",
                "last_name",
                "first_name",
                "position",
                "available_from",
                "available_to",
                "sort_order",
            ]
        );
        written["assignments"] = CopySimple(
            sourceConnection,
            destinationConnection,
            transaction,
            "assignments",
            ["version_id", "employee_id", "work_date", "status", "start_minute", "duration_minutes"]
        );
        written["ai_requests"] = CopyAiRequests(sourceConnection, destinationConnection, transaction);

        transaction.Commit();

        using (var setVersion = destinationConnection.CreateCommand())
        {
            setVersion.CommandText = $"PRAGMA application_id = {ApplicationId};";
            setVersion.ExecuteNonQuery();
            setVersion.CommandText = $"PRAGMA user_version = {DocumentSchema.Version};";
            setVersion.ExecuteNonQuery();
        }

        using (var deleteJournal = destinationConnection.CreateCommand())
        {
            deleteJournal.CommandText = "PRAGMA journal_mode=DELETE;";
            deleteJournal.ExecuteScalar();
        }

        using (var integrity = destinationConnection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            var result = integrity.ExecuteScalar()?.ToString();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Converted database integrity check failed: " + result);
            }
        }

        using (var foreignKeys = destinationConnection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var reader = foreignKeys.ExecuteReader();
            if (reader.Read())
            {
                throw new InvalidOperationException("Converted database has broken references.");
            }
        }

        if (!DocumentSchema.HasRequiredSchema(destinationConnection))
        {
            throw new InvalidOperationException("Converted database schema is incomplete.");
        }

        destinationConnection.Close();
        using (
            var flush = new FileStream(
                temporaryPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None,
                4096,
                FileOptions.WriteThrough
            )
        )
        {
            flush.Flush(flushToDisk: true);
        }

        PublishOutput(temporaryPath, destination, force);

        Console.WriteLine("Source development schema: " + version);
        foreach (var pair in written.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            Console.WriteLine("  " + pair.Key + ": " + pair.Value);
        }

        if (TableExists(sourceConnection, "schedule_descriptions"))
        {
            var descriptions = CountRows(sourceConnection, "schedule_descriptions");
            if (descriptions > 0)
            {
                Console.WriteLine(
                    "  schedule_descriptions: " + descriptions + " legacy rows not copied; the source file is unchanged"
                );
            }
        }
    }
    finally
    {
        if (File.Exists(temporaryPath))
        {
            File.Delete(temporaryPath);
        }
    }
}

void CopyCollective(SqliteConnection source, SqliteConnection destination, SqliteTransaction transaction)
{
    using var select = source.CreateCommand();
    select.CommandText =
        "SELECT document_id, name, created_at_utc, updated_at_utc FROM collective WHERE id = 1 LIMIT 1;";
    using var reader = select.ExecuteReader();
    if (!reader.Read())
    {
        throw new InvalidOperationException("The source document has no collective row.");
    }

    using var insert = destination.CreateCommand();
    insert.Transaction = transaction;
    insert.CommandText = """
        INSERT INTO collective (id, document_id, name, created_at_utc, updated_at_utc)
        VALUES (1, $documentId, $name, $createdAt, $updatedAt);
        """;
    insert.Parameters.AddWithValue("$documentId", Guid.Parse(reader.GetString(0)).ToString("D"));
    insert.Parameters.AddWithValue("$name", reader.GetString(1));
    insert.Parameters.AddWithValue("$createdAt", reader.GetString(2));
    insert.Parameters.AddWithValue("$updatedAt", reader.GetString(3));
    insert.ExecuteNonQuery();
}

int CopyEmployees(SqliteConnection source, SqliteConnection destination, SqliteTransaction transaction)
{
    if (!TableExists(source, "employees"))
    {
        return 0;
    }

    var hasSortOrder = ColumnExists(source, "employees", "sort_order");
    var rows = new List<EmployeeRow>();
    using (var select = source.CreateCommand())
    {
        select.CommandText = hasSortOrder
            ? "SELECT id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc, sort_order FROM employees;"
            : "SELECT id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc, 0 FROM employees;";
        using var reader = select.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(
                new EmployeeRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetInt32(7)
                )
            );
        }
    }

    var ordered = hasSortOrder
        ? rows.OrderBy(row => row.SortOrder)
            .ThenBy(row => row.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Id, StringComparer.Ordinal)
        : rows.OrderBy(row => row.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Id, StringComparer.Ordinal);
    var sortOrder = 0;
    foreach (var row in ordered)
    {
        using var insert = destination.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO employees
                (id, last_name, first_name, position, created_at_utc, updated_at_utc, archived_at_utc, sort_order)
            VALUES ($id, $lastName, $firstName, $position, $createdAt, $updatedAt, $archivedAt, $sortOrder);
            """;
        insert.Parameters.AddWithValue("$id", Guid.Parse(row.Id).ToString("D"));
        insert.Parameters.AddWithValue("$lastName", row.LastName);
        insert.Parameters.AddWithValue("$firstName", row.FirstName);
        insert.Parameters.AddWithValue("$position", row.Position);
        insert.Parameters.AddWithValue("$createdAt", row.CreatedAt);
        insert.Parameters.AddWithValue("$updatedAt", row.UpdatedAt);
        insert.Parameters.AddWithValue("$archivedAt", (object?)row.ArchivedAt ?? DBNull.Value);
        insert.Parameters.AddWithValue("$sortOrder", sortOrder++);
        insert.ExecuteNonQuery();
    }

    return rows.Count;
}

int CopySimple(
    SqliteConnection source,
    SqliteConnection destination,
    SqliteTransaction transaction,
    string table,
    IReadOnlyList<string> columns
)
{
    if (!TableExists(source, table))
    {
        return 0;
    }

    var selectColumns = string.Join(
        ", ",
        columns.Select(column => ColumnExists(source, table, column) ? column : "NULL")
    );
    var placeholders = string.Join(", ", columns.Select((_, index) => "$p" + index));
    var selectSql = "SELECT " + selectColumns + " FROM " + table + ";";
    var insertSql = "INSERT INTO " + table + " (" + string.Join(", ", columns) + ") VALUES (" + placeholders + ");";
    var count = 0;
    using var select = source.CreateCommand();
    select.CommandText = selectSql;
    using var reader = select.ExecuteReader();
    while (reader.Read())
    {
        using var insert = destination.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = insertSql;
        for (var index = 0; index < columns.Count; index++)
        {
            insert.Parameters.AddWithValue(
                "$p" + index,
                reader.IsDBNull(index) ? DBNull.Value : reader.GetValue(index)
            );
        }

        insert.ExecuteNonQuery();
        count++;
    }

    return count;
}

int CopyVersions(
    SqliteConnection source,
    SqliteConnection destination,
    SqliteTransaction transaction,
    JsonSerializerOptions options
)
{
    if (!TableExists(source, "schedule_versions"))
    {
        return 0;
    }

    var hasPlanning = ColumnExists(source, "schedule_versions", "planning_config_json");
    var hasReport = ColumnExists(source, "schedule_versions", "calculation_report_json");
    var hasNightStart = ColumnExists(source, "schedule_versions", "night_start_minute");
    var hasNightEnd = ColumnExists(source, "schedule_versions", "night_end_minute");
    var hasArchivedAt = ColumnExists(source, "schedule_versions", "archived_at_utc");
    var hasArchivedReason = ColumnExists(source, "schedule_versions", "archived_reason");
    var hasContextVersion = ColumnExists(source, "schedule_versions", "context_version_id");
    var hasContextFingerprint = ColumnExists(source, "schedule_versions", "context_fingerprint");
    var count = 0;
    using var select = source.CreateCommand();
    select.CommandText = """
        SELECT id, period_id, number, status, created_at_utc, approved_at_utc,
               approved_with_violations, approved_conflict_count,
               %PLANNING%, %REPORT%, %NIGHT_START%, %NIGHT_END%,
               %ARCHIVED_AT%, %ARCHIVED_REASON%, %CONTEXT_VERSION%, %CONTEXT_FINGERPRINT%
        FROM schedule_versions;
        """.Replace("%PLANNING%", hasPlanning ? "planning_config_json" : "NULL").Replace(
        "%REPORT%",
        hasReport ? "calculation_report_json" : "NULL"
    ).Replace("%NIGHT_START%", hasNightStart ? "night_start_minute" : "NULL").Replace(
        "%NIGHT_END%",
        hasNightEnd ? "night_end_minute" : "NULL"
    ).Replace("%ARCHIVED_AT%", hasArchivedAt ? "archived_at_utc" : "NULL").Replace(
        "%ARCHIVED_REASON%",
        hasArchivedReason ? "archived_reason" : "NULL"
    ).Replace("%CONTEXT_VERSION%", hasContextVersion ? "context_version_id" : "NULL").Replace(
        "%CONTEXT_FINGERPRINT%",
        hasContextFingerprint ? "context_fingerprint" : "NULL"
    );
    using var reader = select.ExecuteReader();
    while (reader.Read())
    {
        var configJson = reader.IsDBNull(8) ? null : reader.GetString(8);
        var config = string.IsNullOrWhiteSpace(configJson)
            ? PlanningConfig.CreateDefault()
            : JsonSerializer.Deserialize<PlanningConfig>(configJson, options) ?? PlanningConfig.CreateDefault();
        if (config.NightWindow is null)
        {
            config = config with { NightWindow = NightWindow.Default };
        }

        if (!reader.IsDBNull(10) && !reader.IsDBNull(11))
        {
            var nightWindow = new NightWindow(reader.GetInt32(10), reader.GetInt32(11));
            if (NightWindow.TryValidate(nightWindow, out var normalized))
            {
                config = config with { NightWindow = normalized };
            }
        }

        var normalizedJson = JsonSerializer.Serialize(config, options);
        var archivedAt = reader.IsDBNull(12) ? null : reader.GetString(12);
        var archivedReason = reader.IsDBNull(13) ? null : reader.GetString(13);
        if (archivedAt is null)
        {
            archivedReason = null;
        }
        else if (archivedReason is not ("rejected" or "superseded"))
        {
            archivedReason = "superseded";
        }

        using var insert = destination.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO schedule_versions
                (id, period_id, number, status, created_at_utc, approved_at_utc,
                 approved_with_violations, approved_conflict_count, planning_config_json,
                 calculation_report_json, archived_at_utc, archived_reason,
                 context_version_id, context_fingerprint)
            VALUES ($id, $periodId, $number, $status, $createdAt, $approvedAt,
                    $withViolations, $conflictCount, $configJson,
                    $reportJson, $archivedAt, $archivedReason,
                    $contextVersionId, $contextFingerprint);
            """;
        insert.Parameters.AddWithValue("$id", Guid.Parse(reader.GetString(0)).ToString("D"));
        insert.Parameters.AddWithValue("$periodId", Guid.Parse(reader.GetString(1)).ToString("D"));
        insert.Parameters.AddWithValue("$number", reader.GetInt32(2));
        insert.Parameters.AddWithValue("$status", reader.GetString(3));
        insert.Parameters.AddWithValue("$createdAt", reader.GetString(4));
        insert.Parameters.AddWithValue("$approvedAt", reader.IsDBNull(5) ? DBNull.Value : reader.GetString(5));
        insert.Parameters.AddWithValue("$withViolations", reader.GetInt32(6));
        insert.Parameters.AddWithValue("$conflictCount", reader.GetInt32(7));
        insert.Parameters.AddWithValue("$configJson", normalizedJson);
        insert.Parameters.AddWithValue("$reportJson", reader.IsDBNull(9) ? DBNull.Value : reader.GetString(9));
        insert.Parameters.AddWithValue("$archivedAt", (object?)archivedAt ?? DBNull.Value);
        insert.Parameters.AddWithValue("$archivedReason", (object?)archivedReason ?? DBNull.Value);
        insert.Parameters.AddWithValue(
            "$contextVersionId",
            reader.IsDBNull(14) ? DBNull.Value : Guid.Parse(reader.GetString(14)).ToString("D")
        );
        insert.Parameters.AddWithValue(
            "$contextFingerprint",
            reader.IsDBNull(15) ? DBNull.Value : reader.GetString(15)
        );
        insert.ExecuteNonQuery();
        count++;
    }

    return count;
}

int CopyAiRequests(SqliteConnection source, SqliteConnection destination, SqliteTransaction transaction)
{
    if (!TableExists(source, "ai_requests"))
    {
        return 0;
    }

    var hasKind = ColumnExists(source, "ai_requests", "kind");
    var count = 0;
    using var select = source.CreateCommand();
    select.CommandText =
        "SELECT id, version_id, source_text, interpretation_json, created_at_utc, "
        + (hasKind ? "kind" : "'generation'")
        + " FROM ai_requests;";
    using var reader = select.ExecuteReader();
    while (reader.Read())
    {
        var kind = reader.IsDBNull(5) ? "generation" : reader.GetString(5);
        if (kind is not ("generation" or "command"))
        {
            kind = "generation";
        }

        using var insert = destination.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO ai_requests
                (id, version_id, source_text, interpretation_json, created_at_utc, kind)
            VALUES ($id, $versionId, $sourceText, $interpretation, $createdAt, $kind);
            """;
        insert.Parameters.AddWithValue("$id", Guid.Parse(reader.GetString(0)).ToString("D"));
        insert.Parameters.AddWithValue("$versionId", Guid.Parse(reader.GetString(1)).ToString("D"));
        insert.Parameters.AddWithValue("$sourceText", reader.GetString(2));
        insert.Parameters.AddWithValue("$interpretation", reader.GetString(3));
        insert.Parameters.AddWithValue("$createdAt", reader.GetString(4));
        insert.Parameters.AddWithValue("$kind", kind);
        insert.ExecuteNonQuery();
        count++;
    }

    return count;
}

SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
{
    var builder = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = mode,
        Pooling = false,
    };
    var connection = new SqliteConnection(builder.ToString());
    connection.Open();
    return connection;
}

void PublishOutput(string temporaryPath, string destination, bool overwrite)
{
    if (!File.Exists(destination))
    {
        File.Move(temporaryPath, destination);
        return;
    }

    if (!overwrite)
    {
        throw new IOException("Output already exists: " + destination);
    }

    try
    {
        File.Replace(temporaryPath, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
    }
    catch (Exception ex)
        when (ex is PlatformNotSupportedException or NotSupportedException
            || (ex is IOException && (ex.HResult & 0xFFFF) == 1)
        )
    {
        File.Move(temporaryPath, destination, overwrite: true);
    }
}

int ReadPragma(SqliteConnection connection, string sql)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
}

bool TableExists(SqliteConnection connection, string table)
{
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
    command.Parameters.AddWithValue("$name", table);
    return command.ExecuteScalar() is not null;
}

bool ColumnExists(SqliteConnection connection, string table, string column)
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

int CountRows(SqliteConnection connection, string table)
{
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM " + table + ";";
    return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
}

void PrintUsage()
{
    Console.WriteLine("Usage: Rosterithm.DocumentConverter <source.rosterithm> [-o <output.rosterithm>] [--force]");
    Console.WriteLine("Creates a new schema version 1 document; the source file is never modified.");
}

internal sealed record EmployeeRow(
    string Id,
    string LastName,
    string FirstName,
    string Position,
    string CreatedAt,
    string UpdatedAt,
    string? ArchivedAt,
    int SortOrder
);
