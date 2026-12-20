using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class RosterRowViewModel : ObservableObject
{
    public RosterRowViewModel(
        Guid employeeId,
        string displayName,
        string position,
        DateOnly availableFrom,
        DateOnly availableTo,
        DateOnly periodStart,
        DateOnly periodEnd,
        bool hasAssignments
    )
    {
        EmployeeId = employeeId;
        _displayName = displayName;
        _position = position;
        _availableFrom = availableFrom.ToDateTime(TimeOnly.MinValue);
        _availableTo = availableTo.ToDateTime(TimeOnly.MinValue);
        PeriodStart = periodStart.ToDateTime(TimeOnly.MinValue);
        PeriodEnd = periodEnd.ToDateTime(TimeOnly.MinValue);
        HasAssignments = hasAssignments;
    }

    public Guid EmployeeId { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _position;

    [ObservableProperty]
    private DateTime? _availableFrom;

    [ObservableProperty]
    private DateTime? _availableTo;

    public DateTime PeriodStart { get; }

    public DateTime PeriodEnd { get; }

    public bool HasAssignments { get; }
}

public sealed partial class PeriodSettingsViewModel : ObservableObject
{
    private readonly PeriodSettingsContext _context;
    private readonly LocalizationService _localization;
    private readonly IReadOnlyList<VersionEmployee> _originalRoster;
    private readonly Dictionary<Guid, Employee> _employeesById;
    private readonly IReadOnlySet<Guid> _employeesWithPlanningRules;
    private bool _refreshRequested;

    [ObservableProperty]
    private RosterRowViewModel? _selectedRow;

    [ObservableProperty]
    private Employee? _selectedCandidate;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    public PeriodSettingsViewModel(PeriodSettingsContext context, LocalizationService localization)
    {
        _context = context;
        _localization = localization;
        _originalRoster = context
            .Roster.OrderBy(employee => employee.SortOrder)
            .ThenBy(employee => employee.EmployeeId)
            .ToArray();
        _employeesById = context.AllEmployees.ToDictionary(employee => employee.Id);
        _employeesWithPlanningRules = context.EmployeesWithPlanningRules;
        PeriodTitle = ScheduleFormatting.FormatPeriodTitle(context.Year, context.Month, localization.Culture);
        VersionSummaryText = localization.Format(
            "VersionItemFormat",
            context.Version.Number,
            PeriodItemViewModel.VersionStatusText(context.Version, localization)
        );
        ChangeNoticeText = BuildChangeNotice(context.Version);

        var periodStart = ScheduleValidator.GetPeriodStart(context.Year, context.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(context.Year, context.Month).AddDays(-1);
        foreach (var employee in _originalRoster)
        {
            RosterRows.Add(
                new RosterRowViewModel(
                    employee.EmployeeId,
                    employee.DisplayName,
                    employee.Position,
                    employee.AvailableFrom,
                    employee.AvailableTo,
                    periodStart,
                    periodEnd,
                    context.EmployeesWithAssignments.Contains(employee.EmployeeId)
                )
            );
        }

        RefreshCandidates();
    }

    public event EventHandler? CloseRequested;

    public string PeriodTitle { get; }

    public string VersionSummaryText { get; }

    public string ChangeNoticeText { get; }

    public ObservableCollection<RosterRowViewModel> RosterRows { get; } = [];

    public ObservableCollection<Employee> Candidates { get; } = [];

    public bool HasCandidates => Candidates.Count > 0;

    public bool HasNoCandidates => Candidates.Count == 0;

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    public string CleanupWarningText
    {
        get
        {
            var currentIds = RosterRows.Select(row => row.EmployeeId).ToHashSet();
            var names = _originalRoster
                .Where(employee => _employeesWithPlanningRules.Contains(employee.EmployeeId))
                .Where(employee => !currentIds.Contains(employee.EmployeeId))
                .Select(employee => employee.DisplayName)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            return names.Length == 0
                ? string.Empty
                : _localization.Format("PeriodSettingsRuleCleanupWarningFormat", string.Join(", ", names));
        }
    }

    public bool HasCleanupWarning => !string.IsNullOrEmpty(CleanupWarningText);

    public PeriodSettingsResult? Result { get; private set; }

    partial void OnValidationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasValidationMessage));
    }

    [RelayCommand]
    private void AddEmployee()
    {
        var employee = SelectedCandidate;
        if (employee is null || RosterRows.Any(row => row.EmployeeId == employee.Id))
        {
            return;
        }

        var periodStart = ScheduleValidator.GetPeriodStart(_context.Year, _context.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(_context.Year, _context.Month).AddDays(-1);
        var row = new RosterRowViewModel(
            employee.Id,
            employee.DisplayName,
            employee.Position,
            periodStart,
            periodEnd,
            periodStart,
            periodEnd,
            hasAssignments: false
        );
        RosterRows.Add(row);
        SelectedRow = row;
        ValidationMessage = string.Empty;
        RefreshCandidates();
        NotifyCleanupWarning();
    }

    [RelayCommand]
    private void RemoveEmployee()
    {
        var row = SelectedRow;
        if (row is null)
        {
            ValidationMessage = _localization["ErrorSelectEmployee"];
            return;
        }

        if (row.HasAssignments)
        {
            ValidationMessage = _localization.Format("ErrorRemoveWithAssignmentsFormat", row.DisplayName);
            return;
        }

        RosterRows.Remove(row);
        SelectedRow = null;
        ValidationMessage = string.Empty;
        RefreshCandidates();
        NotifyCleanupWarning();
    }

    [RelayCommand]
    private void RefreshEmployeeData()
    {
        foreach (var row in RosterRows)
        {
            if (!_employeesById.TryGetValue(row.EmployeeId, out var employee))
            {
                continue;
            }

            row.DisplayName = employee.DisplayName;
            row.Position = employee.Position;
        }

        _refreshRequested = true;
        ValidationMessage = string.Empty;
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
        var periodStart = ScheduleValidator.GetPeriodStart(_context.Year, _context.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(_context.Year, _context.Month).AddDays(-1);
        var originalById = _originalRoster.ToDictionary(employee => employee.EmployeeId);
        var currentIds = RosterRows.Select(row => row.EmployeeId).ToHashSet();
        var additions = RosterRows
            .Where(row => !originalById.ContainsKey(row.EmployeeId))
            .Select(row => row.EmployeeId)
            .ToArray();
        var removals = _originalRoster
            .Where(employee => !currentIds.Contains(employee.EmployeeId))
            .Select(employee => employee.EmployeeId)
            .ToArray();
        var updates = new List<RosterUpdate>();

        foreach (var row in RosterRows)
        {
            var fromDate = row.AvailableFrom is DateTime from ? DateOnly.FromDateTime(from) : periodStart;
            var toDate = row.AvailableTo is DateTime to ? DateOnly.FromDateTime(to) : periodEnd;
            if (fromDate < periodStart || toDate > periodEnd)
            {
                ValidationMessage = _localization.Format(
                    "ErrorInvalidRosterFormat",
                    row.DisplayName,
                    ScheduleFormatting.FormatDate(fromDate, _localization.Culture),
                    ScheduleFormatting.FormatDate(toDate, _localization.Culture),
                    ScheduleFormatting.FormatDate(periodStart, _localization.Culture),
                    ScheduleFormatting.FormatDate(periodEnd, _localization.Culture)
                );
                return;
            }

            if (fromDate > toDate)
            {
                ValidationMessage = _localization.Format(
                    "ErrorRosterDateRangeFormat",
                    row.DisplayName,
                    ScheduleFormatting.FormatDate(fromDate, _localization.Culture),
                    ScheduleFormatting.FormatDate(toDate, _localization.Culture)
                );
                return;
            }

            if (
                !originalById.TryGetValue(row.EmployeeId, out var original)
                || original.AvailableFrom != fromDate
                || original.AvailableTo != toDate
            )
            {
                updates.Add(new RosterUpdate(row.EmployeeId, fromDate, toDate));
            }
        }

        var snapshotChanged =
            _refreshRequested
            && RosterRows.Any(row =>
                _employeesById.TryGetValue(row.EmployeeId, out var employee)
                && originalById.TryGetValue(row.EmployeeId, out var original)
                && (
                    !string.Equals(employee.DisplayName, original.DisplayName, StringComparison.Ordinal)
                    || !string.Equals(employee.Position, original.Position, StringComparison.Ordinal)
                )
            );
        var hasChanges = additions.Length > 0 || removals.Length > 0 || updates.Count > 0 || snapshotChanged;
        Result = new PeriodSettingsResult(new RosterEdit(additions, removals, updates, snapshotChanged), hasChanges);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private string BuildChangeNotice(VersionSummary version)
    {
        var lines = new List<string> { _localization["SettingsChangeNoShiftNoCalc"] };
        if (version.Status == ScheduleVersionStatus.Approved)
        {
            lines.Add(_localization["SettingsChangeCreatesDraft"]);
        }

        lines.Add(_localization["PeriodSettingsChangeNoInheritance"]);
        return string.Join(Environment.NewLine, lines);
    }

    private void NotifyCleanupWarning()
    {
        OnPropertyChanged(nameof(CleanupWarningText));
        OnPropertyChanged(nameof(HasCleanupWarning));
    }

    private void RefreshCandidates()
    {
        var existingIds = RosterRows.Select(row => row.EmployeeId).ToHashSet();
        var candidates = _employeesById
            .Values.Where(employee => !employee.IsArchived && !existingIds.Contains(employee.Id))
            .OrderBy(employee => employee.LastName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(employee => employee.FirstName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        Candidates.Clear();
        foreach (var candidate in candidates)
        {
            Candidates.Add(candidate);
        }

        SelectedCandidate = Candidates.FirstOrDefault();
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(HasNoCandidates));
    }
}
