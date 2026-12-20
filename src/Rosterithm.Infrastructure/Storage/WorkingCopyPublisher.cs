using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Rosterithm.Application.Documents;

namespace Rosterithm.Infrastructure.Storage;

internal sealed record DocumentFingerprint(long Length, string Sha256)
{
    public bool Matches(DocumentFingerprint other)
    {
        return Length == other.Length && string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class SqliteFile
{
    public const int ApplicationId = 0x52535448;

    public static SqliteConnection Open(
        string databasePath,
        SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate,
        bool configureDurability = true
    )
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = mode,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 5,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        if (configureDurability)
        {
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
        }

        return connection;
    }

    public static string NormalizePath(string path)
    {
        return Path.GetFullPath(path);
    }
}

internal static class WorkingCopyPublisher
{
    private const int BufferSize = 1024 * 1024;

    public static void InitializeNewDatabase(
        string databasePath,
        Guid documentId,
        string collectiveName,
        DateTimeOffset now
    )
    {
        try
        {
            using var connection = SqliteFile.Open(databasePath);
            ExecuteNonQuery(connection, "PRAGMA journal_mode=WAL;");

            using (var transaction = connection.BeginTransaction())
            {
                DocumentSchema.CreateInitialSchema(connection, transaction);

                using (var insertCollective = connection.CreateCommand())
                {
                    insertCollective.Transaction = transaction;
                    insertCollective.CommandText = """
                        INSERT INTO collective (id, document_id, name, created_at_utc, updated_at_utc)
                        VALUES (1, $documentId, $name, $createdAt, $updatedAt);
                        """;
                    insertCollective.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
                    insertCollective.Parameters.AddWithValue("$name", collectiveName);
                    insertCollective.Parameters.AddWithValue("$createdAt", now.ToUniversalTime().ToString("O"));
                    insertCollective.Parameters.AddWithValue("$updatedAt", now.ToUniversalTime().ToString("O"));
                    insertCollective.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            ExecuteNonQuery(connection, $"PRAGMA application_id = {SqliteFile.ApplicationId};");
            ExecuteNonQuery(connection, $"PRAGMA user_version = {DocumentSchema.Version};");
        }
        catch (Exception ex)
        {
            throw ErrorMapping.MapSqlite(ex, databasePath);
        }
    }

    public static void PrepareWorkingCopy(string workingDatabasePath)
    {
        try
        {
            using var connection = SqliteFile.Open(workingDatabasePath);
            using var journalMode = connection.CreateCommand();
            journalMode.CommandText = "PRAGMA journal_mode=WAL;";
            var mode = journalMode.ExecuteScalar()?.ToString();
            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Io,
                    "Working copy journal mode could not be switched to WAL: " + mode
                );
            }
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, workingDatabasePath);
        }
    }

    public static DocumentFingerprint Publish(
        string workingDatabasePath,
        string targetPath,
        bool verifyTargetUnchanged,
        DocumentFingerprint? expectedTarget,
        CancellationToken cancellationToken
    )
    {
        var fullTargetPath = SqliteFile.NormalizePath(targetPath);
        var targetDirectory = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrEmpty(targetDirectory) || !Directory.Exists(targetDirectory))
        {
            throw new DocumentOperationException(DocumentErrorCode.NotFound, fullTargetPath);
        }

        CheckpointAndVerify(workingDatabasePath);

        var stagingPath = Path.Combine(targetDirectory, $".{Path.GetFileName(fullTargetPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            var workingLength = new FileInfo(workingDatabasePath).Length;
            EnsureFreeSpace(targetDirectory, workingLength);

            CopyToNewFile(workingDatabasePath, stagingPath, cancellationToken);
            ValidateSnapshotFile(stagingPath);
            var snapshot = ComputeFingerprint(stagingPath, cancellationToken);

            if (verifyTargetUnchanged)
            {
                EnsureTargetUnchanged(fullTargetPath, expectedTarget, cancellationToken);
            }

            try
            {
                PublishSnapshotFile(stagingPath, fullTargetPath);
            }
            catch (Exception ex)
                when (verifyTargetUnchanged
                    && (
                        ex is FileNotFoundException or DirectoryNotFoundException || ErrorMapping.IsSharingViolation(ex)
                    )
                )
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.ExternalChange,
                    fullTargetPath,
                    innerException: ex
                );
            }

            TryDeleteFile(fullTargetPath + "-wal");
            TryDeleteFile(fullTargetPath + "-shm");
            TryDeleteFile(fullTargetPath + "-journal");

            return snapshot;
        }
        catch (DocumentOperationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw ErrorMapping.MapIo(ex, fullTargetPath);
        }
        finally
        {
            TryDeleteFile(stagingPath);
            TryDeleteFile(stagingPath + "-wal");
            TryDeleteFile(stagingPath + "-shm");
        }
    }

    public static DocumentFingerprint ComputeFingerprint(string path, CancellationToken cancellationToken)
    {
        try
        {
            return ComputeFingerprintCore(path, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DocumentOperationException)
        {
            throw ErrorMapping.MapIo(ex, path);
        }
    }

    private static DocumentFingerprint ComputeFingerprintCore(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan
        );
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long length = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.AppendData(buffer, 0, read);
            length += read;
        }

        var hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        return new DocumentFingerprint(length, hash);
    }

    public static DocumentFingerprint CopyFileWithHash(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken
    )
    {
        return CopyToNewFile(sourcePath, destinationPath, cancellationToken);
    }

    public static void EnsureWorkingCopyAvailable(string directory, long requiredBytes)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex)
        {
            throw ErrorMapping.MapIo(ex, directory);
        }

        EnsureFreeSpace(directory, requiredBytes);
    }

    private static void PublishSnapshotFile(string stagingPath, string targetPath)
    {
        if (!File.Exists(targetPath))
        {
            File.Move(stagingPath, targetPath);
            return;
        }

        try
        {
            File.Replace(stagingPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        catch (Exception ex)
            when (ex is PlatformNotSupportedException or NotSupportedException
                || (ex is IOException && (ex.HResult & 0xFFFF) == 1)
            )
        {
            File.Move(stagingPath, targetPath, overwrite: true);
        }
    }

    private static void CheckpointAndVerify(string workingDatabasePath)
    {
        try
        {
            if (!File.Exists(workingDatabasePath))
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.Io,
                    "Working copy is missing: " + workingDatabasePath
                );
            }

            using var connection = SqliteFile.Open(workingDatabasePath, SqliteOpenMode.ReadWrite);

            using (var checkpoint = connection.CreateCommand())
            {
                checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                using var reader = checkpoint.ExecuteReader();
                if (!reader.Read() || reader.GetInt32(0) != 0)
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.Io,
                        "WAL checkpoint did not complete (busy)."
                    );
                }
            }

            VerifyIntegrity(connection, workingDatabasePath);
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, workingDatabasePath);
        }
    }

    private static void ValidateSnapshotFile(string stagingPath)
    {
        try
        {
            using (var connection = SqliteFile.Open(stagingPath, SqliteOpenMode.ReadWrite, configureDurability: false))
            {
                using (var journalMode = connection.CreateCommand())
                {
                    journalMode.CommandText = "PRAGMA journal_mode=DELETE;";
                    var mode = journalMode.ExecuteScalar()?.ToString();
                    if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new DocumentOperationException(
                            DocumentErrorCode.Io,
                            "Snapshot journal mode could not be switched to DELETE: " + mode
                        );
                    }
                }

                VerifyIntegrity(connection, stagingPath);
                VerifyDocumentHeader(connection, stagingPath);
            }

            TryDeleteFile(stagingPath + "-wal");
            TryDeleteFile(stagingPath + "-shm");
            TryDeleteFile(stagingPath + "-journal");
        }
        catch (Exception ex) when (ex is not DocumentOperationException and not OperationCanceledException)
        {
            throw ErrorMapping.MapSqlite(ex, stagingPath);
        }
    }

    private static void VerifyDocumentHeader(SqliteConnection connection, string path)
    {
        using var applicationId = connection.CreateCommand();
        applicationId.CommandText = "PRAGMA application_id;";
        if (
            Convert.ToInt32(applicationId.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)
            != SqliteFile.ApplicationId
        )
        {
            throw new DocumentOperationException(DocumentErrorCode.Corrupt, path + ": invalid application id");
        }

        using var userVersion = connection.CreateCommand();
        userVersion.CommandText = "PRAGMA user_version;";
        if (
            Convert.ToInt32(userVersion.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)
            != DocumentSchema.Version
        )
        {
            throw new DocumentOperationException(DocumentErrorCode.Corrupt, path + ": invalid schema version");
        }

        if (!DocumentSchema.HasRequiredSchema(connection))
        {
            throw new DocumentOperationException(DocumentErrorCode.Corrupt, path + ": required schema is missing");
        }

        if (DocumentSchema.HasTriggersOrViews(connection))
        {
            throw new DocumentOperationException(
                DocumentErrorCode.Corrupt,
                path + ": document contains triggers or views"
            );
        }
    }

    private static void VerifyIntegrity(SqliteConnection connection, string databasePath)
    {
        using var integrity = connection.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check;";
        using var reader = integrity.ExecuteReader();
        var results = new List<string>();
        while (reader.Read())
        {
            results.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        if (results.Count != 1 || !string.Equals(results[0], "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentOperationException(
                DocumentErrorCode.Corrupt,
                databasePath + ": " + string.Join("; ", results.Take(5))
            );
        }
    }

    private static void EnsureTargetUnchanged(
        string targetPath,
        DocumentFingerprint? expectedTarget,
        CancellationToken cancellationToken
    )
    {
        if (expectedTarget is null)
        {
            throw new InvalidOperationException("Expected fingerprint is required for an external-change check.");
        }

        try
        {
            if (!File.Exists(targetPath))
            {
                throw new DocumentOperationException(DocumentErrorCode.ExternalChange, targetPath);
            }

            var current = ComputeFingerprintCore(targetPath, cancellationToken);
            if (!current.Matches(expectedTarget))
            {
                throw new DocumentOperationException(DocumentErrorCode.ExternalChange, targetPath);
            }
        }
        catch (Exception ex)
            when (ex is FileNotFoundException or DirectoryNotFoundException || ErrorMapping.IsSharingViolation(ex))
        {
            throw new DocumentOperationException(DocumentErrorCode.ExternalChange, targetPath, innerException: ex);
        }
    }

    private static DocumentFingerprint CopyToNewFile(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken
    )
    {
        FileStream? source = null;
        FileStream? destination = null;
        try
        {
            source = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.SequentialScan
            );
            destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.SequentialScan | FileOptions.WriteThrough
            );

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
                destination.Write(buffer, 0, read);
                total += read;
            }

            destination.Flush(flushToDisk: true);
            var hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            return new DocumentFingerprint(total, hash);
        }
        finally
        {
            destination?.Dispose();
            source?.Dispose();
        }
    }

    private static void EnsureFreeSpace(string directory, long requiredBytes)
    {
        if (requiredBytes <= 0)
        {
            return;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes)
            {
                throw new DocumentOperationException(DocumentErrorCode.InsufficientStorage, directory);
            }
        }
        catch (ArgumentException) { }
    }

    private static void ExecuteNonQuery(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }
}
