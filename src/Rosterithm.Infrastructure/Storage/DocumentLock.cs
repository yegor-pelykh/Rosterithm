using System.IO;
using Rosterithm.Application.Documents;

namespace Rosterithm.Infrastructure.Storage;

internal static class DocumentLock
{
    /// <summary>
    /// Acquires an exclusive in-process/OS lock for a document path.
    /// The lock file is persistent; only the held OS handle protects the document.
    /// </summary>
    public static FileStream Acquire(AppDataPaths paths, string fullDocumentPath)
    {
        try
        {
            Directory.CreateDirectory(paths.LocksDirectory);
            var identity = ErrorMapping.NormalizePathForIdentity(fullDocumentPath);
            var lockPath = Path.Combine(paths.LocksDirectory, ErrorMapping.HashPathIdentity(identity) + ".lock");

            return new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None
            );
        }
        catch (Exception ex) when (ErrorMapping.IsSharingViolation(ex))
        {
            throw new DocumentOperationException(DocumentErrorCode.Locked, fullDocumentPath, innerException: ex);
        }
        catch (Exception ex)
        {
            throw ErrorMapping.MapIo(ex, fullDocumentPath);
        }
    }
}
