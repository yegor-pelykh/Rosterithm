using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class RegenerationEmployeeItem : ObservableObject
{
    public RegenerationEmployeeItem(
        Guid employeeId,
        string displayName,
        string position,
        bool isSelected,
        Action changed
    )
    {
        EmployeeId = employeeId;
        DisplayName = displayName;
        Position = position;
        _isSelected = isSelected;
        _changed = changed;
    }

    private readonly Action _changed;

    [ObservableProperty]
    private bool _isSelected;

    public Guid EmployeeId { get; }

    public string DisplayName { get; }

    public string Position { get; }

    partial void OnIsSelectedChanged(bool value) => _changed();
}

public sealed partial class RegenerationViewModel : ObservableObject
{
    private readonly RegenerationDialogContext _context;
    private readonly LocalizationService _localization;
    private readonly int _lastDay;

    [ObservableProperty]
    private bool _isFullMonth;

    [ObservableProperty]
    private int _selectedFromDay;

    [ObservableProperty]
    private int _selectedToDay;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    public RegenerationViewModel(RegenerationDialogContext context, LocalizationService localization)
    {
        _context = context;
        _localization = localization;
        _lastDay = ScheduleValidator.GetDaysInPeriod(context.Year, context.Month);
        PeriodTitle = ScheduleFormatting.FormatPeriodTitle(context.Year, context.Month, localization.Culture);
        VersionSummaryText = localization.Format(
            "VersionItemFormat",
            context.Version.Number,
            PeriodItemViewModel.VersionStatusText(context.Version, localization)
        );
        ContextText = context.ContextText;
        DayChoices = Enumerable.Range(1, _lastDay).ToArray();
        _selectedFromDay = 1;
        _selectedToDay = _lastDay;
        _isFullMonth = !context.HasWorkAssignments;
        foreach (
            var employee in context
                .Roster.OrderBy(employee => employee.SortOrder)
                .ThenBy(employee => employee.EmployeeId)
        )
        {
            Employees.Add(
                new RegenerationEmployeeItem(
                    employee.EmployeeId,
                    employee.DisplayName,
                    employee.Position,
                    isSelected: false,
                    RefreshSummary
                )
            );
        }

        RefreshSummary();
    }

    public event EventHandler? CloseRequested;

    public string PeriodTitle { get; }

    public string VersionSummaryText { get; }

    public string IntroText =>
        _localization[
            _context.Version.Status == ScheduleVersionStatus.Approved ? "RegenerationIntro" : "RegenerationIntroDraft"
        ];

    public string ContextText { get; }

    public IReadOnlyList<int> DayChoices { get; }

    public ObservableCollection<RegenerationEmployeeItem> Employees { get; } = [];

    public bool IsSelectionEnabled => !IsFullMonth;

    public bool IsPartialMonth
    {
        get => !IsFullMonth;
        set
        {
            if (value && IsFullMonth)
            {
                IsFullMonth = false;
            }
            else if (!value && !IsFullMonth)
            {
                IsFullMonth = true;
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public RegenerationRequest? Result { get; private set; }

    partial void OnIsFullMonthChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSelectionEnabled));
        OnPropertyChanged(nameof(IsPartialMonth));
        RefreshSummary();
        RegenerateCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedFromDayChanged(int value)
    {
        RefreshSummary();
        RegenerateCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedToDayChanged(int value)
    {
        RefreshSummary();
        RegenerateCommand.NotifyCanExecuteChanged();
    }

    partial void OnErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private void Regenerate()
    {
        if (!IsFullMonth)
        {
            var selected = Employees
                .Where(employee => employee.IsSelected)
                .Select(employee => employee.EmployeeId)
                .ToArray();
            if (selected.Length == 0)
            {
                ErrorText = _localization["RegenerationSelectEmployeeError"];
                return;
            }

            if (SelectedFromDay > SelectedToDay)
            {
                ErrorText = _localization.Format("RegenerationDateRangeErrorFormat", SelectedFromDay, SelectedToDay);
                return;
            }

            Result = new RegenerationRequest(false, selected, SelectedFromDay, SelectedToDay);
        }
        else
        {
            Result = new RegenerationRequest(true, [], 1, _lastDay);
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanRegenerate()
    {
        if (IsFullMonth)
        {
            return true;
        }

        return Employees.Any(employee => employee.IsSelected) && SelectedFromDay <= SelectedToDay;
    }

    private void RefreshSummary()
    {
        try
        {
            if (IsFullMonth)
            {
                SummaryText = _localization.Format(
                    "RegenerationSummaryFormat",
                    _localization["RegenerationSummaryWholeMonth"]
                );
                ErrorText = string.Empty;
                return;
            }

            var selectedIds = Employees
                .Where(employee => employee.IsSelected)
                .Select(employee => employee.EmployeeId)
                .ToArray();
            if (selectedIds.Length == 0)
            {
                SummaryText = _localization.Format(
                    "RegenerationSummaryFormat",
                    _localization["RegenerationSummaryNoEmployees"]
                );
                ErrorText = _localization["RegenerationSelectEmployeeError"];
                return;
            }

            if (SelectedFromDay > SelectedToDay)
            {
                ErrorText = _localization.Format("RegenerationDateRangeErrorFormat", SelectedFromDay, SelectedToDay);
            }
            else
            {
                ErrorText = string.Empty;
            }

            var area = new RegenerationArea(
                selectedIds,
                new DateOnly(_context.Year, _context.Month, Math.Clamp(SelectedFromDay, 1, _lastDay)),
                new DateOnly(_context.Year, _context.Month, Math.Clamp(SelectedToDay, 1, _lastDay))
            );
            SummaryText = _localization.Format(
                "RegenerationSummaryFormat",
                AiFormatter.FormatArea(area, _context.Year, _context.Month, _context.Roster, _localization)
            );
        }
        finally
        {
            RegenerateCommand.NotifyCanExecuteChanged();
        }
    }
}
