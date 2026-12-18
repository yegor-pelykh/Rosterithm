using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record EndTimeOption(int Minute, string DisplayText);

public sealed record PriorityOption(PriorityLevel Value, string DisplayName);

public sealed record RestUnitOption(MinRestUnit Value, string DisplayName);

public sealed record JointTypeOption(JointRuleType Value, string DisplayName);

public sealed record PreferenceTypeOption(PreferenceType Value, string DisplayName);

public sealed record EmployeeOption(Guid Id, string DisplayName);

public sealed partial class WeekdayDemandRowViewModel : ObservableObject
{
    public WeekdayDemandRowViewModel(
        string dayName,
        DayOfWeek day,
        DemandDay demand,
        IReadOnlyList<StartTimeOption> startOptions,
        IReadOnlyList<EndTimeOption> endOptions
    )
    {
        DayName = dayName;
        Day = day;
        _isWorking = demand.IsWorking;
        _minStaffText = demand.MinStaff.ToString(CultureInfo.InvariantCulture);
        _maxStaffText = demand.MaxStaff.ToString(CultureInfo.InvariantCulture);
        _selectedStart = startOptions.FirstOrDefault(option => option.Minute == demand.StartMinute) ?? startOptions[0];
        _selectedEnd = endOptions.FirstOrDefault(option => option.Minute == demand.EndMinute) ?? endOptions[^1];
    }

    public string DayName { get; }

    public DayOfWeek Day { get; }

    [ObservableProperty]
    private bool _isWorking;

    [ObservableProperty]
    private StartTimeOption _selectedStart = null!;

    [ObservableProperty]
    private EndTimeOption _selectedEnd = null!;

    [ObservableProperty]
    private string _minStaffText = "1";

    [ObservableProperty]
    private string _maxStaffText = "5";
}

public sealed partial class DemandExceptionRowViewModel : ObservableObject
{
    public DemandExceptionRowViewModel(
        DateTime date,
        DemandDay demand,
        IReadOnlyList<StartTimeOption> startOptions,
        IReadOnlyList<EndTimeOption> endOptions
    )
    {
        _date = date;
        _isWorking = demand.IsWorking;
        _minStaffText = demand.MinStaff.ToString(CultureInfo.InvariantCulture);
        _maxStaffText = demand.MaxStaff.ToString(CultureInfo.InvariantCulture);
        _selectedStart = startOptions.FirstOrDefault(option => option.Minute == demand.StartMinute) ?? startOptions[0];
        _selectedEnd = endOptions.FirstOrDefault(option => option.Minute == demand.EndMinute) ?? endOptions[^1];
    }

    [ObservableProperty]
    private DateTime? _date;

    [ObservableProperty]
    private bool _isWorking;

    [ObservableProperty]
    private StartTimeOption _selectedStart = null!;

    [ObservableProperty]
    private EndTimeOption _selectedEnd = null!;

    [ObservableProperty]
    private string _minStaffText = "1";

    [ObservableProperty]
    private string _maxStaffText = "5";
}

public sealed partial class PositionRequirementRowViewModel : ObservableObject
{
    public PositionRequirementRowViewModel(string position, string minimumText)
    {
        Position = position;
        _minimumText = minimumText;
    }

    public string Position { get; }

    [ObservableProperty]
    private string _minimumText = "0";
}

public sealed partial class CycleRowViewModel : ObservableObject
{
    [ObservableProperty]
    private EmployeeOption? _employee;

    [ObservableProperty]
    private int _workDays = 2;

    [ObservableProperty]
    private int _offDays = 2;

    [ObservableProperty]
    private DateTime? _anchorDate;
}

public sealed partial class JointRuleRowViewModel : ObservableObject
{
    [ObservableProperty]
    private EmployeeOption? _firstEmployee;

    [ObservableProperty]
    private EmployeeOption? _secondEmployee;

    [ObservableProperty]
    private JointTypeOption _selectedType = null!;

    [ObservableProperty]
    private PriorityOption _selectedPriority = null!;
}

public sealed partial class PreferenceRowViewModel : ObservableObject
{
    [ObservableProperty]
    private EmployeeOption? _employee;

    [ObservableProperty]
    private PreferenceTypeOption _selectedType = null!;

    [ObservableProperty]
    private DateTime? _date;

    [ObservableProperty]
    private StartTimeOption? _startTime;

    [ObservableProperty]
    private PriorityOption _selectedPriority = null!;
}

public sealed partial class PlanningSettingsViewModel : ObservableObject
{
    private readonly IReadOnlyList<VersionEmployee> _roster;
    private readonly LocalizationService _localization;
    private readonly DateTime _periodStart;
    private readonly DateTime _periodEnd;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    public PlanningSettingsViewModel(
        int year,
        int month,
        PlanningConfig config,
        IReadOnlyList<VersionEmployee> roster,
        LocalizationService localization
    )
    {
        _roster = roster;
        _localization = localization;
        _periodStart = new DateTime(year, month, 1);
        _periodEnd = _periodStart.AddMonths(1).AddDays(-1);

        StartOptions = Enumerable
            .Range(0, 48)
            .Select(index => index * 30)
            .Select(minute => new StartTimeOption(minute, ScheduleFormatting.FormatTime(minute)))
            .ToArray();
        EndOptions = Enumerable
            .Range(1, 48)
            .Select(index => index * 30)
            .Select(minute => new EndTimeOption(
                minute,
                minute == 1440 ? "24:00" : ScheduleFormatting.FormatTime(minute)
            ))
            .ToArray();
        PriorityOptions =
        [
            new PriorityOption(PriorityLevel.Mandatory, localization["PlanningPriorityMandatory"]),
            new PriorityOption(PriorityLevel.High, localization["PlanningPriorityHigh"]),
            new PriorityOption(PriorityLevel.Medium, localization["PlanningPriorityMedium"]),
            new PriorityOption(PriorityLevel.Low, localization["PlanningPriorityLow"]),
        ];
        SoftPriorityOptions = PriorityOptions.Where(option => option.Value != PriorityLevel.Mandatory).ToArray();
        RestUnitOptions =
        [
            new RestUnitOption(MinRestUnit.Hours, localization["PlanningRestUnitHours"]),
            new RestUnitOption(MinRestUnit.Days, localization["PlanningRestUnitDays"]),
        ];
        JointTypes =
        [
            new JointTypeOption(JointRuleType.Together, localization["PlanningJointTogether"]),
            new JointTypeOption(JointRuleType.Apart, localization["PlanningJointApart"]),
        ];
        PreferenceTypes =
        [
            new PreferenceTypeOption(PreferenceType.DayOffOnDate, localization["PlanningPrefDayOff"]),
            new PreferenceTypeOption(PreferenceType.LatestStart, localization["PlanningPrefLatestStart"]),
            new PreferenceTypeOption(PreferenceType.AvoidNight, localization["PlanningPrefAvoidNight"]),
        ];
        Employees = roster
            .OrderBy(employee => employee.SortOrder)
            .Select(employee => new EmployeeOption(employee.EmployeeId, employee.DisplayName))
            .ToArray();

        foreach (var weekday in config.Demand.Weekdays)
        {
            WeekdayRows.Add(
                new WeekdayDemandRowViewModel(
                    localization.Culture.DateTimeFormat.GetDayName(weekday.Day),
                    weekday.Day,
                    weekday.Demand,
                    StartOptions,
                    EndOptions
                )
            );
        }

        foreach (var exception in config.Demand.Exceptions)
        {
            Exceptions.Add(
                new DemandExceptionRowViewModel(
                    exception.Date.ToDateTime(TimeOnly.MinValue),
                    exception.Demand,
                    StartOptions,
                    EndOptions
                )
            );
        }

        var positions = roster.Select(employee => employee.Position).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var position in positions)
        {
            var existing = config.Demand.Positions.FirstOrDefault(item => item.Position == position);
            PositionRows.Add(
                new PositionRequirementRowViewModel(
                    position,
                    (existing?.Minimum ?? 0).ToString(CultureInfo.InvariantCulture)
                )
            );
        }

        var rules = config.Rules;
        MaxConsecutiveText = rules.MaxConsecutiveDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SelectedMaxConsecutivePriority = PriorityOptions.FirstOrDefault(option =>
            option.Value == rules.MaxConsecutivePriority
        ) ?? PriorityOptions[0];
        MinRestValueText =
            rules.MinRestMinutes > 0
                ? (
                    rules.MinRestUnit == MinRestUnit.Days
                        ? (rules.MinRestMinutes / 1440.0).ToString("0.##", localization.Culture)
                        : (rules.MinRestMinutes / 60.0).ToString("0.##", localization.Culture)
                )
                : string.Empty;
        SelectedRestUnit = RestUnitOptions.FirstOrDefault(option => option.Value == rules.MinRestUnit)
            ?? RestUnitOptions[0];
        SelectedMinRestPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.MinRestPriority)
            ?? PriorityOptions[0];
        MinHoursText = rules.MinWorkMinutes is int minMinutes
            ? (minMinutes / 60.0).ToString("0.##", localization.Culture)
            : string.Empty;
        MaxHoursText = rules.MaxWorkMinutes is int maxMinutes
            ? (maxMinutes / 60.0).ToString("0.##", localization.Culture)
            : string.Empty;
        SelectedHoursPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.HoursPriority)
            ?? PriorityOptions[0];
        MinDaysText = rules.MinWorkDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MaxDaysText = rules.MaxWorkDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SelectedDaysPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.DaysPriority)
            ?? PriorityOptions[0];

        foreach (var cycle in config.Cycles)
        {
            Cycles.Add(
                new CycleRowViewModel
                {
                    Employee = Employees.FirstOrDefault(employee => employee.Id == cycle.EmployeeId),
                    WorkDays = cycle.WorkDays,
                    OffDays = cycle.OffDays,
                    AnchorDate = cycle.AnchorDate.ToDateTime(TimeOnly.MinValue),
                }
            );
        }

        foreach (var rule in config.JointRules)
        {
            JointRules.Add(
                new JointRuleRowViewModel
                {
                    FirstEmployee = Employees.FirstOrDefault(employee => employee.Id == rule.FirstEmployeeId),
                    SecondEmployee = Employees.FirstOrDefault(employee => employee.Id == rule.SecondEmployeeId),
                    SelectedType = JointTypes.FirstOrDefault(item => item.Value == rule.Type) ?? JointTypes[0],
                    SelectedPriority = PriorityOptions.FirstOrDefault(item => item.Value == rule.Priority)
                        ?? PriorityOptions[0],
                }
            );
        }

        foreach (var preference in config.Preferences)
        {
            Preferences.Add(
                new PreferenceRowViewModel
                {
                    Employee = Employees.FirstOrDefault(employee => employee.Id == preference.EmployeeId),
                    SelectedType = PreferenceTypes.FirstOrDefault(item => item.Value == preference.Type)
                        ?? PreferenceTypes[0],
                    Date = preference.Date?.ToDateTime(TimeOnly.MinValue),
                    StartTime = preference.StartMinute is int minute
                        ? StartOptions.FirstOrDefault(item => item.Minute == minute)
                        : StartOptions.FirstOrDefault(item => item.Minute == 12 * 60),
                    SelectedPriority = SoftPriorityOptions.FirstOrDefault(item => item.Value == preference.Priority)
                        ?? SoftPriorityOptions[1],
                }
            );
        }

        PriorityHighText = config.PriorityWeights.High.ToString(CultureInfo.InvariantCulture);
        PriorityMediumText = config.PriorityWeights.Medium.ToString(CultureInfo.InvariantCulture);
        PriorityLowText = config.PriorityWeights.Low.ToString(CultureInfo.InvariantCulture);
        FairHoursText = config.FairnessWeights.Hours.ToString(CultureInfo.InvariantCulture);
        FairNightText = config.FairnessWeights.Night.ToString(CultureInfo.InvariantCulture);
        FairWeekendText = config.FairnessWeights.Weekend.ToString(CultureInfo.InvariantCulture);
        FairTotalHoursText = config.FairnessWeights.TotalHours.ToString(CultureInfo.InvariantCulture);
        FairChangesText = config.FairnessWeights.Changes.ToString(CultureInfo.InvariantCulture);
        TimeLimitText = config.TimeLimitSeconds.ToString(CultureInfo.InvariantCulture);
    }

    public event EventHandler? CloseRequested;

    public IReadOnlyList<StartTimeOption> StartOptions { get; }
    public IReadOnlyList<EndTimeOption> EndOptions { get; }
    public IReadOnlyList<PriorityOption> PriorityOptions { get; }
    public IReadOnlyList<PriorityOption> SoftPriorityOptions { get; }
    public IReadOnlyList<RestUnitOption> RestUnitOptions { get; }
    public IReadOnlyList<JointTypeOption> JointTypes { get; }
    public IReadOnlyList<PreferenceTypeOption> PreferenceTypes { get; }
    public IReadOnlyList<EmployeeOption> Employees { get; }

    public ObservableCollection<WeekdayDemandRowViewModel> WeekdayRows { get; } = [];
    public ObservableCollection<DemandExceptionRowViewModel> Exceptions { get; } = [];
    public ObservableCollection<PositionRequirementRowViewModel> PositionRows { get; } = [];
    public ObservableCollection<CycleRowViewModel> Cycles { get; } = [];
    public ObservableCollection<JointRuleRowViewModel> JointRules { get; } = [];
    public ObservableCollection<PreferenceRowViewModel> Preferences { get; } = [];

    [ObservableProperty]
    private DemandExceptionRowViewModel? _selectedException;

    [ObservableProperty]
    private CycleRowViewModel? _selectedCycle;

    [ObservableProperty]
    private JointRuleRowViewModel? _selectedJointRule;

    [ObservableProperty]
    private PreferenceRowViewModel? _selectedPreference;

    [ObservableProperty]
    private string _maxConsecutiveText = string.Empty;

    [ObservableProperty]
    private PriorityOption _selectedMaxConsecutivePriority = null!;

    [ObservableProperty]
    private string _minRestValueText = string.Empty;

    [ObservableProperty]
    private RestUnitOption _selectedRestUnit = null!;

    [ObservableProperty]
    private PriorityOption _selectedMinRestPriority = null!;

    [ObservableProperty]
    private string _minHoursText = string.Empty;

    [ObservableProperty]
    private string _maxHoursText = string.Empty;

    [ObservableProperty]
    private PriorityOption _selectedHoursPriority = null!;

    [ObservableProperty]
    private string _minDaysText = string.Empty;

    [ObservableProperty]
    private string _maxDaysText = string.Empty;

    [ObservableProperty]
    private PriorityOption _selectedDaysPriority = null!;

    [ObservableProperty]
    private string _priorityHighText = "100";

    [ObservableProperty]
    private string _priorityMediumText = "10";

    [ObservableProperty]
    private string _priorityLowText = "1";

    [ObservableProperty]
    private string _fairHoursText = "10";

    [ObservableProperty]
    private string _fairNightText = "5";

    [ObservableProperty]
    private string _fairWeekendText = "5";

    [ObservableProperty]
    private string _fairTotalHoursText = "1";

    [ObservableProperty]
    private string _fairChangesText = "1";

    [ObservableProperty]
    private string _timeLimitText = "30";

    public PlanningConfig? Result { get; private set; }

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    partial void OnValidationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasValidationMessage));
    }

    [RelayCommand]
    private void AddException()
    {
        var usedDates = Exceptions
            .Where(row => row.Date is not null)
            .Select(row => DateOnly.FromDateTime(row.Date!.Value))
            .ToHashSet();
        var date = DateOnly.FromDateTime(_periodStart);
        while (usedDates.Contains(date) && date < DateOnly.FromDateTime(_periodEnd))
        {
            date = date.AddDays(1);
        }

        Exceptions.Add(
            new DemandExceptionRowViewModel(
                date.ToDateTime(TimeOnly.MinValue),
                new DemandDay(true, 9 * 60, 18 * 60, 1, 5),
                StartOptions,
                EndOptions
            )
        );
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private void RemoveException()
    {
        if (SelectedException is not null)
            Exceptions.Remove(SelectedException);
    }

    [RelayCommand]
    private void AddCycle()
    {
        Cycles.Add(new CycleRowViewModel { Employee = Employees.FirstOrDefault(), AnchorDate = _periodStart });
    }

    [RelayCommand]
    private void RemoveCycle()
    {
        if (SelectedCycle is not null)
            Cycles.Remove(SelectedCycle);
    }

    [RelayCommand]
    private void AddJointRule()
    {
        JointRules.Add(
            new JointRuleRowViewModel
            {
                FirstEmployee = Employees.FirstOrDefault(),
                SecondEmployee = Employees.Skip(1).FirstOrDefault() ?? Employees.FirstOrDefault(),
                SelectedType = JointTypes[0],
                SelectedPriority = PriorityOptions[1],
            }
        );
    }

    [RelayCommand]
    private void RemoveJointRule()
    {
        if (SelectedJointRule is not null)
            JointRules.Remove(SelectedJointRule);
    }

    [RelayCommand]
    private void AddPreference()
    {
        Preferences.Add(
            new PreferenceRowViewModel
            {
                Employee = Employees.FirstOrDefault(),
                SelectedType = PreferenceTypes[0],
                Date = _periodStart,
                StartTime = StartOptions.FirstOrDefault(item => item.Minute == 12 * 60),
                SelectedPriority = SoftPriorityOptions[1],
            }
        );
    }

    [RelayCommand]
    private void RemovePreference()
    {
        if (SelectedPreference is not null)
            Preferences.Remove(SelectedPreference);
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            var config = BuildConfig();
            var rosterIds = _roster.Select(employee => employee.EmployeeId).ToHashSet();
            if (!PlanningConfigValidator.TryValidate(config, rosterIds, out var error))
            {
                ValidationMessage = ErrorText(error);
                return;
            }

            Result = config;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (FormatException)
        {
            ValidationMessage = _localization["PlanningErrorInvalidNumber"];
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private PlanningConfig BuildConfig()
    {
        var weekdays = WeekdayRows
            .Select(row => new WeekdayDemand(
                row.Day,
                BuildDemand(row.IsWorking, row.SelectedStart, row.SelectedEnd, row.MinStaffText, row.MaxStaffText)
            ))
            .ToArray();
        var exceptions = new List<DemandException>();
        foreach (var row in Exceptions)
        {
            if (row.Date is not DateTime date)
            {
                throw new FormatException();
            }

            exceptions.Add(
                new DemandException(
                    DateOnly.FromDateTime(date),
                    BuildDemand(row.IsWorking, row.SelectedStart, row.SelectedEnd, row.MinStaffText, row.MaxStaffText)
                )
            );
        }

        var positions = PositionRows
            .Select(row => new PositionRequirement(row.Position, ParseInt(row.MinimumText)))
            .Where(item => item.Minimum > 0)
            .ToArray();

        var rules = new NumericRules(
            ParseOptionalInt(MaxConsecutiveText),
            SelectedMaxConsecutivePriority.Value,
            ParseRestMinutes(),
            SelectedRestUnit.Value,
            SelectedMinRestPriority.Value,
            ParseOptionalHoursMinutes(MinHoursText),
            ParseOptionalHoursMinutes(MaxHoursText),
            SelectedHoursPriority.Value,
            ParseOptionalInt(MinDaysText),
            ParseOptionalInt(MaxDaysText),
            SelectedDaysPriority.Value
        );

        var cycles = new List<CycleRule>();
        foreach (var row in Cycles)
        {
            if (row.Employee is null || row.AnchorDate is not DateTime anchor)
            {
                throw new FormatException();
            }

            cycles.Add(new CycleRule(row.Employee.Id, row.WorkDays, row.OffDays, DateOnly.FromDateTime(anchor)));
        }

        var jointRules = new List<JointRule>();
        foreach (var row in JointRules)
        {
            if (row.FirstEmployee is null || row.SecondEmployee is null)
            {
                throw new FormatException();
            }

            jointRules.Add(
                new JointRule(
                    row.FirstEmployee.Id,
                    row.SecondEmployee.Id,
                    row.SelectedType.Value,
                    row.SelectedPriority.Value
                )
            );
        }

        var preferences = new List<EmployeePreference>();
        foreach (var row in Preferences)
        {
            if (row.Employee is null)
            {
                throw new FormatException();
            }

            DateOnly? date =
                row.SelectedType.Value == PreferenceType.DayOffOnDate && row.Date is DateTime d
                    ? DateOnly.FromDateTime(d)
                    : null;
            int? startMinute = row.SelectedType.Value == PreferenceType.LatestStart ? row.StartTime?.Minute : null;
            preferences.Add(
                new EmployeePreference(
                    row.Employee.Id,
                    row.SelectedType.Value,
                    date,
                    startMinute,
                    row.SelectedPriority.Value
                )
            );
        }

        return new PlanningConfig(
            new DemandConfig(weekdays, exceptions, positions),
            rules,
            cycles,
            jointRules,
            preferences,
            new PriorityWeights(ParseInt(PriorityHighText), ParseInt(PriorityMediumText), ParseInt(PriorityLowText)),
            new FairnessWeights(
                ParseInt(FairHoursText),
                ParseInt(FairNightText),
                ParseInt(FairWeekendText),
                ParseInt(FairTotalHoursText),
                ParseInt(FairChangesText)
            ),
            ParseInt(TimeLimitText)
        );
    }

    private DemandDay BuildDemand(
        bool isWorking,
        StartTimeOption start,
        EndTimeOption end,
        string minStaff,
        string maxStaff
    )
    {
        return new DemandDay(isWorking, start.Minute, end.Minute, ParseInt(minStaff), ParseInt(maxStaff));
    }

    private int ParseRestMinutes()
    {
        if (string.IsNullOrWhiteSpace(MinRestValueText))
        {
            return 0;
        }

        var value = ParseDouble(MinRestValueText);
        if (value < 0)
        {
            throw new FormatException();
        }

        var minutes = SelectedRestUnit.Value == MinRestUnit.Days ? value * 1440 : value * 60;
        return (int)Math.Round(minutes);
    }

    private int? ParseOptionalHoursMinutes(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = ParseDouble(text);
        if (value <= 0)
        {
            return null;
        }

        return (int)Math.Round(value * 60);
    }

    private static int? ParseOptionalInt(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ParseInt(text);
    }

    private static int ParseInt(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException();
        }

        return value;
    }

    private static double ParseDouble(string text)
    {
        var trimmed = text.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var invariant))
        {
            return invariant;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out var current))
        {
            return current;
        }

        throw new FormatException();
    }

    private string ErrorText(PlanningConfigErrorCode error)
    {
        var key = error switch
        {
            PlanningConfigErrorCode.DemandNotConfigured => "PlanningErrorDemandNotConfigured",
            PlanningConfigErrorCode.InvalidDemandDay => "PlanningErrorInvalidDemand",
            PlanningConfigErrorCode.InvalidPositionRequirement => "PlanningErrorInvalidPosition",
            PlanningConfigErrorCode.InvalidPriorityWeights => "PlanningErrorInvalidPriorityWeights",
            PlanningConfigErrorCode.InvalidFairnessWeights => "PlanningErrorInvalidFairnessWeights",
            PlanningConfigErrorCode.InvalidTimeLimit => "PlanningErrorInvalidTimeLimit",
            PlanningConfigErrorCode.InvalidNumericRules => "PlanningErrorInvalidRules",
            PlanningConfigErrorCode.InvalidCycle => "PlanningErrorInvalidCycle",
            PlanningConfigErrorCode.InvalidJointRule => "PlanningErrorInvalidJoint",
            PlanningConfigErrorCode.InvalidPreference => "PlanningErrorInvalidPreference",
            _ => "ErrorInvalidPlanningConfig",
        };
        return _localization[key];
    }
}
