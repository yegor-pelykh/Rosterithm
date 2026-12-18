using System.IO;
using System.Security.Cryptography;
using System.Text;
using Rosterithm.Application.Documents;

namespace Rosterithm.Infrastructure.Storage;

internal static class ErrorMapping
{
    public const int ErrorSharingViolation = 32;
    public const int ErrorLockViolation = 33;
    public const int ErrorHandleDiskFull = 39;
    public const int ErrorDiskFull = 112;

    public static bool IsSharingViolation(Exception exception)
    {
        return exception is IOException && GetWin32Code(exception) is ErrorSharingViolation or ErrorLockViolation;
    }

    public static bool IsDiskFull(Exception exception)
    {
        return exception is IOException && GetWin32Code(exception) is ErrorDiskFull or ErrorHandleDiskFull;
    }

    public static DocumentOperationException MapIo(Exception exception, string? detail = null)
    {
        if (exception is DocumentOperationException documentException)
        {
            return documentException;
        }

        var effectiveDetail = detail;

        if (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new DocumentOperationException(
                DocumentErrorCode.AccessDenied,
                effectiveDetail,
                innerException: exception
            );
        }

        if (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DocumentOperationException(
                DocumentErrorCode.NotFound,
                effectiveDetail,
                innerException: exception
            );
        }

        if (exception is PathTooLongException or ArgumentException or NotSupportedException)
        {
            return new DocumentOperationException(
                DocumentErrorCode.InvalidPath,
                effectiveDetail,
                innerException: exception
            );
        }

        if (IsDiskFull(exception))
        {
            return new DocumentOperationException(
                DocumentErrorCode.InsufficientStorage,
                effectiveDetail,
                innerException: exception
            );
        }

        if (exception is IOException)
        {
            return new DocumentOperationException(DocumentErrorCode.Io, effectiveDetail, innerException: exception);
        }

        return new DocumentOperationException(DocumentErrorCode.Io, effectiveDetail, innerException: exception);
    }

    public static DocumentOperationException MapSqlite(Exception exception, string? detail = null)
    {
        if (exception is DocumentOperationException documentException)
        {
            return documentException;
        }

        if (exception is Microsoft.Data.Sqlite.SqliteException sqliteException)
        {
            // SQLITE_CORRUPT (11), SQLITE_NOTADB (26)
            if (sqliteException.SqliteErrorCode is 11 or 26)
            {
                return new DocumentOperationException(DocumentErrorCode.Corrupt, detail, innerException: exception);
            }
        }

        return MapIo(exception, detail);
    }

    private static int GetWin32Code(Exception exception)
    {
        return exception.HResult & 0xFFFF;
    }

    public static string NormalizePathForIdentity(string path)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.ToUpperInvariant();
    }

    public static string HashPathIdentity(string normalizedIdentity)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedIdentity));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
