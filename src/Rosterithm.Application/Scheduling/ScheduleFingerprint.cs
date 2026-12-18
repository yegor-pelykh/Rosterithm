using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public static class ScheduleFingerprint
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Compute(ScheduleVersionView view)
    {
        var payload = new
        {
            year = view.Year,
            month = view.Month,
            parameters = new
            {
                maxShiftMinutes = view.Parameters.MaxShiftMinutes,
                nightStartMinute = view.Parameters.NightStartMinute,
                nightEndMinute = view.Parameters.NightEndMinute,
            },
            roster = view
                .Roster.OrderBy(employee => employee.SortOrder)
                .ThenBy(employee => employee.EmployeeId)
                .Select(employee => new
                {
                    employeeId = employee.EmployeeId,
                    lastName = employee.LastName,
                    firstName = employee.FirstName,
                    position = employee.Position,
                    availableFrom = employee.AvailableFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    availableTo = employee.AvailableTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                })
                .ToArray(),
            config = view.Config,
            assignments = view
                .Assignments.OrderBy(pair => pair.Key.EmployeeId)
                .ThenBy(pair => pair.Key.Date)
                .Select(pair => new
                {
                    employeeId = pair.Key.EmployeeId,
                    date = pair.Key.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    status = (int)pair.Value.Status,
                    startMinute = pair.Value.StartMinute,
                    durationMinutes = pair.Value.DurationMinutes,
                })
                .ToArray(),
        };

        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
