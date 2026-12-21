namespace Rosterithm.Application.Settings;

public enum SettingsErrorCode
{
    InvalidLanguage,
    InvalidContextSize,
    InvalidThreads,
    InvalidBackend,
    ModelFileNotFound,
    InvalidAppearance,
    InvalidExport,
}

public sealed class SettingsValidationException : Exception
{
    public SettingsValidationException(SettingsErrorCode code, string? detail = null, Exception? innerException = null)
        : base(detail is null ? code.ToString() : $"{code}: {detail}", innerException)
    {
        Code = code;
        Detail = detail;
    }

    public SettingsErrorCode Code { get; }

    public string? Detail { get; }
}
