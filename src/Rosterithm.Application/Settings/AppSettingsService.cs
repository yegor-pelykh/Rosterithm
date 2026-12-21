namespace Rosterithm.Application.Settings;

public sealed class AppSettingsService
{
    private readonly IAppSettingsStore _store;
    private readonly ISystemCapabilities _capabilities;

    public AppSettingsService(IAppSettingsStore store, ISystemCapabilities capabilities)
    {
        _store = store;
        _capabilities = capabilities;
        Current = AppSettingsPolicy.CreateDefaults(capabilities.LogicalProcessors);
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings Current { get; private set; }

    public int MaxThreads => Math.Max(1, _capabilities.LogicalProcessors);

    public int LogicalProcessors => Math.Max(1, _capabilities.LogicalProcessors);

    public long TotalPhysicalMemoryBytes => _capabilities.TotalPhysicalMemoryBytes;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        AppSettings? loaded;
        try
        {
            loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            loaded = null;
        }

        Current = AppSettingsPolicy.Normalize(loaded, LogicalProcessors);
        SettingsChanged?.Invoke(this, Current);
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (!AppSettingsPolicy.TryValidate(settings, LogicalProcessors, out var error, out var normalized))
        {
            var detail =
                error == SettingsErrorCode.InvalidThreads
                    ? LogicalProcessors.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : null;
            throw new SettingsValidationException(error, detail);
        }

        await _store.SaveAsync(normalized, cancellationToken).ConfigureAwait(false);
        Current = normalized;
        SettingsChanged?.Invoke(this, Current);
    }

    public async Task SaveExportSettingsAsync(
        ExportSettings exportSettings,
        CancellationToken cancellationToken = default
    )
    {
        var candidate = Current with { Export = exportSettings };
        if (!AppSettingsPolicy.TryValidate(candidate, LogicalProcessors, out var error, out var normalized))
        {
            var detail =
                error == SettingsErrorCode.InvalidThreads
                    ? LogicalProcessors.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : null;
            throw new SettingsValidationException(error, detail);
        }

        await _store.SaveAsync(normalized, cancellationToken).ConfigureAwait(false);
        Current = normalized;
        SettingsChanged?.Invoke(this, Current);
    }
}
