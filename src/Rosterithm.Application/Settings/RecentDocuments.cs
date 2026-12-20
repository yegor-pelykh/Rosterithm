using System.IO;

namespace Rosterithm.Application.Settings;

public sealed record RecentDocumentInfo(string FilePath, string DisplayName, DateTimeOffset LastOpenedAtUtc);

public interface IRecentDocumentsStore
{
    Task<IReadOnlyList<RecentDocumentInfo>> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(IReadOnlyList<RecentDocumentInfo> documents, CancellationToken cancellationToken = default);
}

public sealed class RecentDocumentsService
{
    public const int MaxDocuments = 10;

    private readonly IRecentDocumentsStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<RecentDocumentInfo> _documents = [];

    public RecentDocumentsService(IRecentDocumentsStore store)
    {
        _store = store;
    }

    public IReadOnlyList<RecentDocumentInfo> Documents => _documents;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<RecentDocumentInfo> loaded;
            try
            {
                loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                loaded = [];
            }

            _documents = Normalize(loaded);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<RecentDocumentInfo>> RecordAsync(
        string filePath,
        string displayName,
        DateTimeOffset openedAtUtc,
        CancellationToken cancellationToken = default
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var updated = Normalize(
                new[] { new RecentDocumentInfo(filePath, displayName, openedAtUtc.ToUniversalTime()) }.Concat(
                    _documents
                )
            );
            var previous = _documents;
            _documents = updated;
            try
            {
                await _store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or OutOfMemoryException)
            {
                _documents = previous;
                throw;
            }
            catch
            {
                _documents = previous;
                return previous;
            }

            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<RecentDocumentInfo>> RemoveAsync(
        string filePath,
        CancellationToken cancellationToken = default
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return _documents;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(filePath.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return _documents;
            }

            var updated = _documents
                .Where(document => !string.Equals(document.FilePath, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (updated.Length == _documents.Count)
            {
                return _documents;
            }

            var previous = _documents;
            _documents = updated;
            try
            {
                await _store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or OutOfMemoryException)
            {
                _documents = previous;
                throw;
            }
            catch
            {
                _documents = previous;
                return previous;
            }

            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IReadOnlyList<RecentDocumentInfo> Normalize(IEnumerable<RecentDocumentInfo>? documents)
    {
        if (documents is null)
        {
            return [];
        }

        var result = new List<RecentDocumentInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in documents.OrderByDescending(item => item?.LastOpenedAtUtc))
        {
            if (document is null || string.IsNullOrWhiteSpace(document.FilePath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(document.FilePath.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!seen.Add(fullPath))
            {
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(document.DisplayName)
                ? Path.GetFileNameWithoutExtension(fullPath)
                : document.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = fullPath;
            }

            result.Add(new RecentDocumentInfo(fullPath, displayName, document.LastOpenedAtUtc));
            if (result.Count >= MaxDocuments)
            {
                break;
            }
        }

        return result;
    }
}
