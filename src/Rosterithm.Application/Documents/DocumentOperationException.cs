namespace Rosterithm.Application.Documents;

public sealed class DocumentOperationException : Exception
{
    public DocumentOperationException(
        DocumentErrorCode code,
        string? detail = null,
        int? actualSchemaVersion = null,
        int? supportedSchemaVersion = null,
        Exception? innerException = null
    )
        : base(BuildMessage(code, detail, actualSchemaVersion, supportedSchemaVersion), innerException)
    {
        Code = code;
        Detail = detail;
        ActualSchemaVersion = actualSchemaVersion;
        SupportedSchemaVersion = supportedSchemaVersion;
    }

    public DocumentErrorCode Code { get; }

    public string? Detail { get; }

    public int? ActualSchemaVersion { get; }

    public int? SupportedSchemaVersion { get; }

    private static string BuildMessage(
        DocumentErrorCode code,
        string? detail,
        int? actualSchemaVersion,
        int? supportedSchemaVersion
    )
    {
        return (code, detail, actualSchemaVersion, supportedSchemaVersion) switch
        {
            (_, _, not null, not null) =>
                $"{code}: actual schema {actualSchemaVersion}, supported {supportedSchemaVersion}.",
            (_, not null, _, _) => $"{code}: {detail}",
            _ => code.ToString(),
        };
    }
}
