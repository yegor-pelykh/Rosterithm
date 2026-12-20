using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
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

        if (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new DocumentOperationException(DocumentErrorCode.AccessDenied, detail, innerException: exception);
        }

        if (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DocumentOperationException(DocumentErrorCode.NotFound, detail, innerException: exception);
        }

        if (exception is PathTooLongException or ArgumentException or NotSupportedException)
        {
            return new DocumentOperationException(DocumentErrorCode.InvalidPath, detail, innerException: exception);
        }

        if (IsDiskFull(exception))
        {
            return new DocumentOperationException(
                DocumentErrorCode.InsufficientStorage,
                detail,
                innerException: exception
            );
        }

        return new DocumentOperationException(DocumentErrorCode.Io, detail, innerException: exception);
    }

    public static DocumentOperationException MapSqlite(Exception exception, string? detail = null)
    {
        if (exception is DocumentOperationException documentException)
        {
            return documentException;
        }

        if (
            exception
            is FormatException
                or JsonException
                or InvalidOperationException
                or InvalidCastException
                or OverflowException
                or ArgumentOutOfRangeException
        )
        {
            return new DocumentOperationException(DocumentErrorCode.Corrupt, detail, innerException: exception);
        }

        if (exception is Microsoft.Data.Sqlite.SqliteException sqliteException)
        {
            return sqliteException.SqliteErrorCode switch
            {
                11 or 26 => new DocumentOperationException(
                    DocumentErrorCode.Corrupt,
                    detail,
                    innerException: exception
                ),
                13 => new DocumentOperationException(
                    DocumentErrorCode.InsufficientStorage,
                    detail,
                    innerException: exception
                ),
                8 => new DocumentOperationException(DocumentErrorCode.AccessDenied, detail, innerException: exception),
                5 or 6 => new DocumentOperationException(DocumentErrorCode.Locked, detail, innerException: exception),
                _ => MapIo(exception, detail),
            };
        }

        return MapIo(exception, detail);
    }

    private static int GetWin32Code(Exception exception)
    {
        return exception.HResult & 0xFFFF;
    }

    public static string NormalizePathForIdentity(string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows())
        {
            var resolved = ResolveFinalPath(fullPath);
            if (resolved is null)
            {
                var parent = Path.GetDirectoryName(fullPath);
                var leaf = Path.GetFileName(fullPath);
                if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(leaf))
                {
                    var resolvedParent = ResolveFinalPath(parent);
                    if (resolvedParent is not null)
                    {
                        resolved = Path.Combine(resolvedParent, leaf);
                    }
                }
            }

            if (resolved is not null)
            {
                fullPath = Path.TrimEndingDirectorySeparator(resolved);
            }
        }

        return fullPath.ToUpperInvariant();
    }

    public static string HashPathIdentity(string normalizedIdentity)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedIdentity));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string? ResolveFinalPath(string path)
    {
        using var handle = CreateFileW(
            path,
            0,
            FileShareRead | FileShareWrite | FileShareDelete,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero
        );
        if (handle.IsInvalid)
        {
            return null;
        }

        var capacity = 512;
        while (capacity <= 32768)
        {
            var builder = new StringBuilder(capacity);
            var length = GetFinalPathNameByHandleW(handle, builder, (uint)builder.Capacity, 0);
            if (length == 0)
            {
                return null;
            }

            if (length < builder.Capacity)
            {
                return builder.ToString(0, (int)length);
            }

            capacity = (int)length + 1;
        }

        return null;
    }

    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle file,
        StringBuilder path,
        uint pathLength,
        uint flags
    );
}
