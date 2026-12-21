using System.Globalization;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Settings;

public static class PlanningSettingsTransfer
{
    private sealed class PlanningSettingsFile
    {
        public string? Format { get; set; }
        public int? Version { get; set; }
        public string? Kind { get; set; }
        public PlanningData? Planning { get; set; }
    }

    private sealed class PlanningData
    {
        public List<EmployeeReference?>? Employees { get; set; }
        public List<WeekdayData?>? Weekdays { get; set; }
        public List<ExceptionData?>? Exceptions { get; set; }
        public List<PositionData?>? Positions { get; set; }
        public RulesData? Rules { get; set; }
        public WeightsData? Weights { get; set; }
        public FairnessData? Fairness { get; set; }
        public NightWindowData? NightWindow { get; set; }
        public int? TimeLimitSeconds { get; set; }
        public List<CycleData?>? Cycles { get; set; }
        public List<JointRuleData?>? JointRules { get; set; }
        public List<PreferenceData?>? Preferences { get; set; }
    }

    private sealed class EmployeeReference
    {
        public Guid? Id { get; set; }
        public string? LastName { get; set; }
        public string? FirstName { get; set; }
        public string? Position { get; set; }
    }

    private sealed class WeekdayData
    {
        public string? Day { get; set; }
        public bool? Working { get; set; }
        public string? Start { get; set; }
        public string? End { get; set; }
        public int? MinStaff { get; set; }
        public int? MaxStaff { get; set; }
    }

    private sealed class ExceptionData
    {
        public string? Date { get; set; }
        public bool? Working { get; set; }
        public string? Start { get; set; }
        public string? End { get; set; }
        public int? MinStaff { get; set; }
        public int? MaxStaff { get; set; }
    }

    private sealed class PositionData
    {
        public string? Position { get; set; }
        public int? Minimum { get; set; }
    }

    private sealed class RulesData
    {
        public int? MaxConsecutiveDays { get; set; }
        public string? MaxConsecutivePriority { get; set; }
        public int? MinRestMinutes { get; set; }
        public string? MinRestUnit { get; set; }
        public string? MinRestPriority { get; set; }
        public int? MinWorkMinutes { get; set; }
        public int? MaxWorkMinutes { get; set; }
        public string? HoursPriority { get; set; }
        public int? MinDailyWorkMinutes { get; set; }
        public int? MaxDailyWorkMinutes { get; set; }
        public string? DailyHoursPriority { get; set; }
        public int? MinWorkDays { get; set; }
        public int? MaxWorkDays { get; set; }
        public string? DaysPriority { get; set; }
    }

    private sealed class WeightsData
    {
        public int? High { get; set; }
        public int? Medium { get; set; }
        public int? Low { get; set; }
    }

    private sealed class FairnessData
    {
        public int? Hours { get; set; }
        public int? Night { get; set; }
        public int? Weekend { get; set; }
        public int? TotalHours { get; set; }
        public int? Changes { get; set; }
    }

    private sealed class NightWindowData
    {
        public string? Start { get; set; }
        public string? End { get; set; }
    }

    private sealed class CycleData
    {
        public int? Employee { get; set; }
        public int? WorkDays { get; set; }
        public int? OffDays { get; set; }
        public string? AnchorDate { get; set; }
    }

    private sealed class JointRuleData
    {
        public int? First { get; set; }
        public int? Second { get; set; }
        public string? Type { get; set; }
        public string? Priority { get; set; }
    }

    private sealed class PreferenceData
    {
        public int? Employee { get; set; }
        public string? Type { get; set; }
        public string? Date { get; set; }
        public string? Time { get; set; }
        public string? Priority { get; set; }
    }

    public static string Serialize(PlanningConfig config, IReadOnlyList<VersionEmployee> roster)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(roster);
        var rosterById = roster.ToDictionary(employee => employee.EmployeeId);
        var referencedEmployeeIds = new HashSet<Guid>();
        foreach (var cycle in config.Cycles)
        {
            referencedEmployeeIds.Add(cycle.EmployeeId);
        }

        foreach (var rule in config.JointRules)
        {
            referencedEmployeeIds.Add(rule.FirstEmployeeId);
            referencedEmployeeIds.Add(rule.SecondEmployeeId);
        }

        foreach (var preference in config.Preferences)
        {
            referencedEmployeeIds.Add(preference.EmployeeId);
        }

        var exportedEmployees = roster
            .Where(employee => referencedEmployeeIds.Contains(employee.EmployeeId))
            .OrderBy(employee => employee.SortOrder)
            .ThenBy(employee => employee.EmployeeId)
            .ToArray();
        if (exportedEmployees.Length != referencedEmployeeIds.Count)
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "planning employee references");
        }

        var employeeIndex = exportedEmployees
            .Select((employee, index) => (employee.EmployeeId, index))
            .ToDictionary(item => item.EmployeeId, item => item.index);
        var rules = config.Rules;
        var data = new PlanningData
        {
            Employees = exportedEmployees
                .Select(employee =>
                    (EmployeeReference?)
                        new EmployeeReference
                        {
                            Id = employee.EmployeeId,
                            LastName = employee.LastName,
                            FirstName = employee.FirstName,
                            Position = employee.Position,
                        }
                )
                .ToList(),
            Weekdays = config
                .Demand.Weekdays.OrderBy(item => MondayIndex(item.Day))
                .Select(item =>
                    (WeekdayData?)
                        new WeekdayData
                        {
                            Day = DayCode(item.Day),
                            Working = item.Demand.IsWorking,
                            Start = FormatTime(item.Demand.StartMinute),
                            End = FormatTime(item.Demand.EndMinute),
                            MinStaff = item.Demand.MinStaff,
                            MaxStaff = item.Demand.MaxStaff,
                        }
                )
                .ToList(),
            Exceptions = config
                .Demand.Exceptions.OrderBy(item => item.Date)
                .Select(item =>
                    (ExceptionData?)
                        new ExceptionData
                        {
                            Date = FormatDate(item.Date),
                            Working = item.Demand.IsWorking,
                            Start = FormatTime(item.Demand.StartMinute),
                            End = FormatTime(item.Demand.EndMinute),
                            MinStaff = item.Demand.MinStaff,
                            MaxStaff = item.Demand.MaxStaff,
                        }
                )
                .ToList(),
            Positions = config
                .Demand.Positions.OrderBy(item => item.Position, StringComparer.Ordinal)
                .Select(item => (PositionData?)new PositionData { Position = item.Position, Minimum = item.Minimum })
                .ToList(),
            Rules = new RulesData
            {
                MaxConsecutiveDays = rules.MaxConsecutiveDays,
                MaxConsecutivePriority = PriorityCode(rules.MaxConsecutivePriority),
                MinRestMinutes = rules.MinRestMinutes,
                MinRestUnit = RestUnitCode(rules.MinRestUnit),
                MinRestPriority = PriorityCode(rules.MinRestPriority),
                MinWorkMinutes = rules.MinWorkMinutes,
                MaxWorkMinutes = rules.MaxWorkMinutes,
                HoursPriority = PriorityCode(rules.HoursPriority),
                MinDailyWorkMinutes = rules.MinDailyWorkMinutes,
                MaxDailyWorkMinutes = rules.MaxDailyWorkMinutes,
                DailyHoursPriority = PriorityCode(rules.DailyHoursPriority),
                MinWorkDays = rules.MinWorkDays,
                MaxWorkDays = rules.MaxWorkDays,
                DaysPriority = PriorityCode(rules.DaysPriority),
            },
            Weights = new WeightsData
            {
                High = config.PriorityWeights.High,
                Medium = config.PriorityWeights.Medium,
                Low = config.PriorityWeights.Low,
            },
            Fairness = new FairnessData
            {
                Hours = config.FairnessWeights.Hours,
                Night = config.FairnessWeights.Night,
                Weekend = config.FairnessWeights.Weekend,
                TotalHours = config.FairnessWeights.TotalHours,
                Changes = config.FairnessWeights.Changes,
            },
            NightWindow = new NightWindowData
            {
                Start = FormatTime(config.NightWindow.StartMinute),
                End = FormatTime(config.NightWindow.EndMinute),
            },
            TimeLimitSeconds = config.TimeLimitSeconds,
            Cycles = config
                .Cycles.Select(cycle =>
                    (CycleData?)
                        new CycleData
                        {
                            Employee = employeeIndex[cycle.EmployeeId],
                            WorkDays = cycle.WorkDays,
                            OffDays = cycle.OffDays,
                            AnchorDate = FormatDate(cycle.AnchorDate),
                        }
                )
                .ToList(),
            JointRules = config
                .JointRules.Select(rule =>
                    (JointRuleData?)
                        new JointRuleData
                        {
                            First = employeeIndex[rule.FirstEmployeeId],
                            Second = employeeIndex[rule.SecondEmployeeId],
                            Type = rule.Type == JointRuleType.Together ? "together" : "apart",
                            Priority = PriorityCode(rule.Priority),
                        }
                )
                .ToList(),
            Preferences = config
                .Preferences.Select(preference =>
                    (PreferenceData?)
                        new PreferenceData
                        {
                            Employee = employeeIndex[preference.EmployeeId],
                            Type = preference.Type switch
                            {
                                PreferenceType.DayOffOnDate => "day_off_on_date",
                                PreferenceType.LatestStart => "latest_start",
                                _ => "avoid_night",
                            },
                            Date = preference.Date is DateOnly date ? FormatDate(date) : null,
                            Time = preference.StartMinute is int minute ? FormatTime(minute) : null,
                            Priority = PriorityCode(preference.Priority),
                        }
                )
                .ToList(),
        };
        var file = new PlanningSettingsFile
        {
            Format = DialogSettingsFormat.FormatName,
            Version = DialogSettingsFormat.Version,
            Kind = DialogSettingsFormat.PlanningKind,
            Planning = data,
        };
        return DialogSettingsFormat.Serialize(file);
    }

    public static PlanningConfig Deserialize(string json, int year, int month, IReadOnlyList<VersionEmployee> roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var file = DialogSettingsFormat.DeserializeEnvelope<PlanningSettingsFile>(json);
        DialogSettingsFormat.ValidateEnvelope(file.Format, file.Version, file.Kind, DialogSettingsFormat.PlanningKind);
        var data = file.Planning
            ?? throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "planning");

        var defaults = PlanningConfig.CreateDefault();
        var resolver = new EmployeeResolver(data.Employees ?? [], roster);
        var referencedIndices = new HashSet<int>();
        foreach (var item in data.Cycles ?? [])
        {
            if (item?.Employee is int index)
            {
                referencedIndices.Add(index);
            }
        }

        foreach (var item in data.JointRules ?? [])
        {
            if (item?.First is int first)
            {
                referencedIndices.Add(first);
            }

            if (item?.Second is int second)
            {
                referencedIndices.Add(second);
            }
        }

        foreach (var item in data.Preferences ?? [])
        {
            if (item?.Employee is int index)
            {
                referencedIndices.Add(index);
            }
        }

        resolver.ResolveReferenced(referencedIndices);
        resolver.ThrowIfUnresolved();
        var defaultWeekdays = defaults.Demand.Weekdays.ToDictionary(item => item.Day, item => item.Demand);
        var weekdays = new List<WeekdayDemand>(7);
        var importedWeekdays = new Dictionary<DayOfWeek, DemandDay>();
        if (data.Weekdays is not null)
        {
            foreach (var weekday in data.Weekdays)
            {
                if (
                    weekday is null
                    || !TryParseDay(weekday.Day, out var day)
                    || !importedWeekdays.TryAdd(
                        day,
                        BuildDemand(
                            weekday.Working,
                            weekday.Start,
                            weekday.End,
                            weekday.MinStaff,
                            weekday.MaxStaff,
                            defaultWeekdays[day],
                            "weekdays"
                        )
                    )
                )
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "weekdays");
                }
            }
        }

        foreach (var day in Enum.GetValues<DayOfWeek>().OrderBy(MondayIndex))
        {
            weekdays.Add(new WeekdayDemand(day, importedWeekdays.GetValueOrDefault(day, defaultWeekdays[day])));
        }

        var exceptions = new List<DemandException>();
        if (data.Exceptions is not null)
        {
            foreach (var item in data.Exceptions)
            {
                if (item is null || !TryParseDate(item.Date, out var date))
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "exceptions");
                }

                var fallback = new DemandDay(false, 9 * 60, 18 * 60, 1, 5);
                exceptions.Add(
                    new DemandException(
                        date,
                        BuildDemand(
                            item.Working,
                            item.Start,
                            item.End,
                            item.MinStaff,
                            item.MaxStaff,
                            fallback,
                            "exceptions"
                        )
                    )
                );
            }
        }

        var positions = new List<PositionRequirement>();
        if (data.Positions is not null)
        {
            foreach (var item in data.Positions)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Position))
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "positions");
                }

                positions.Add(new PositionRequirement(item.Position.Trim(), item.Minimum ?? 0));
            }
        }

        var rules = BuildRules(data.Rules, defaults.Rules);
        var weights = new PriorityWeights(
            data.Weights?.High ?? defaults.PriorityWeights.High,
            data.Weights?.Medium ?? defaults.PriorityWeights.Medium,
            data.Weights?.Low ?? defaults.PriorityWeights.Low
        );
        var fairness = new FairnessWeights(
            data.Fairness?.Hours ?? defaults.FairnessWeights.Hours,
            data.Fairness?.Night ?? defaults.FairnessWeights.Night,
            data.Fairness?.Weekend ?? defaults.FairnessWeights.Weekend,
            data.Fairness?.TotalHours ?? defaults.FairnessWeights.TotalHours,
            data.Fairness?.Changes ?? defaults.FairnessWeights.Changes
        );
        var defaultNightWindow = defaults.NightWindow ?? NightWindow.Default;
        var nightStart = defaultNightWindow.StartMinute;
        var nightEnd = defaultNightWindow.EndMinute;
        if (data.NightWindow is not null)
        {
            if (
                !TryParseTime(data.NightWindow.Start, out nightStart)
                || !TryParseTime(data.NightWindow.End, out nightEnd)
            )
            {
                throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "nightWindow");
            }
        }

        var periodStart = new DateOnly(year, month, 1);
        var cycles = new List<CycleRule>();
        if (data.Cycles is not null)
        {
            foreach (var item in data.Cycles)
            {
                if (
                    item is null
                    || item.Employee is not int employee
                    || item.WorkDays is not int workDays
                    || item.OffDays is not int offDays
                )
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "cycles");
                }

                var anchor = periodStart;
                if (!string.IsNullOrWhiteSpace(item.AnchorDate) && !TryParseDate(item.AnchorDate, out anchor))
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "cycles");
                }

                cycles.Add(new CycleRule(resolver.Resolve(employee), workDays, offDays, anchor));
            }
        }

        var jointRules = new List<JointRule>();
        if (data.JointRules is not null)
        {
            foreach (var item in data.JointRules)
            {
                if (
                    item is null
                    || item.First is not int first
                    || item.Second is not int second
                    || NormalizeCode(item.Type) is not ("together" or "apart")
                )
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "jointRules");
                }

                jointRules.Add(
                    new JointRule(
                        resolver.Resolve(first),
                        resolver.Resolve(second),
                        NormalizeCode(item.Type) == "together" ? JointRuleType.Together : JointRuleType.Apart,
                        ParsePriority(item.Priority, PriorityLevel.High)
                    )
                );
            }
        }

        var preferences = new List<EmployeePreference>();
        if (data.Preferences is not null)
        {
            foreach (var item in data.Preferences)
            {
                if (item is null || item.Employee is not int employee)
                {
                    throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "preferences");
                }

                var type = NormalizeCode(item.Type) switch
                {
                    "day_off_on_date" => PreferenceType.DayOffOnDate,
                    "latest_start" => PreferenceType.LatestStart,
                    "avoid_night" => PreferenceType.AvoidNight,
                    _ => throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "preferences"),
                };
                DateOnly? preferenceDate = null;
                int? startMinute = null;
                if (type == PreferenceType.DayOffOnDate)
                {
                    if (!TryParseDate(item.Date, out var parsedDate))
                    {
                        throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "preferences");
                    }

                    preferenceDate = parsedDate;
                }
                else if (type == PreferenceType.LatestStart)
                {
                    if (!TryParseTime(item.Time, out var parsedTime))
                    {
                        throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "preferences");
                    }

                    startMinute = parsedTime;
                }

                preferences.Add(
                    new EmployeePreference(
                        resolver.Resolve(employee),
                        type,
                        preferenceDate,
                        startMinute,
                        ParsePriority(item.Priority, PriorityLevel.Medium)
                    )
                );
            }
        }

        var nightWindow = new NightWindow(nightStart, nightEnd);
        if (!NightWindow.TryValidate(nightWindow, out var normalizedNightWindow))
        {
            throw new SettingsTransferException(
                SettingsTransferErrorCode.InvalidConfig,
                planningError: PlanningConfigErrorCode.InvalidNightWindow
            );
        }

        var config = new PlanningConfig(
            new DemandConfig(weekdays, exceptions, positions),
            rules,
            cycles,
            jointRules,
            preferences,
            weights,
            fairness,
            data.TimeLimitSeconds ?? defaults.TimeLimitSeconds
        )
        {
            NightWindow = normalizedNightWindow,
        };
        var rosterIds = roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(config, year, month, rosterIds, out var error))
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidConfig, planningError: error);
        }

        return config;
    }

    private sealed class EmployeeResolver
    {
        private readonly IReadOnlyList<EmployeeReference?> _references;
        private readonly IReadOnlyList<VersionEmployee> _roster;
        private readonly Dictionary<int, Guid> _resolved = [];
        private readonly List<string> _unresolved = [];

        public EmployeeResolver(IReadOnlyList<EmployeeReference?> references, IReadOnlyList<VersionEmployee> roster)
        {
            _references = references;
            _roster = roster;
        }

        public void ResolveReferenced(IEnumerable<int> indices)
        {
            foreach (var index in indices)
            {
                ResolveCore(index);
            }
        }

        public Guid Resolve(int index)
        {
            var resolved = ResolveCore(index);
            return resolved ?? throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "employees");
        }

        private Guid? ResolveCore(int index)
        {
            if (_resolved.TryGetValue(index, out var resolved))
            {
                return resolved;
            }

            if (index < 0 || index >= _references.Count || _references[index] is not { } reference)
            {
                throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "employees");
            }

            VersionEmployee? employee = null;
            if (reference.Id is Guid id)
            {
                employee = _roster.FirstOrDefault(candidate => candidate.EmployeeId == id);
            }

            if (employee is null)
            {
                var fullName = NormalizeName(reference.LastName, reference.FirstName);
                var nameMatches = _roster
                    .Where(candidate =>
                        string.Equals(
                            NormalizeName(candidate.LastName, candidate.FirstName),
                            fullName,
                            StringComparison.Ordinal
                        )
                    )
                    .ToArray();
                if (nameMatches.Length == 1)
                {
                    employee = nameMatches[0];
                }
                else if (nameMatches.Length > 1)
                {
                    var position = NormalizeText(reference.Position);
                    var positionMatches = nameMatches
                        .Where(candidate =>
                            string.Equals(NormalizeText(candidate.Position), position, StringComparison.Ordinal)
                        )
                        .ToArray();
                    employee = positionMatches.Length == 1 ? positionMatches[0] : null;
                }
            }

            if (employee is null)
            {
                var description = string.Join(
                    " ",
                    new[] { reference.LastName, reference.FirstName }.Where(part => !string.IsNullOrWhiteSpace(part))
                );
                if (!string.IsNullOrWhiteSpace(reference.Position))
                {
                    description = string.IsNullOrWhiteSpace(description)
                        ? reference.Position.Trim()
                        : $"{description} ({reference.Position.Trim()})";
                }

                if (string.IsNullOrWhiteSpace(description))
                {
                    description = (index + 1).ToString(CultureInfo.InvariantCulture);
                }

                if (!_unresolved.Contains(description, StringComparer.Ordinal))
                {
                    _unresolved.Add(description);
                }

                return null;
            }

            _resolved[index] = employee.EmployeeId;
            return employee.EmployeeId;
        }

        public void ThrowIfUnresolved()
        {
            if (_unresolved.Count > 0)
            {
                throw new SettingsTransferException(
                    SettingsTransferErrorCode.UnresolvedEmployees,
                    items: _unresolved.ToArray()
                );
            }
        }
    }

    private static DemandDay BuildDemand(
        bool? working,
        string? start,
        string? end,
        int? minStaff,
        int? maxStaff,
        DemandDay fallback,
        string field
    )
    {
        var startMinute = fallback.StartMinute;
        var endMinute = fallback.EndMinute;
        if (!string.IsNullOrWhiteSpace(start) && !TryParseTime(start, out startMinute))
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, field);
        }

        if (!string.IsNullOrWhiteSpace(end) && !TryParseTime(end, out endMinute))
        {
            throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, field);
        }

        var isWorking = working ?? fallback.IsWorking;
        return new DemandDay(
            isWorking,
            startMinute,
            endMinute,
            minStaff ?? fallback.MinStaff,
            maxStaff ?? fallback.MaxStaff
        );
    }

    private static NumericRules BuildRules(RulesData? data, NumericRules defaults)
    {
        return new NumericRules(
            data?.MaxConsecutiveDays ?? defaults.MaxConsecutiveDays,
            ParsePriority(data?.MaxConsecutivePriority, defaults.MaxConsecutivePriority),
            data?.MinRestMinutes ?? defaults.MinRestMinutes,
            ParseRestUnit(data?.MinRestUnit, defaults.MinRestUnit),
            ParsePriority(data?.MinRestPriority, defaults.MinRestPriority),
            data?.MinWorkMinutes ?? defaults.MinWorkMinutes,
            data?.MaxWorkMinutes ?? defaults.MaxWorkMinutes,
            ParsePriority(data?.HoursPriority, defaults.HoursPriority),
            data?.MinWorkDays ?? defaults.MinWorkDays,
            data?.MaxWorkDays ?? defaults.MaxWorkDays,
            ParsePriority(data?.DaysPriority, defaults.DaysPriority),
            data?.MinDailyWorkMinutes ?? defaults.MinDailyWorkMinutes,
            data?.MaxDailyWorkMinutes ?? defaults.MaxDailyWorkMinutes,
            ParsePriority(data?.DailyHoursPriority, defaults.DailyHoursPriority)
        );
    }

    private static PriorityLevel ParsePriority(string? value, PriorityLevel fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return NormalizeCode(value) switch
        {
            "mandatory" => PriorityLevel.Mandatory,
            "high" => PriorityLevel.High,
            "medium" => PriorityLevel.Medium,
            "low" => PriorityLevel.Low,
            _ => throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "priority"),
        };
    }

    private static MinRestUnit ParseRestUnit(string? value, MinRestUnit fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return NormalizeCode(value) switch
        {
            "hours" => MinRestUnit.Hours,
            "days" => MinRestUnit.Days,
            _ => throw new SettingsTransferException(SettingsTransferErrorCode.InvalidData, "minRestUnit"),
        };
    }

    private static bool TryParseDay(string? value, out DayOfWeek day)
    {
        day = default;
        switch (NormalizeCode(value))
        {
            case "mon":
                day = DayOfWeek.Monday;
                return true;
            case "tue":
                day = DayOfWeek.Tuesday;
                return true;
            case "wed":
                day = DayOfWeek.Wednesday;
                return true;
            case "thu":
                day = DayOfWeek.Thursday;
                return true;
            case "fri":
                day = DayOfWeek.Friday;
                return true;
            case "sat":
                day = DayOfWeek.Saturday;
                return true;
            case "sun":
                day = DayOfWeek.Sunday;
                return true;
            default:
                return false;
        }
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

    private static bool TryParseTime(string? value, out int minute)
    {
        minute = 0;
        var parts = value?.Trim().Split(':');
        if (
            parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutePart)
            || minutePart is < 0 or >= 60
            || hour is < 0 or > 24
            || (hour == 24 && minutePart != 0)
        )
        {
            return false;
        }

        var total = hour * 60 + minutePart;
        if (total % 30 != 0)
        {
            return false;
        }

        minute = total;
        return true;
    }

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatTime(int minute)
    {
        return $"{minute / 60:00}:{minute % 60:00}";
    }

    private static string DayCode(DayOfWeek day)
    {
        return day switch
        {
            DayOfWeek.Monday => "mon",
            DayOfWeek.Tuesday => "tue",
            DayOfWeek.Wednesday => "wed",
            DayOfWeek.Thursday => "thu",
            DayOfWeek.Friday => "fri",
            DayOfWeek.Saturday => "sat",
            _ => "sun",
        };
    }

    private static string PriorityCode(PriorityLevel priority)
    {
        return priority switch
        {
            PriorityLevel.Mandatory => "mandatory",
            PriorityLevel.High => "high",
            PriorityLevel.Medium => "medium",
            _ => "low",
        };
    }

    private static string RestUnitCode(MinRestUnit unit) => unit == MinRestUnit.Days ? "days" : "hours";

    private static string NormalizeCode(string? value) => value?.Trim().ToLowerInvariant() ?? string.Empty;

    private static string NormalizeName(string? lastName, string? firstName)
    {
        return $"{lastName} {firstName}".Trim().ToLowerInvariant().Replace('ё', 'е');
    }

    private static string NormalizeText(string? value) =>
        value?.Trim().ToLowerInvariant().Replace('ё', 'е') ?? string.Empty;

    private static int MondayIndex(DayOfWeek day) => day == DayOfWeek.Sunday ? 6 : (int)day - 1;
}
