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
        ContextText = context.ContextText;
        PeriodTitle = ScheduleFormatting.FormatPeriodTitle(context.Year, context.Month, localization.Culture);
        DayChoices = Enumerable.Range(1, _lastDay).ToArray();
        _selectedFromDay = Math.Clamp(context.SelectedDayFrom, 1, _lastDay);
        _selectedToDay = Math.Clamp(context.SelectedDayTo, _selectedFromDay, _lastDay);
        foreach (
            var employee in context
                .Roster.OrderBy(employee => employee.SortOrder)
                .ThenBy(employee => employee.EmployeeId)
        )
        {
            var selected =
                context.SelectedEmployeeIds.Count == 0 || context.SelectedEmployeeIds.Contains(employee.EmployeeId);
            Employees.Add(
                new RegenerationEmployeeItem(
                    employee.EmployeeId,
                    employee.DisplayName,
                    employee.Position,
                    selected,
                    RefreshSummary
                )
            );
        }

        RefreshSummary();
    }

    public event EventHandler? CloseRequested;

    public string PeriodTitle { get; }

    public string ContextText { get; }

    public IReadOnlyList<int> DayChoices { get; }

    public ObservableCollection<RegenerationEmployeeItem> Employees { get; } = [];

    public bool IsSelectionEnabled => !IsFullMonth;

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public RegenerationRequest? Result { get; private set; }

    partial void OnIsFullMonthChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSelectionEnabled));
        ErrorText = string.Empty;
        RefreshSummary();
    }

    partial void OnSelectedFromDayChanged(int value)
    {
        ErrorText = string.Empty;
        RefreshSummary();
    }

    partial void OnSelectedToDayChanged(int value)
    {
        ErrorText = string.Empty;
        RefreshSummary();
    }

    partial void OnErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    [RelayCommand]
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
                ErrorText = _localization["RegenerationDateRangeError"];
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

    private void RefreshSummary()
    {
        var area = IsFullMonth
            ? RegenerationArea.Full
            : new RegenerationArea(
                Employees.Where(employee => employee.IsSelected).Select(employee => employee.EmployeeId).ToArray(),
                new DateOnly(_context.Year, _context.Month, Math.Clamp(SelectedFromDay, 1, _lastDay)),
                new DateOnly(_context.Year, _context.Month, Math.Clamp(SelectedToDay, 1, _lastDay))
            );
        SummaryText = AiFormatter.FormatArea(area, _context.Year, _context.Month, _context.Roster, _localization);
    }
}
