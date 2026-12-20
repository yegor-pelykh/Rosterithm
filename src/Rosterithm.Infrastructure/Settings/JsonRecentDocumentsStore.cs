using System.IO;
using System.Text;
using System.Text.Json;
using Rosterithm.Application.Settings;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Settings;

public sealed class JsonRecentDocumentsStore : IRecentDocumentsStore
{
    private const long MaxFileLength = 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppDataPaths _paths;

    public JsonRecentDocumentsStore(AppDataPaths paths)
    {
        _paths = paths;
    }

    public async Task<IReadOnlyList<RecentDocumentInfo>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_paths.RecentDocumentsFilePath))
            {
                return [];
            }

            var info = new FileInfo(_paths.RecentDocumentsFilePath);
            if (info.Length > MaxFileLength)
            {
                return [];
            }

            var json = await File.ReadAllTextAsync(_paths.RecentDocumentsFilePath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<RecentDocumentInfo>>(json, SerializerOptions) ?? [];
        }
        catch (Exception ex)
            when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
    }

    public Task SaveAsync(IReadOnlyList<RecentDocumentInfo> documents, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(documents, SerializerOptions);
        return AtomicJsonFile.WriteAsync(_paths.RecentDocumentsFilePath, json, cancellationToken);
    }
}
