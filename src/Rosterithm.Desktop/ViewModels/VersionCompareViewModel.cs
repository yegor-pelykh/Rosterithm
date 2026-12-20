using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record CompareVersionOption(Guid Id, int Number, string DisplayText);

public sealed record CompareAssignmentChange(string DateText, string LeftText, string RightText);

public sealed class CompareEmployeeChanges
{
    public CompareEmployeeChanges(string employeeName, IReadOnlyList<CompareAssignmentChange> changes)
    {
        EmployeeName = employeeName;
        Changes = changes;
    }

    public string EmployeeName { get; }
    public IReadOnlyList<CompareAssignmentChange> Changes { get; }
}

public sealed partial class VersionCompareViewModel : ObservableObject
{
    private readonly DocumentWorkspace _workspace;
    private readonly LocalizationService _localization;
    private readonly VersionCompareContext _context;
    private bool _suppressRefresh;
    private int _refreshGeneration;

    [ObservableProperty]
    private CompareVersionOption? _selectedLeft;

    [ObservableProperty]
    private CompareVersionOption? _selectedRight;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _messageText = string.Empty;

    [ObservableProperty]
    private string _assignmentCountText = string.Empty;

    public VersionCompareViewModel(
        DocumentWorkspace workspace,
        LocalizationService localization,
        VersionCompareContext context
    )
    {
        _workspace = workspace;
        _localization = localization;
        _context = context;
        PeriodTitle = ScheduleFormatting.FormatPeriodTitle(context.Year, context.Month, localization.Culture);
        foreach (var version in context.Versions.OrderByDescending(version => version.Number))
        {
            Options.Add(
                new CompareVersionOption(
                    version.Id,
                    version.Number,
                    localization.Format(
                        "VersionItemFormat",
                        version.Number,
                        PeriodItemViewModel.VersionStatusText(version, localization)
                    )
                )
            );
        }

        var right = Options.FirstOrDefault(option => option.Id == context.PreferredVersionId)
            ?? Options.FirstOrDefault();
        var rightIndex = right is null ? -1 : Options.IndexOf(right);
        var left =
            rightIndex >= 0 && rightIndex + 1 < Options.Count
                ? Options[rightIndex + 1]
                : Options.FirstOrDefault(option => right is null || option.Id != right.Id);
        _selectedRight = right;
        _selectedLeft = left;
    }

    public event EventHandler? CloseRequested;

    public string PeriodTitle { get; }

    public ObservableCollection<CompareVersionOption> Options { get; } = [];

    public ObservableCollection<string> SettingsChanges { get; } = [];

    public ObservableCollection<CompareEmployeeChanges> AssignmentGroups { get; } = [];

    public bool HasMessage => !IsLoading && !string.IsNullOrEmpty(MessageText);

    public bool HasContent => !IsLoading && string.IsNullOrEmpty(MessageText);

    public bool HasSettingsChanges => SettingsChanges.Count > 0;

    public bool HasNoSettingsChanges => SettingsChanges.Count == 0;

    public bool HasAssignmentDifferences => AssignmentGroups.Count > 0;

    public bool HasNoAssignmentDifferences => AssignmentGroups.Count == 0;

    public async Task InitializeAsync()
    {
        await RefreshAsync();
    }

    partial void OnSelectedLeftChanged(CompareVersionOption? value)
    {
        if (!_suppressRefresh)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedRightChanged(CompareVersionOption? value)
    {
        if (!_suppressRefresh)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnIsLoadingChanged(bool value)
    {
        NotifyContentState();
    }

    partial void OnMessageTextChanged(string value)
    {
        NotifyContentState();
    }

    [RelayCommand]
    private void Swap()
    {
        var left = SelectedLeft;
        var right = SelectedRight;
        if (left is null || right is null)
        {
            return;
        }

        _suppressRefresh = true;
        SelectedLeft = right;
        SelectedRight = left;
        _suppressRefresh = false;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshAsync()
    {
        var generation = ++_refreshGeneration;
        var left = SelectedLeft;
        var right = SelectedRight;
        if (left is null || right is null)
        {
            ClearComparison();
            MessageText = string.Empty;
            IsLoading = false;
            return;
        }

        if (left.Id == right.Id)
        {
            ClearComparison();
            MessageText = _localization["CompareSameVersion"];
            IsLoading = false;
            return;
        }

        MessageText = string.Empty;
        IsLoading = true;
        try
        {
            var leftView = await _workspace.GetScheduleAsync(_context.PeriodId, left.Id);
            var rightView = await _workspace.GetScheduleAsync(_context.PeriodId, right.Id);
            if (generation != _refreshGeneration)
            {
                return;
            }

            if (leftView is null || rightView is null)
            {
                ClearComparison();
                MessageText = _localization["CompareVersionMissing"];
                return;
            }

            SettingsChanges.Clear();
            if (JsonSerializer.Serialize(leftView.Config) != JsonSerializer.Serialize(rightView.Config))
            {
                SettingsChanges.Add(_localization["CompareConfigChanged"]);
            }

            if (!RosterEquals(leftView.Roster, rightView.Roster))
            {
                SettingsChanges.Add(_localization["CompareRosterChanged"]);
            }

            AssignmentGroups.Clear();
            var names = new Dictionary<Guid, string>();
            var order = new List<Guid>();
            foreach (
                var employee in leftView
                    .Roster.OrderBy(item => item.SortOrder)
                    .ThenBy(item => item.EmployeeId)
                    .Concat(rightView.Roster.OrderBy(item => item.SortOrder).ThenBy(item => item.EmployeeId))
            )
            {
                if (names.TryAdd(employee.EmployeeId, employee.DisplayName))
                {
                    order.Add(employee.EmployeeId);
                }
            }

            var culture = _localization.Culture;
            var periodStart = ScheduleValidator.GetPeriodStart(leftView.Year, leftView.Month);
            var periodEnd = ScheduleValidator.GetPeriodEndExclusive(leftView.Year, leftView.Month).AddDays(-1);
            var differences = 0;
            foreach (var employeeId in order)
            {
                var changes = new List<CompareAssignmentChange>();
                for (var date = periodStart; date <= periodEnd; date = date.AddDays(1))
                {
                    leftView.Assignments.TryGetValue((employeeId, date), out var leftAssignment);
                    rightView.Assignments.TryGetValue((employeeId, date), out var rightAssignment);
                    if (Equals(leftAssignment, rightAssignment))
                    {
                        continue;
                    }

                    differences++;
                    changes.Add(
                        new CompareAssignmentChange(
                            ScheduleFormatting.FormatDate(date, culture),
                            CellText(leftAssignment, _localization),
                            CellText(rightAssignment, _localization)
                        )
                    );
                }

                if (changes.Count > 0)
                {
                    AssignmentGroups.Add(new CompareEmployeeChanges(names[employeeId], changes));
                }
            }

            AssignmentCountText = _localization.Format("CompareChangesCountFormat", differences);
            RaiseComparisonListsChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (generation == _refreshGeneration)
            {
                ClearComparison();
                MessageText = UiErrorMapper.Describe(ex, _localization);
            }
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsLoading = false;
            }
        }
    }

    private void ClearComparison()
    {
        SettingsChanges.Clear();
        AssignmentGroups.Clear();
        AssignmentCountText = string.Empty;
        RaiseComparisonListsChanged();
    }

    private void RaiseComparisonListsChanged()
    {
        OnPropertyChanged(nameof(HasSettingsChanges));
        OnPropertyChanged(nameof(HasNoSettingsChanges));
        OnPropertyChanged(nameof(HasAssignmentDifferences));
        OnPropertyChanged(nameof(HasNoAssignmentDifferences));
    }

    private void NotifyContentState()
    {
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(HasContent));
    }

    private static bool RosterEquals(IReadOnlyList<VersionEmployee> left, IReadOnlyList<VersionEmployee> right)
    {
        return left.OrderBy(item => item.EmployeeId).SequenceEqual(right.OrderBy(item => item.EmployeeId));
    }

    private static string CellText(ScheduleAssignment? assignment, LocalizationService localization)
    {
        if (assignment is null || !ScheduleTimeRules.IsValidAssignment(assignment))
        {
            return "-";
        }

        if (assignment.Status != AssignmentStatus.Work)
        {
            return ScheduleFormatting.StatusText(assignment.Status, localization);
        }

        var start = assignment.StartMinute ?? 0;
        var duration = assignment.DurationMinutes ?? 0;
        var endMinute = ScheduleTimeRules.GetEndMinuteOfDay(start, duration);
        var nextDay = ScheduleTimeRules.CrossesIntoNextDay(start, duration);
        var range = $"{ScheduleFormatting.FormatTime(start)}-{ScheduleFormatting.FormatTime(endMinute)}";
        return nextDay ? $"{range} {localization["CellNextDaySuffix"]}" : range;
    }
}
