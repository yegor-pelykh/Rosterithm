namespace Rosterithm.Application.Settings;

public interface IAppSettingsStore
{
    Task<AppSettings?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
