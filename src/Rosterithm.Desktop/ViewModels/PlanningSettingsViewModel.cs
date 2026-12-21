using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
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

    public bool IsDateEnabled => SelectedType?.Value == PreferenceType.DayOffOnDate;

    public bool IsTimeEnabled => SelectedType?.Value == PreferenceType.LatestStart;

    partial void OnSelectedTypeChanged(PreferenceTypeOption value)
    {
        OnPropertyChanged(nameof(IsDateEnabled));
        OnPropertyChanged(nameof(IsTimeEnabled));
    }
}

public sealed partial class PlanningSettingsViewModel : ObservableObject
{
    private sealed class PlanningInputException(string message) : Exception(message);

    private readonly IReadOnlyList<VersionEmployee> _roster;
    private readonly LocalizationService _localization;
    private readonly IFileDialogService _fileDialogs;
    private readonly IUserDialogService _dialogs;
    private readonly DateTime _periodStart;
    private readonly DateTime _periodEnd;
    private readonly PlanningConfig _originalConfig;
    private readonly int _year;
    private readonly int _month;
    private bool _isTransferBusy;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    private string _transferMessage = string.Empty;

    public PlanningSettingsViewModel(
        PlanningSettingsContext context,
        LocalizationService localization,
        IFileDialogService fileDialogs,
        IUserDialogService dialogs
    )
    {
        _roster = context.Roster;
        _localization = localization;
        _fileDialogs = fileDialogs;
        _dialogs = dialogs;
        _originalConfig = context.Config;
        _year = context.Year;
        _month = context.Month;
        _periodStart = new DateTime(context.Year, context.Month, 1);
        _periodEnd = _periodStart.AddMonths(1).AddDays(-1);
        PeriodTitle = ScheduleFormatting.FormatPeriodTitle(context.Year, context.Month, localization.Culture);
        VersionSummaryText = localization.Format(
            "VersionItemFormat",
            context.Version.Number,
            PeriodItemViewModel.VersionStatusText(context.Version, localization)
        );
        ChangeNoticeText = BuildChangeNotice(context.Version);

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
        Employees = context
            .Roster.OrderBy(employee => employee.SortOrder)
            .Select(employee => new EmployeeOption(employee.EmployeeId, employee.DisplayName))
            .ToArray();

        ApplyConfig(context.Config);
    }

    private void ApplyConfig(PlanningConfig config)
    {
        WeekdayRows.Clear();
        Exceptions.Clear();
        PositionRows.Clear();
        Cycles.Clear();
        JointRules.Clear();
        Preferences.Clear();
        SelectedException = null;
        SelectedCycle = null;
        SelectedJointRule = null;
        SelectedPreference = null;

        foreach (
            var weekday in config.Demand.Weekdays.OrderBy(item => item.Day == DayOfWeek.Sunday ? 6 : (int)item.Day - 1)
        )
        {
            WeekdayRows.Add(
                new WeekdayDemandRowViewModel(
                    _localization.Culture.DateTimeFormat.GetDayName(weekday.Day),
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

        var positions = _roster.Select(employee => employee.Position).Distinct(StringComparer.Ordinal).ToList();
        foreach (var requirement in config.Demand.Positions)
        {
            if (!positions.Contains(requirement.Position, StringComparer.Ordinal))
            {
                positions.Add(requirement.Position);
            }
        }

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
                        ? (rules.MinRestMinutes / 1440.0).ToString("0.##", _localization.Culture)
                        : (rules.MinRestMinutes / 60.0).ToString("0.##", _localization.Culture)
                )
                : string.Empty;
        SelectedRestUnit = RestUnitOptions.FirstOrDefault(option => option.Value == rules.MinRestUnit)
            ?? RestUnitOptions[0];
        SelectedMinRestPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.MinRestPriority)
            ?? PriorityOptions[0];
        MinHoursText = rules.MinWorkMinutes is int minMinutes
            ? (minMinutes / 60.0).ToString("0.##", _localization.Culture)
            : string.Empty;
        MaxHoursText = rules.MaxWorkMinutes is int maxMinutes
            ? (maxMinutes / 60.0).ToString("0.##", _localization.Culture)
            : string.Empty;
        SelectedHoursPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.HoursPriority)
            ?? PriorityOptions[0];
        MinDailyHoursText = rules.MinDailyWorkMinutes is int minDailyMinutes
            ? (minDailyMinutes / 60.0).ToString("0.##", _localization.Culture)
            : string.Empty;
        MaxDailyHoursText = rules.MaxDailyWorkMinutes is int maxDailyMinutes
            ? (maxDailyMinutes / 60.0).ToString("0.##", _localization.Culture)
            : string.Empty;
        SelectedDailyHoursPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.DailyHoursPriority)
            ?? PriorityOptions[0];
        MinDaysText = rules.MinWorkDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MaxDaysText = rules.MaxWorkDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SelectedDaysPriority = PriorityOptions.FirstOrDefault(option => option.Value == rules.DaysPriority)
            ?? PriorityOptions[0];

        foreach (var cycle in config.Cycles)
        {
            var employee = Employees.FirstOrDefault(employee => employee.Id == cycle.EmployeeId);
            if (employee is null)
            {
                continue;
            }

            Cycles.Add(
                new CycleRowViewModel
                {
                    Employee = employee,
                    WorkDays = cycle.WorkDays,
                    OffDays = cycle.OffDays,
                    AnchorDate = cycle.AnchorDate.ToDateTime(TimeOnly.MinValue),
                }
            );
        }

        foreach (var rule in config.JointRules)
        {
            var firstEmployee = Employees.FirstOrDefault(employee => employee.Id == rule.FirstEmployeeId);
            var secondEmployee = Employees.FirstOrDefault(employee => employee.Id == rule.SecondEmployeeId);
            if (firstEmployee is null || secondEmployee is null)
            {
                continue;
            }

            JointRules.Add(
                new JointRuleRowViewModel
                {
                    FirstEmployee = firstEmployee,
                    SecondEmployee = secondEmployee,
                    SelectedType = JointTypes.FirstOrDefault(item => item.Value == rule.Type) ?? JointTypes[0],
                    SelectedPriority = PriorityOptions.FirstOrDefault(item => item.Value == rule.Priority)
                        ?? PriorityOptions[0],
                }
            );
        }

        foreach (var preference in config.Preferences)
        {
            var employee = Employees.FirstOrDefault(employee => employee.Id == preference.EmployeeId);
            if (employee is null)
            {
                continue;
            }

            Preferences.Add(
                new PreferenceRowViewModel
                {
                    Employee = employee,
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
        var nightWindow = config.NightWindow ?? NightWindow.Default;
        SelectedNightStart = StartOptions.FirstOrDefault(option => option.Minute == nightWindow.StartMinute)
            ?? StartOptions.FirstOrDefault(option => option.Minute == NightWindow.Default.StartMinute)
            ?? StartOptions[0];
        SelectedNightEnd = StartOptions.FirstOrDefault(option => option.Minute == nightWindow.EndMinute)
            ?? StartOptions.FirstOrDefault(option => option.Minute == NightWindow.Default.EndMinute)
            ?? StartOptions[0];
    }

    public event EventHandler? CloseRequested;

    public string PeriodTitle { get; }

    public string VersionSummaryText { get; }

    public string ChangeNoticeText { get; }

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
    private StartTimeOption _selectedNightStart = null!;

    [ObservableProperty]
    private StartTimeOption _selectedNightEnd = null!;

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
    private string _minDailyHoursText = string.Empty;

    [ObservableProperty]
    private string _maxDailyHoursText = string.Empty;

    [ObservableProperty]
    private PriorityOption _selectedDailyHoursPriority = null!;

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

    public PlanningSettingsResult? Result { get; private set; }

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    public bool HasTransferMessage => !string.IsNullOrEmpty(TransferMessage);

    public bool HasMaxConsecutiveValue => !string.IsNullOrWhiteSpace(MaxConsecutiveText);

    public bool HasMinRestValue => !string.IsNullOrWhiteSpace(MinRestValueText);

    public bool HasHoursValue => !string.IsNullOrWhiteSpace(MinHoursText) || !string.IsNullOrWhiteSpace(MaxHoursText);

    public bool HasDailyHoursValue =>
        !string.IsNullOrWhiteSpace(MinDailyHoursText) || !string.IsNullOrWhiteSpace(MaxDailyHoursText);

    public bool HasDaysValue => !string.IsNullOrWhiteSpace(MinDaysText) || !string.IsNullOrWhiteSpace(MaxDaysText);

    partial void OnValidationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasValidationMessage));
    }

    partial void OnTransferMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasTransferMessage));
    }

    partial void OnMaxConsecutiveTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMaxConsecutiveValue));
    }

    partial void OnMinRestValueTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMinRestValue));
    }

    partial void OnMinHoursTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasHoursValue));
    }

    partial void OnMaxHoursTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasHoursValue));
    }

    partial void OnMinDailyHoursTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDailyHoursValue));
    }

    partial void OnMaxDailyHoursTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDailyHoursValue));
    }

    partial void OnMinDaysTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDaysValue));
    }

    partial void OnMaxDaysTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDaysValue));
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
        Cycles.Add(new CycleRowViewModel { Employee = null, AnchorDate = _periodStart });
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
                FirstEmployee = null,
                SecondEmployee = null,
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
                Employee = null,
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
    private async Task ExportSettingsAsync()
    {
        if (_isTransferBusy)
        {
            return;
        }

        PlanningConfig config;
        try
        {
            config = BuildConfig();
            var rosterIds = _roster.Select(employee => employee.EmployeeId).ToHashSet();
            if (!PlanningConfigValidator.TryValidate(config, _year, _month, rosterIds, out var error))
            {
                ValidationMessage = ErrorText(error);
                TransferMessage = string.Empty;
                return;
            }
        }
        catch (PlanningInputException ex)
        {
            ValidationMessage = ex.Message;
            TransferMessage = string.Empty;
            return;
        }
        catch (FormatException)
        {
            ValidationMessage = _localization["PlanningErrorInvalidNumber"];
            TransferMessage = string.Empty;
            return;
        }

        string json;
        try
        {
            json = PlanningSettingsTransfer.Serialize(config, _roster);
        }
        catch (SettingsTransferException ex)
        {
            _dialogs.ShowError(SettingsTransferErrorMapper.Describe(ex, _localization));
            return;
        }

        var path = _fileDialogs.ShowSaveSettingsFile(
            _localization["SettingsExportFileDialogTitle"],
            _localization["SettingsFileDialogFilter"],
            ".json",
            $"rosterithm-planning-{_year:0000}-{_month:00}.json"
        );
        if (path is null)
        {
            return;
        }

        _isTransferBusy = true;
        try
        {
            await File.WriteAllTextAsync(path, json, new UTF8Encoding(false));
            ValidationMessage = string.Empty;
            TransferMessage = _localization["PlanningSettingsExportStatus"];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(_localization.Format("SettingsFileWriteErrorFormat", ex.Message));
        }
        finally
        {
            _isTransferBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        if (_isTransferBusy)
        {
            return;
        }

        var path = _fileDialogs.ShowOpenSettingsFile(
            _localization["SettingsImportFileDialogTitle"],
            _localization["SettingsFileDialogFilter"]
        );
        if (path is null)
        {
            return;
        }

        _isTransferBusy = true;
        try
        {
            PlanningConfig imported;
            try
            {
                var json = await File.ReadAllTextAsync(path);
                imported = PlanningSettingsTransfer.Deserialize(json, _year, _month, _roster);
            }
            catch (SettingsTransferException ex)
            {
                _dialogs.ShowError(SettingsTransferErrorMapper.Describe(ex, _localization));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _dialogs.ShowError(_localization.Format("SettingsFileReadErrorFormat", ex.Message));
                return;
            }

            if (
                !_dialogs.Confirm(
                    _localization["PlanningSettingsImportConfirmTitle"],
                    _localization["PlanningSettingsImportConfirmMessage"],
                    _localization["ButtonImport"],
                    _localization["ButtonCancel"]
                )
            )
            {
                return;
            }

            ApplyConfig(imported);
            ValidationMessage = string.Empty;
            TransferMessage = _localization["PlanningSettingsImportStatus"];
        }
        finally
        {
            _isTransferBusy = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        TrySave();
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void TrySave()
    {
        try
        {
            var config = BuildConfig();
            var hasChanges = !string.Equals(
                JsonSerializer.Serialize(config),
                JsonSerializer.Serialize(_originalConfig),
                StringComparison.Ordinal
            );
            if (!hasChanges)
            {
                Result = new PlanningSettingsResult(config, false);
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            var rosterIds = _roster.Select(employee => employee.EmployeeId).ToHashSet();
            if (!PlanningConfigValidator.TryValidate(config, _year, _month, rosterIds, out var error))
            {
                ValidationMessage = ErrorText(error);
                return;
            }

            Result = new PlanningSettingsResult(config, true);
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (PlanningInputException ex)
        {
            ValidationMessage = ex.Message;
        }
        catch (FormatException)
        {
            ValidationMessage = _localization["PlanningErrorInvalidNumber"];
        }
    }

    private PlanningConfig BuildConfig()
    {
        var weekdays = WeekdayRows
            .Select(row =>
            {
                var demand = BuildDemand(
                    row.IsWorking,
                    row.SelectedStart,
                    row.SelectedEnd,
                    row.MinStaffText,
                    row.MaxStaffText,
                    row.DayName
                );
                return new WeekdayDemand(row.Day, demand);
            })
            .ToArray();
        var exceptions = new List<DemandException>();
        var exceptionIndex = 0;
        foreach (var row in Exceptions)
        {
            exceptionIndex++;
            if (row.Date is not DateTime date)
            {
                throw new PlanningInputException(
                    _localization.Format("PlanningErrorExceptionDateMissingFormat", exceptionIndex)
                );
            }

            if (date.Date < _periodStart.Date || date.Date > _periodEnd.Date)
            {
                throw new PlanningInputException(
                    _localization.Format(
                        "PlanningErrorExceptionDateOutsideFormat",
                        exceptionIndex,
                        ScheduleFormatting.FormatDate(DateOnly.FromDateTime(date), _localization.Culture),
                        PeriodTitle
                    )
                );
            }

            exceptions.Add(
                new DemandException(
                    DateOnly.FromDateTime(date),
                    BuildDemand(
                        row.IsWorking,
                        row.SelectedStart,
                        row.SelectedEnd,
                        row.MinStaffText,
                        row.MaxStaffText,
                        _localization.Format(
                            "PlanningErrorExceptionFieldFormat",
                            exceptionIndex,
                            ScheduleFormatting.FormatDate(DateOnly.FromDateTime(date), _localization.Culture)
                        )
                    )
                )
            );
        }

        var positions = new List<PositionRequirement>();
        foreach (var row in PositionRows)
        {
            var minimum = string.IsNullOrWhiteSpace(row.MinimumText)
                ? 0
                : ParseIntField(
                    row.MinimumText,
                    _localization.Format("PlanningErrorPositionFieldFormat", row.Position),
                    0,
                    1000,
                    optional: true
                );
            if (minimum > 0)
            {
                positions.Add(new PositionRequirement(row.Position, minimum));
            }
        }

        var maxConsecutive = ParseOptionalIntField(
            MaxConsecutiveText,
            "PlanningErrorMaxConsecutiveField",
            1,
            60,
            optional: true
        );
        var restMinutes = ParseRestMinutes();
        var minHours = ParseOptionalHoursMinutes(
            MinHoursText,
            "PlanningErrorMinHoursField",
            31 * 1440,
            "PlanningErrorHoursRangeHint"
        );
        var maxHours = ParseOptionalHoursMinutes(
            MaxHoursText,
            "PlanningErrorMaxHoursField",
            31 * 1440,
            "PlanningErrorHoursRangeHint"
        );
        if (minHours is int lowerHours && maxHours is int upperHours && lowerHours > upperHours)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorHoursRangeFieldFormat",
                    _localization["PlanningErrorMinHoursLabel"],
                    FormatHours(minHours.Value),
                    _localization["PlanningErrorMaxHoursLabel"],
                    FormatHours(maxHours.Value)
                )
            );
        }

        var minDailyHours = ParseOptionalHoursMinutes(
            MinDailyHoursText,
            "PlanningErrorMinDailyHoursField",
            1440,
            "PlanningErrorDailyHoursRangeHint"
        );
        var maxDailyHours = ParseOptionalHoursMinutes(
            MaxDailyHoursText,
            "PlanningErrorMaxDailyHoursField",
            1440,
            "PlanningErrorDailyHoursRangeHint"
        );
        if (
            minDailyHours is int lowerDailyHours
            && maxDailyHours is int upperDailyHours
            && lowerDailyHours > upperDailyHours
        )
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorHoursRangeFieldFormat",
                    _localization["PlanningErrorMinDailyHoursLabel"],
                    FormatHours(minDailyHours.Value),
                    _localization["PlanningErrorMaxDailyHoursLabel"],
                    FormatHours(maxDailyHours.Value)
                )
            );
        }

        var minDays = ParseOptionalIntField(MinDaysText, "PlanningErrorMinDaysField", 1, 31, optional: true);
        var maxDays = ParseOptionalIntField(MaxDaysText, "PlanningErrorMaxDaysField", 1, 31, optional: true);
        if (minDays is int lowerDays && maxDays is int upperDays && lowerDays > upperDays)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorDaysRangeFieldFormat",
                    _localization["PlanningErrorMinDaysLabel"],
                    minDays.Value,
                    _localization["PlanningErrorMaxDaysLabel"],
                    maxDays.Value
                )
            );
        }

        var rules = new NumericRules(
            maxConsecutive,
            SelectedMaxConsecutivePriority.Value,
            restMinutes,
            SelectedRestUnit.Value,
            SelectedMinRestPriority.Value,
            minHours,
            maxHours,
            SelectedHoursPriority.Value,
            minDays,
            maxDays,
            SelectedDaysPriority.Value,
            minDailyHours,
            maxDailyHours,
            SelectedDailyHoursPriority.Value
        );

        var cycles = new List<CycleRule>();
        var cycleIndex = 0;
        foreach (var row in Cycles)
        {
            cycleIndex++;
            if (row.Employee is null)
            {
                throw new PlanningInputException(
                    _localization.Format("PlanningErrorCycleEmployeeMissingFormat", cycleIndex)
                );
            }

            if (row.AnchorDate is not DateTime anchor)
            {
                throw new PlanningInputException(
                    _localization.Format("PlanningErrorCycleAnchorMissingFormat", cycleIndex, row.Employee.DisplayName)
                );
            }

            if (anchor.Date < _periodStart.Date || anchor.Date > _periodEnd.Date)
            {
                throw new PlanningInputException(
                    _localization.Format(
                        "PlanningErrorCycleAnchorOutsideFormat",
                        cycleIndex,
                        row.Employee.DisplayName,
                        ScheduleFormatting.FormatDate(DateOnly.FromDateTime(anchor), _localization.Culture),
                        PeriodTitle
                    )
                );
            }

            cycles.Add(new CycleRule(row.Employee.Id, row.WorkDays, row.OffDays, DateOnly.FromDateTime(anchor)));
        }

        var jointRules = new List<JointRule>();
        var jointIndex = 0;
        foreach (var row in JointRules)
        {
            jointIndex++;
            if (row.FirstEmployee is null || row.SecondEmployee is null)
            {
                throw new PlanningInputException(
                    _localization.Format("PlanningErrorJointEmployeeMissingFormat", jointIndex)
                );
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
        var preferenceIndex = 0;
        foreach (var row in Preferences)
        {
            preferenceIndex++;
            if (row.Employee is null)
            {
                throw new PlanningInputException(
                    _localization.Format("PlanningErrorPreferenceEmployeeMissingFormat", preferenceIndex)
                );
            }

            if (row.SelectedType.Value == PreferenceType.DayOffOnDate && row.Date is null)
            {
                throw new PlanningInputException(
                    _localization.Format(
                        "PlanningErrorPreferenceDateMissingFormat",
                        preferenceIndex,
                        row.Employee.DisplayName
                    )
                );
            }

            DateOnly? date =
                row.SelectedType.Value == PreferenceType.DayOffOnDate && row.Date is DateTime d
                    ? DateOnly.FromDateTime(d)
                    : null;
            if (
                date is DateOnly preferenceDate
                && (
                    preferenceDate < DateOnly.FromDateTime(_periodStart)
                    || preferenceDate > DateOnly.FromDateTime(_periodEnd)
                )
            )
            {
                throw new PlanningInputException(
                    _localization.Format(
                        "PlanningErrorPreferenceDateOutsideFormat",
                        preferenceIndex,
                        row.Employee.DisplayName,
                        ScheduleFormatting.FormatDate(preferenceDate, _localization.Culture),
                        PeriodTitle
                    )
                );
            }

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

        var priorityHigh = ParseDefaultIntField(PriorityHighText, "PlanningErrorPriorityHighField", 1, 1000, 100);
        var priorityMedium = ParseDefaultIntField(PriorityMediumText, "PlanningErrorPriorityMediumField", 1, 1000, 10);
        var priorityLow = ParseDefaultIntField(PriorityLowText, "PlanningErrorPriorityLowField", 1, 1000, 1);
        var fairHours = ParseDefaultIntField(FairHoursText, "PlanningErrorFairHoursField", 0, 1000, 10);
        var fairNight = ParseDefaultIntField(FairNightText, "PlanningErrorFairNightField", 0, 1000, 5);
        var fairWeekend = ParseDefaultIntField(FairWeekendText, "PlanningErrorFairWeekendField", 0, 1000, 5);
        var fairTotalHours = ParseDefaultIntField(FairTotalHoursText, "PlanningErrorFairTotalField", 0, 1000, 1);
        var fairChanges = ParseDefaultIntField(FairChangesText, "PlanningErrorFairChangesField", 0, 1000, 1);
        var timeLimit = ParseDefaultIntField(TimeLimitText, "PlanningErrorTimeLimitField", 5, 600, 30);

        if (SelectedNightStart.Minute == SelectedNightEnd.Minute)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "ErrorNightRangeFormat",
                    _localization["PlanningNightEnd"],
                    SelectedNightEnd.DisplayText,
                    _localization["PlanningNightStart"],
                    SelectedNightStart.DisplayText
                )
            );
        }

        var nightWindow = new NightWindow(SelectedNightStart.Minute, SelectedNightEnd.Minute);
        if (!NightWindow.TryValidate(nightWindow, out var normalizedNightWindow))
        {
            throw new PlanningInputException(_localization["PlanningErrorInvalidNightWindow"]);
        }

        return new PlanningConfig(
            new DemandConfig(weekdays, exceptions, positions),
            rules,
            cycles,
            jointRules,
            preferences,
            new PriorityWeights(priorityHigh, priorityMedium, priorityLow),
            new FairnessWeights(fairHours, fairNight, fairWeekend, fairTotalHours, fairChanges),
            timeLimit
        )
        {
            NightWindow = normalizedNightWindow,
        };
    }

    private DemandDay BuildDemand(
        bool isWorking,
        StartTimeOption start,
        EndTimeOption end,
        string minStaff,
        string maxStaff,
        string fieldContext
    )
    {
        if (!isWorking)
        {
            return new DemandDay(
                false,
                start.Minute,
                end.Minute,
                TryParseDisabledInt(minStaff, 1),
                TryParseDisabledInt(maxStaff, 5)
            );
        }

        if (end.Minute <= start.Minute)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorTimeOrderFieldFormat",
                    fieldContext,
                    start.DisplayText,
                    end.DisplayText
                )
            );
        }

        var minValue = ParseIntField(
            minStaff,
            _localization.Format(
                "PlanningFieldContextFormat",
                fieldContext,
                _localization["PlanningErrorMinStaffLabel"]
            ),
            0,
            1000,
            optional: false
        );
        var maxValue = ParseIntField(
            maxStaff,
            _localization.Format(
                "PlanningFieldContextFormat",
                fieldContext,
                _localization["PlanningErrorMaxStaffLabel"]
            ),
            1,
            1000,
            optional: false
        );
        if (maxValue < minValue)
        {
            throw new PlanningInputException(
                _localization.Format("PlanningErrorStaffRangeFieldFormat", fieldContext, minValue, maxValue)
            );
        }

        return new DemandDay(true, start.Minute, end.Minute, minValue, maxValue);
    }

    private static int TryParseDisabledInt(string text, int fallback)
    {
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    private int ParseRestMinutes()
    {
        if (string.IsNullOrWhiteSpace(MinRestValueText))
        {
            return 0;
        }

        if (!TryParseDouble(MinRestValueText, out var value))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    _localization["PlanningMinRest"],
                    MinRestValueText.Trim(),
                    _localization["PlanningErrorMinRestRangeHint"]
                )
            );
        }

        if (value < 0)
        {
            throw new PlanningInputException(_localization["PlanningErrorMinRestNegative"]);
        }

        var minutes = SelectedRestUnit.Value == MinRestUnit.Days ? value * 1440 : value * 60;
        var rounded = Math.Round(minutes);
        if (
            !double.IsFinite(value)
            || !double.IsFinite(minutes)
            || rounded < 0
            || rounded > 7 * 1440
            || Math.Abs(minutes - rounded) > 1e-6
            || ((int)rounded) % 30 != 0
        )
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldOutOfRangeFormat",
                    _localization["PlanningMinRest"],
                    MinRestValueText.Trim(),
                    _localization["PlanningErrorMinRestRangeHint"]
                )
            );
        }

        return (int)rounded;
    }

    private int? ParseOptionalHoursMinutes(string text, string fieldKey, int maxMinutes, string hintKey)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!TryParseDouble(text, out var value))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    _localization[fieldKey],
                    text.Trim(),
                    _localization[hintKey]
                )
            );
        }

        var rawMinutes = value * 60;
        var minutes = (int)Math.Round(rawMinutes);
        if (
            !double.IsFinite(value)
            || value <= 0
            || !double.IsFinite(rawMinutes)
            || minutes <= 0
            || Math.Abs(rawMinutes - minutes) > 1e-6
            || minutes % 30 != 0
            || minutes > maxMinutes
        )
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldOutOfRangeFormat",
                    _localization[fieldKey],
                    text.Trim(),
                    _localization[hintKey]
                )
            );
        }

        return minutes;
    }

    private int? ParseOptionalIntField(string text, string fieldKey, int min, int max, bool optional)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    _localization[fieldKey],
                    text.Trim(),
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        if (value < min || value > max)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldOutOfRangeFormat",
                    _localization[fieldKey],
                    value,
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        return value;
    }

    private int ParseIntField(string text, string fieldLabel, int min, int max, bool optional)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    fieldLabel,
                    string.Empty,
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    fieldLabel,
                    text.Trim(),
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        if (value < min || value > max)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldOutOfRangeFormat",
                    fieldLabel,
                    value,
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        return value;
    }

    private int ParseDefaultIntField(string text, string fieldKey, int min, int max, int defaultValue)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return defaultValue;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldNotNumberFormat",
                    _localization[fieldKey],
                    text.Trim(),
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        if (value < min || value > max)
        {
            throw new PlanningInputException(
                _localization.Format(
                    "PlanningErrorFieldOutOfRangeFormat",
                    _localization[fieldKey],
                    value,
                    _localization.Format("PlanningRangeFormat", min, max)
                )
            );
        }

        return value;
    }

    private string FormatHours(int minutes)
    {
        return ScheduleFormatting.FormatDuration(minutes, _localization);
    }

    private static bool TryParseDouble(string text, out double value)
    {
        var trimmed = text.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private string BuildChangeNotice(VersionSummary version)
    {
        var lines = new List<string> { _localization["SettingsChangeNoShiftNoCalc"] };
        if (version.Status == ScheduleVersionStatus.Approved)
        {
            lines.Add(_localization["SettingsChangeCreatesDraft"]);
        }

        lines.Add(_localization["PlanningSettingsChangeInheritancePending"]);
        return string.Join(Environment.NewLine, lines);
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
            PlanningConfigErrorCode.InvalidNightWindow => "PlanningErrorInvalidNightWindow",
            PlanningConfigErrorCode.InvalidCycle => "PlanningErrorInvalidCycle",
            PlanningConfigErrorCode.InvalidJointRule => "PlanningErrorInvalidJoint",
            PlanningConfigErrorCode.InvalidPreference => "PlanningErrorInvalidPreference",
            _ => "ErrorInvalidPlanningConfig",
        };
        return _localization[key];
    }
}
