namespace Rosterithm.Application.Settings;

public interface IAppSettingsStore
{
    /// <summary>
    /// Loads settings. Returns null when the settings file does not exist or cannot be interpreted.
    /// </summary>
    Task<AppSettings?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
