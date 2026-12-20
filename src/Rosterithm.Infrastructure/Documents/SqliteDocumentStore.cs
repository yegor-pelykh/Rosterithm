using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using Rosterithm.Application.Documents;
using Rosterithm.Domain.Collectives;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Documents;

public sealed class SqliteDocumentStore : IDocumentStore
{
    private const string SessionDatabaseFileName = "document.db";
    private const string SessionMarkerFileName = "session.lock";

    private readonly AppDataPaths _paths;

    public SqliteDocumentStore(AppDataPaths paths)
    {
        _paths = paths;
    }

    public Task<IDocumentSession> CreateAsync(
        string filePath,
        string collectiveName,
        CancellationToken cancellationToken = default
    )
    {
        return Task.Run(() => CreateCore(filePath, collectiveName, cancellationToken), cancellationToken);
    }

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => OpenCore(filePath, cancellationToken), cancellationToken);
    }

    private IDocumentSession CreateCore(string filePath, string collectiveName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CollectiveNamePolicy.TryNormalize(collectiveName, out var normalizedName))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidCollectiveName);
        }

        var fullPath = NormalizeDocumentPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            throw new DocumentOperationException(DocumentErrorCode.NotFound, fullPath);
        }

        FileStream? lockStream = null;
        string? sessionDirectory = null;
        FileStream? sessionMarker = null;
        try
        {
            lockStream = DocumentLock.Acquire(_paths, fullPath);
            (sessionDirectory, sessionMarker) = CreateSessionDirectory();
            var workingPath = Path.Combine(sessionDirectory, SessionDatabaseFileName);
            var now = DateTimeOffset.UtcNow;
            var collective = Collective.Create(normalizedName, now);

            WorkingCopyPublisher.InitializeNewDatabase(workingPath, collective.Id, collective.Name, now);
            var fingerprint = WorkingCopyPublisher.Publish(
                workingPath,
                fullPath,
                verifyTargetUnchanged: false,
                expectedTarget: null,
                cancellationToken
            );

            var info = new CollectiveInfo(
                collective.Id,
                collective.Name,
                collective.CreatedAtUtc,
                collective.UpdatedAtUtc
            );

            var session = new SqliteDocumentSession(
                _paths,
                fullPath,
                workingPath,
                sessionDirectory,
                sessionMarker,
                lockStream,
                fingerprint,
                info,
                DocumentSchema.Version,
                isDirty: false
            );

            lockStream = null;
            sessionMarker = null;
            sessionDirectory = null;
            return session;
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, fullPath);
        }
        finally
        {
            lockStream?.Dispose();
            sessionMarker?.Dispose();
            TryDeleteDirectory(sessionDirectory);
        }
    }

    private IDocumentSession OpenCore(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = NormalizeDocumentPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new DocumentOperationException(DocumentErrorCode.NotFound, fullPath);
        }

        FileStream? lockStream = null;
        string? sessionDirectory = null;
        FileStream? sessionMarker = null;
        try
        {
            lockStream = DocumentLock.Acquire(_paths, fullPath);
            var originalLength = new FileInfo(fullPath).Length;
            WorkingCopyPublisher.EnsureWorkingCopyAvailable(_paths.WorkingDirectory, originalLength);

            (sessionDirectory, sessionMarker) = CreateSessionDirectory();
            var workingPath = Path.Combine(sessionDirectory, SessionDatabaseFileName);
            var fingerprint = WorkingCopyPublisher.CopyFileWithHash(fullPath, workingPath, cancellationToken);
            WorkingCopyPublisher.PrepareWorkingCopy(workingPath);

            var (collective, schemaVersion) = ReadAndPrepareDocument(workingPath, fullPath, cancellationToken);

            var session = new SqliteDocumentSession(
                _paths,
                fullPath,
                workingPath,
                sessionDirectory,
                sessionMarker,
                lockStream,
                fingerprint,
                collective,
                schemaVersion,
                isDirty: false
            );

            lockStream = null;
            sessionMarker = null;
            sessionDirectory = null;
            return session;
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, fullPath);
        }
        finally
        {
            lockStream?.Dispose();
            sessionMarker?.Dispose();
            TryDeleteDirectory(sessionDirectory);
        }
    }

    private (CollectiveInfo Collective, int SchemaVersion) ReadAndPrepareDocument(
        string workingDatabasePath,
        string originalPath,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using var connection = SqliteFile.Open(workingDatabasePath);

            var applicationId = ReadPragmaInt(connection, "PRAGMA application_id;");
            if (applicationId != SqliteFile.ApplicationId)
            {
                throw new DocumentOperationException(DocumentErrorCode.NotRosterithmDocument, originalPath);
            }

            VerifyIntegrity(connection, originalPath);

            var version = ReadPragmaInt(connection, "PRAGMA user_version;");
            if (DocumentSchema.IsLegacyPrototype(connection))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.UnsupportedSchema,
                    originalPath,
                    actualSchemaVersion: version,
                    supportedSchemaVersion: DocumentSchema.Version
                );
            }

            if (version > DocumentSchema.Version)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.NewerSchema,
                    originalPath,
                    actualSchemaVersion: version,
                    supportedSchemaVersion: DocumentSchema.Version
                );
            }

            if (version < DocumentSchema.Version)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.UnsupportedSchema,
                    originalPath,
                    actualSchemaVersion: version,
                    supportedSchemaVersion: DocumentSchema.Version
                );
            }

            if (!DocumentSchema.HasRequiredSchema(connection))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath,
                    actualSchemaVersion: version,
                    supportedSchemaVersion: DocumentSchema.Version
                );
            }

            if (DocumentSchema.HasTriggersOrViews(connection))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath + ": document contains triggers or views"
                );
            }

            var collective = ReadCollective(connection, originalPath);
            return (collective, version);
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, originalPath);
        }
    }

    private static CollectiveInfo ReadCollective(SqliteConnection connection, string originalPath)
    {
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT document_id, name, created_at_utc, updated_at_utc
                FROM collective
                WHERE id = 1;
                """;
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath + ": collective row is missing"
                );
            }

            if (!Guid.TryParse(reader.GetString(0), out var documentId))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath + ": collective document_id is invalid"
                );
            }

            var name = reader.GetString(1);
            if (!CollectiveNamePolicy.TryNormalize(name, out var normalizedName))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath + ": collective name is invalid"
                );
            }

            if (
                !DateTimeOffset.TryParse(
                    reader.GetString(2),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var createdAt
                )
                || !DateTimeOffset.TryParse(
                    reader.GetString(3),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var updatedAt
                )
            )
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    originalPath + ": collective timestamps are invalid"
                );
            }

            return new CollectiveInfo(
                documentId,
                normalizedName,
                createdAt.ToUniversalTime(),
                updatedAt.ToUniversalTime()
            );
        }
        catch (SqliteException ex)
        {
            throw new DocumentOperationException(DocumentErrorCode.Corrupt, originalPath, innerException: ex);
        }
    }

    private static int ReadPragmaInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = command.ExecuteScalar();
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static void VerifyIntegrity(SqliteConnection connection, string originalPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        using var reader = command.ExecuteReader();
        var results = new List<string>();
        while (reader.Read())
        {
            results.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        if (results.Count != 1 || !string.Equals(results[0], "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentOperationException(
                DocumentErrorCode.Corrupt,
                originalPath + ": " + string.Join("; ", results.Take(5))
            );
        }
    }

    private (string Directory, FileStream Marker) CreateSessionDirectory()
    {
        try
        {
            Directory.CreateDirectory(_paths.WorkingDirectory);
            CleanupStaleSessionDirectories();
            var sessionDirectory = Path.Combine(_paths.WorkingDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionDirectory);
            try
            {
                var marker = new FileStream(
                    Path.Combine(sessionDirectory, SessionMarkerFileName),
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None
                );
                return (sessionDirectory, marker);
            }
            catch
            {
                TryDeleteDirectory(sessionDirectory);
                throw;
            }
        }
        catch (Exception ex)
        {
            throw ErrorMapping.MapIo(ex, _paths.WorkingDirectory);
        }
    }

    private void CleanupStaleSessionDirectories()
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(_paths.WorkingDirectory))
            {
                try
                {
                    var attributes = File.GetAttributes(directory);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    var markerPath = Path.Combine(directory, SessionMarkerFileName);
                    if (!File.Exists(markerPath))
                    {
                        continue;
                    }

                    using (
                        new FileStream(
                            markerPath,
                            FileMode.Open,
                            FileAccess.ReadWrite,
                            FileShare.None,
                            bufferSize: 1,
                            FileOptions.None
                        )
                    ) { }
                    Directory.Delete(directory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string NormalizeDocumentPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPath);
        }

        try
        {
            return SqliteFile.NormalizePath(filePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPath, filePath, innerException: ex);
        }
    }

    private static void TryDeleteDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        for (var attempt = 0; attempt < 3; attempt++)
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
