using System.Globalization;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

internal static class AiScheduleParsing
{
    internal static readonly DemandDay NeutralNonWorkingDay = new(false, 9 * 60, 18 * 60, 1, 5);

    private static readonly Dictionary<string, DayOfWeek> DayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mon"] = DayOfWeek.Monday,
        ["monday"] = DayOfWeek.Monday,
        ["пн"] = DayOfWeek.Monday,
        ["понедельник"] = DayOfWeek.Monday,
        ["понеділок"] = DayOfWeek.Monday,
        ["tue"] = DayOfWeek.Tuesday,
        ["tuesday"] = DayOfWeek.Tuesday,
        ["вт"] = DayOfWeek.Tuesday,
        ["вторник"] = DayOfWeek.Tuesday,
        ["вівторок"] = DayOfWeek.Tuesday,
        ["wed"] = DayOfWeek.Wednesday,
        ["wednesday"] = DayOfWeek.Wednesday,
        ["ср"] = DayOfWeek.Wednesday,
        ["среда"] = DayOfWeek.Wednesday,
        ["середа"] = DayOfWeek.Wednesday,
        ["thu"] = DayOfWeek.Thursday,
        ["thursday"] = DayOfWeek.Thursday,
        ["чт"] = DayOfWeek.Thursday,
        ["четверг"] = DayOfWeek.Thursday,
        ["четвер"] = DayOfWeek.Thursday,
        ["fri"] = DayOfWeek.Friday,
        ["friday"] = DayOfWeek.Friday,
        ["пт"] = DayOfWeek.Friday,
        ["пятница"] = DayOfWeek.Friday,
        ["п'ятниця"] = DayOfWeek.Friday,
        ["п’ятниця"] = DayOfWeek.Friday,
        ["sat"] = DayOfWeek.Saturday,
        ["saturday"] = DayOfWeek.Saturday,
        ["сб"] = DayOfWeek.Saturday,
        ["суббота"] = DayOfWeek.Saturday,
        ["субота"] = DayOfWeek.Saturday,
        ["sun"] = DayOfWeek.Sunday,
        ["sunday"] = DayOfWeek.Sunday,
        ["вс"] = DayOfWeek.Sunday,
        ["нд"] = DayOfWeek.Sunday,
        ["воскресенье"] = DayOfWeek.Sunday,
        ["неделя"] = DayOfWeek.Sunday,
        ["неділя"] = DayOfWeek.Sunday,
    };

    internal const string AllEmployeesCycleReference = "*";

    internal static bool IsAllEmployeesReference(string? text)
    {
        if (string.Equals(text?.Trim(), AllEmployeesCycleReference, StringComparison.Ordinal))
        {
            return true;
        }

        return NormalizeText(text) switch
        {
            "all"
            or "all employees"
            or "all staff"
            or "everyone"
            or "every employee"
            or "everybody"
            or "все"
            or "все сотрудники"
            or "все работники"
            or "весь коллектив"
            or "каждый сотрудник"
            or "каждому сотруднику"
            or "каждого сотрудника"
            or "всем сотрудникам"
            or "каждому работнику"
            or "всі"
            or "всі співробітники"
            or "всі працівники"
            or "весь колектив"
            or "кожен співробітник"
            or "кожному співробітнику"
            or "кожного співробітника"
            or "всім співробітникам"
            or "кожному працівнику" => true,
            _ => false,
        };
    }

    internal static Employee? ResolveEmployee(
        string? text,
        IReadOnlyList<Employee> employees,
        out IReadOnlyList<string> candidates
    )
    {
        var query = NormalizeText(text);
        candidates = [];
        if (query.Length == 0)
        {
            return null;
        }

        var matches = new List<Employee>();
        foreach (var employee in employees)
        {
            var keys = new[]
            {
                NormalizeText(employee.LastName),
                NormalizeText(employee.FirstName),
                NormalizeText(employee.LastName + " " + employee.FirstName),
                NormalizeText(employee.FirstName + " " + employee.LastName),
            };
            if (keys.Any(key => key.Length > 0 && string.Equals(key, query, StringComparison.Ordinal)))
            {
                matches.Add(employee);
            }
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (matches.Count > 1)
        {
            candidates = matches.Select(employee => employee.DisplayName).Distinct().ToArray();
            return null;
        }

        var suggestions = employees
            .Where(employee =>
            {
                var keys = new[]
                {
                    NormalizeText(employee.LastName),
                    NormalizeText(employee.LastName + " " + employee.FirstName),
                };
                return keys.Any(key =>
                    key.Length >= 3
                    && (key.Contains(query, StringComparison.Ordinal) || query.Contains(key, StringComparison.Ordinal))
                );
            })
            .Select(employee => employee.DisplayName)
            .Distinct()
            .Take(5)
            .ToArray();
        candidates = suggestions;
        return null;
    }

    internal static void AddEmployeeClarification(
        string? name,
        IReadOnlyList<string> candidates,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        var text = (name ?? string.Empty).Trim();
        if (candidates.Count > 1)
        {
            addClarification("ambiguous_employee", text, candidates);
        }
        else
        {
            addClarification("unknown_employee", text, candidates);
        }
    }

    internal static bool TryParseDay(string? text, out DayOfWeek day)
    {
        day = default;
        var normalized = NormalizeText(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        normalized = normalized.TrimEnd('.');
        if (DayNames.TryGetValue(normalized, out day))
        {
            return true;
        }

        if (normalized.Length > 3 && DayNames.TryGetValue(normalized[..3], out day))
        {
            return true;
        }

        return false;
    }

    internal static bool TryParseDate(string? text, out DateOnly date)
    {
        date = default;
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        var spaceIndex = value.IndexOfAny([' ', 'T']);
        if (spaceIndex > 0)
        {
            value = value[..spaceIndex];
        }

        string[] formats =
        [
            "yyyy-MM-dd",
            "yyyy-M-d",
            "yyyy.MM.dd",
            "yyyy/M/d",
            "dd.MM.yyyy",
            "d.M.yyyy",
            "dd/MM/yyyy",
            "d/M/yyyy",
        ];
        if (DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        return DateOnly.TryParse(value, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out date)
            || DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    internal static bool IsEmptyNightWindow(AiRawNightWindow raw)
    {
        return string.IsNullOrWhiteSpace(raw.Start) && string.IsNullOrWhiteSpace(raw.End);
    }

    internal static bool TryParseNightWindow(AiRawNightWindow? raw, out NightWindow window)
    {
        window = NightWindow.Default;
        if (raw is null)
        {
            return false;
        }

        if (!TryParseTime(raw.Start, out var start) || !TryParseTime(raw.End, out var end))
        {
            return false;
        }

        return NightWindow.TryValidate(new NightWindow(start, end), out window);
    }

    internal static bool TryParseTime(string? text, out int minute)
    {
        minute = 0;
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (!value.Contains(':'))
        {
            if (
                !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
                || hours is < 0 or > 24
            )
            {
                return false;
            }

            minute = hours * 60;
            return hours != 24 || value == "24";
        }

        var parts = value.Split(':');
        if (
            parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
        )
        {
            return false;
        }

        if (h == 24 && m == 0)
        {
            minute = 1440;
            return true;
        }

        if (h is < 0 or > 23 || m is < 0 or > 59)
        {
            return false;
        }

        minute = h * 60 + m;
        return minute % 30 == 0;
    }

    internal static bool TryParseRestUnit(string? text, out MinRestUnit unit)
    {
        unit = NormalizeText(text) switch
        {
            "hours" or "hour" or "h" or "часы" or "час" or "часа" or "часов" or "години" or "година" or "годин" =>
                MinRestUnit.Hours,
            "days" or "day" or "d" or "дни" or "день" or "дня" or "дней" or "дні" or "день" or "днів" =>
                MinRestUnit.Days,
            _ => (MinRestUnit)(-1),
        };
        return unit is MinRestUnit.Hours or MinRestUnit.Days;
    }

    internal static bool TryParsePreferenceType(string? text, out PreferenceType type)
    {
        type = NormalizeText(text) switch
        {
            "day_off_on_date" or "dayoffondate" => PreferenceType.DayOffOnDate,
            "latest_start" or "lateststart" => PreferenceType.LatestStart,
            "avoid_night" or "avoidnight" => PreferenceType.AvoidNight,
            _ => (PreferenceType)(-1),
        };
        return Enum.IsDefined(type);
    }

    internal static bool TryParsePriority(string? text, PriorityLevel defaultPriority, out PriorityLevel priority)
    {
        priority = defaultPriority;
        var normalized = NormalizeText(text);
        if (normalized.Length == 0)
        {
            return true;
        }

        switch (normalized)
        {
            case "mandatory":
            case "required":
            case "обязательный":
            case "обязательно":
            case "обов'язковий":
            case "обов’язковий":
            case "обов'язково":
            case "обов’язково":
                priority = PriorityLevel.Mandatory;
                return true;
            case "high":
            case "высокий":
            case "високий":
                priority = PriorityLevel.High;
                return true;
            case "medium":
            case "normal":
            case "средний":
            case "середній":
                priority = PriorityLevel.Medium;
                return true;
            case "low":
            case "низкий":
            case "низький":
                priority = PriorityLevel.Low;
                return true;
            default:
                return false;
        }
    }

    internal static bool TryConvertHours(double hours, int maxMinutes, out int minutes)
    {
        minutes = 0;
        if (!double.IsFinite(hours) || hours <= 0)
        {
            return false;
        }

        return TryRoundAligned(hours * 60d, out minutes) && minutes > 0 && minutes <= maxMinutes;
    }

    internal static bool TryRoundAligned(double minutes, out int aligned)
    {
        aligned = 0;
        if (!double.IsFinite(minutes) || minutes < 0 || minutes > int.MaxValue / 2d)
        {
            return false;
        }

        var rounded = Math.Round(minutes);
        if (Math.Abs(minutes - rounded) > 1e-6 || ((int)rounded) % 30 != 0)
        {
            return false;
        }

        aligned = (int)rounded;
        return true;
    }

    internal static FairnessWeights MergeFairness(FairnessWeights current, AiRawRules raw)
    {
        var defaults = new FairnessWeights(10, 5, 5, 1, current.Changes);
        return new FairnessWeights(
            raw.DistributeLoad is bool load
                ? (load ? (current.Hours > 0 ? current.Hours : defaults.Hours) : 0)
                : current.Hours,
            raw.DistributeNight is bool night
                ? (night ? (current.Night > 0 ? current.Night : defaults.Night) : 0)
                : current.Night,
            raw.DistributeWeekend is bool weekend
                ? (weekend ? (current.Weekend > 0 ? current.Weekend : defaults.Weekend) : 0)
                : current.Weekend,
            raw.MinimizeHours is bool total
                ? (total ? (current.TotalHours > 0 ? current.TotalHours : defaults.TotalHours) : 0)
                : current.TotalHours,
            current.Changes
        );
    }

    internal static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(
            ' ',
            text.Trim()
                .ToLowerInvariant()
                .Replace('ё', 'е')
                .Replace('ґ', 'г')
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
    }
}
