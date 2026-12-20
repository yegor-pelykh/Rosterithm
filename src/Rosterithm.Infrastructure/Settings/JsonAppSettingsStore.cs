using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.Settings;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Settings;

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private const long MaxFileLength = 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppDataPaths _paths;

    public JsonAppSettingsStore(AppDataPaths paths)
    {
        _paths = paths;
    }

    public async Task<AppSettings?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_paths.SettingsFilePath))
            {
                return null;
            }

            var info = new FileInfo(_paths.SettingsFilePath);
            if (info.Length > MaxFileLength)
            {
                return null;
            }

            var json = await File.ReadAllTextAsync(_paths.SettingsFilePath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            return JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
        }
        catch (Exception ex)
            when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        return AtomicJsonFile.WriteAsync(_paths.SettingsFilePath, json, cancellationToken);
    }
}
