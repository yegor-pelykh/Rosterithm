using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;

namespace Rosterithm.Application.Settings;

public enum SettingsTransferErrorCode
{
    InvalidFormat,
    WrongKind,
    InvalidEmployeeEntry,
    InvalidData,
    UnresolvedDirectoryEmployees,
    UnresolvedEmployees,
    InvalidAvailability,
    InvalidConfig,
}

public sealed class SettingsTransferException : Exception
{
    public SettingsTransferException(
        SettingsTransferErrorCode code,
        string? detail = null,
        IReadOnlyList<string>? items = null,
        PlanningConfigErrorCode? planningError = null,
        Exception? innerException = null
    )
        : base(detail ?? code.ToString(), innerException)
    {
        Code = code;
        Detail = detail;
        Items = items ?? [];
        PlanningError = planningError;
    }

    public SettingsTransferErrorCode Code { get; }

    public string? Detail { get; }

    public IReadOnlyList<string> Items { get; }

    public PlanningConfigErrorCode? PlanningError { get; }
}

internal static class DialogSettingsFormat
{
    public const string FormatName = "rosterithm.settings";
    public const int Version = 1;
    public const string MonthEmployeesKind = "monthEmployees";
    public const string PlanningKind = "planning";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, JsonOptions);
    }

    public static T DeserializeEnvelope<T>(string json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidFormat);
        }

        T? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidFormat, innerException: ex);
        }

        return envelope ?? throw new SettingsTransferException(SettingsTransferErrorCode.InvalidFormat);
    }

    public static void ValidateEnvelope(string? format, int? version, string? kind, string expectedKind)
    {
        if (!string.Equals(format, FormatName, StringComparison.OrdinalIgnoreCase))
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidFormat);
        }

        if (version is <= 0)
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidFormat);
        }

        if (!string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new SettingsTransferException(
                SettingsTransferErrorCode.WrongKind,
                string.IsNullOrWhiteSpace(kind) ? "?" : kind.Trim()
            );
        }
    }
}

public sealed record PeriodRosterExportEntry(Employee Employee, DateOnly AvailableFrom, DateOnly AvailableTo);

public sealed record PeriodRosterImportEntry(Guid EmployeeId, DateOnly AvailableFrom, DateOnly AvailableTo);

public static class PeriodRosterSettingsTransfer
{
    private sealed class RosterSettingsFile
    {
        public string? Format { get; set; }
        public int? Version { get; set; }
        public string? Kind { get; set; }
        public RosterData? MonthEmployees { get; set; }
    }

    private sealed class RosterData
    {
        public int? Year { get; set; }
        public int? Month { get; set; }
        public List<RosterEntry?>? Employees { get; set; }
    }

    private sealed class RosterEntry
    {
        public Guid? Id { get; set; }
        public string? LastName { get; set; }
        public string? FirstName { get; set; }
        public string? Position { get; set; }
        public string? AvailableFrom { get; set; }
        public string? AvailableTo { get; set; }
    }

    public static string Serialize(int year, int month, IReadOnlyList<PeriodRosterExportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seenIds = new HashSet<Guid>();
        var file = new RosterSettingsFile
        {
            Format = DialogSettingsFormat.FormatName,
            Version = DialogSettingsFormat.Version,
            Kind = DialogSettingsFormat.MonthEmployeesKind,
            MonthEmployees = new RosterData
            {
                Year = year,
                Month = month,
                Employees = entries
                    .Select(entry =>
                    {
                        if (entry is null || !seenIds.Add(entry.Employee.Id))
                        {
                            throw new SettingsTransferException(
                                SettingsTransferErrorCode.InvalidData,
                                "month employees"
                            );
                        }

                        if (entry.AvailableFrom > entry.AvailableTo)
                        {
                            throw new SettingsTransferException(
                                SettingsTransferErrorCode.InvalidAvailability,
                                items: [entry.Employee.DisplayName]
                            );
                        }

                        return (RosterEntry?)
                            new RosterEntry
                            {
                                Id = entry.Employee.Id,
                                LastName = entry.Employee.LastName,
                                FirstName = entry.Employee.FirstName,
                                Position = entry.Employee.Position,
                                AvailableFrom = FormatDate(entry.AvailableFrom),
                                AvailableTo = FormatDate(entry.AvailableTo),
                            };
                    })
                    .ToList(),
            },
        };
        return DialogSettingsFormat.Serialize(file);
    }

    public static IReadOnlyList<PeriodRosterImportEntry> Deserialize(
        string json,
        int year,
        int month,
        IReadOnlyList<Employee> directory
    )
    {
        ArgumentNullException.ThrowIfNull(directory);
        var file = DialogSettingsFormat.DeserializeEnvelope<RosterSettingsFile>(json);
        DialogSettingsFormat.ValidateEnvelope(
            file.Format,
            file.Version,
            file.Kind,
            DialogSettingsFormat.MonthEmployeesKind
        );
        var data = file.MonthEmployees
            ?? throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "monthEmployees");
        if (data.Employees is null)
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "employees");
        }

        var periodStart = new DateOnly(year, month, 1);
        var periodEnd = periodStart.AddMonths(1).AddDays(-1);
        var unresolved = new List<string>();
        var invalidAvailability = new List<string>();
        var seenIds = new HashSet<Guid>();
        var result = new List<PeriodRosterImportEntry>(data.Employees.Count);
        for (var index = 0; index < data.Employees.Count; index++)
        {
            var entry = data.Employees[index];
            if (entry is null)
            {
                throw new SettingsTransferException(
                    SettingsTransferErrorCode.InvalidEmployeeEntry,
                    (index + 1).ToString(CultureInfo.InvariantCulture)
                );
            }

            var employee = ResolveEmployee(entry, directory);
            var description = DescribeEntry(entry, index);
            if (employee is null)
            {
                if (!unresolved.Contains(description, StringComparer.Ordinal))
                {
                    unresolved.Add(description);
                }

                continue;
            }

            if (!seenIds.Add(employee.Id))
            {
                throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "duplicate employee");
            }

            var fromDate = periodStart;
            var toDate = periodEnd;
            var validFrom =
                string.IsNullOrWhiteSpace(entry.AvailableFrom) || TryParseDate(entry.AvailableFrom, out fromDate);
            var validTo = string.IsNullOrWhiteSpace(entry.AvailableTo) || TryParseDate(entry.AvailableTo, out toDate);
            if (!validFrom || !validTo || fromDate < periodStart || toDate > periodEnd || fromDate > toDate)
            {
                if (!invalidAvailability.Contains(employee.DisplayName, StringComparer.Ordinal))
                {
                    invalidAvailability.Add(employee.DisplayName);
                }

                continue;
            }

            result.Add(new PeriodRosterImportEntry(employee.Id, fromDate, toDate));
        }

        if (unresolved.Count > 0)
        {
            throw new SettingsTransferException(
                SettingsTransferErrorCode.UnresolvedDirectoryEmployees,
                items: unresolved
            );
        }

        if (invalidAvailability.Count > 0)
        {
            throw new SettingsTransferException(
                SettingsTransferErrorCode.InvalidAvailability,
                items: invalidAvailability
            );
        }

        return result;
    }

    private static Employee? ResolveEmployee(RosterEntry entry, IReadOnlyList<Employee> directory)
    {
        if (entry.Id is Guid id)
        {
            var byId = directory.FirstOrDefault(employee => employee.Id == id);
            if (byId is not null)
            {
                return byId;
            }
        }

        var fullName = NormalizeName(entry.LastName, entry.FirstName);
        if (fullName.Length == 0)
        {
            return null;
        }

        var matches = directory
            .Where(employee =>
                string.Equals(NormalizeName(employee.LastName, employee.FirstName), fullName, StringComparison.Ordinal)
            )
            .ToArray();
        if (matches.Length == 1)
        {
            return matches[0];
        }

        if (matches.Length > 1)
        {
            var position = NormalizeText(entry.Position);
            var positionMatches = matches
                .Where(employee => string.Equals(NormalizeText(employee.Position), position, StringComparison.Ordinal))
                .ToArray();
            if (positionMatches.Length == 1)
            {
                return positionMatches[0];
            }
        }

        return null;
    }

    private static string DescribeEntry(RosterEntry entry, int index)
    {
        var description = string.Join(
            " ",
            new[] { entry.LastName, entry.FirstName }.Where(part => !string.IsNullOrWhiteSpace(part))
        );
        if (!string.IsNullOrWhiteSpace(entry.Position))
        {
            description = description.Length == 0 ? entry.Position.Trim() : $"{description} ({entry.Position.Trim()})";
        }

        return description.Length == 0 ? (index + 1).ToString(CultureInfo.InvariantCulture) : description;
    }

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        return DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date
        );
    }

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string NormalizeName(string? lastName, string? firstName)
    {
        return $"{lastName} {firstName}".Trim().ToLowerInvariant().Replace('ё', 'е');
    }

    private static string NormalizeText(string? value) =>
        value?.Trim().ToLowerInvariant().Replace('ё', 'е') ?? string.Empty;
}
