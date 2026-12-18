using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.Settings;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Infrastructure.Settings;

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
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

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_paths.RootPath);
        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        var temporaryPath = _paths.SettingsFilePath + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            await using (
                var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.Asynchronous | FileOptions.WriteThrough
                )
            )
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _paths.SettingsFilePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch
            {
                // Best-effort cleanup of the temporary settings file.
            }
        }
    }
}
