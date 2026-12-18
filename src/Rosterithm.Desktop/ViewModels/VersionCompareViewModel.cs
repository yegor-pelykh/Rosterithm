using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record CompareVersionOption(Guid Id, int Number, string DisplayText);

public sealed partial class VersionCompareViewModel : ObservableObject
{
    private readonly DocumentWorkspace _workspace;
    private readonly LocalizationService _localization;
    private readonly VersionCompareContext _context;

    [ObservableProperty]
    private CompareVersionOption? _selectedLeft;

    [ObservableProperty]
    private CompareVersionOption? _selectedRight;

    [ObservableProperty]
    private string _compareText = string.Empty;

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

    public async Task InitializeAsync()
    {
        await RefreshAsync();
    }

    partial void OnSelectedLeftChanged(CompareVersionOption? value)
    {
        _ = RefreshSafeAsync();
    }

    partial void OnSelectedRightChanged(CompareVersionOption? value)
    {
        _ = RefreshSafeAsync();
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshSafeAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CompareText = UiErrorMapper.Describe(ex, _localization);
        }
    }

    private async Task RefreshAsync()
    {
        var left = SelectedLeft;
        var right = SelectedRight;
        if (left is null || right is null)
        {
            CompareText = string.Empty;
            return;
        }

        if (left.Id == right.Id)
        {
            CompareText = _localization["CompareSameVersion"];
            return;
        }

        var leftView = await _workspace.GetScheduleAsync(_context.PeriodId, left.Id);
        var rightView = await _workspace.GetScheduleAsync(_context.PeriodId, right.Id);
        if (leftView is null || rightView is null)
        {
            CompareText = _localization["CompareVersionMissing"];
            return;
        }

        var culture = _localization.Culture;
        var sb = new StringBuilder();
        sb.AppendLine(
            _localization.Format(
                "CompareHeaderFormat",
                PeriodTitle,
                _localization.Format(
                    "CompareSideFormat",
                    left.Number,
                    PeriodItemViewModel.VersionStatusText(SummaryOf(leftView, _context.Versions), _localization)
                ),
                _localization.Format(
                    "CompareSideFormat",
                    right.Number,
                    PeriodItemViewModel.VersionStatusText(SummaryOf(rightView, _context.Versions), _localization)
                )
            )
        );
        sb.AppendLine();

        var settingsChanged = false;
        sb.AppendLine(_localization["CompareSettingsTitle"]);
        if (JsonSerializer.Serialize(leftView.Config) != JsonSerializer.Serialize(rightView.Config))
        {
            settingsChanged = true;
            sb.AppendLine("  • " + _localization["CompareConfigChanged"]);
        }

        if (leftView.Parameters != rightView.Parameters)
        {
            settingsChanged = true;
            sb.AppendLine("  • " + _localization["CompareParametersChanged"]);
        }

        var rosterChanged = !RosterEquals(leftView.Roster, rightView.Roster);
        if (rosterChanged)
        {
            settingsChanged = true;
            sb.AppendLine("  • " + _localization["CompareRosterChanged"]);
        }

        if (!settingsChanged)
        {
            sb.AppendLine("  " + _localization["CompareNoSettingsChanges"]);
        }

        sb.AppendLine();
        sb.AppendLine(_localization["CompareAssignmentsTitle"]);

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

        var periodStart = ScheduleValidator.GetPeriodStart(leftView.Year, leftView.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(leftView.Year, leftView.Month).AddDays(-1);
        var differences = 0;
        foreach (var employeeId in order)
        {
            for (var date = periodStart; date <= periodEnd; date = date.AddDays(1))
            {
                leftView.Assignments.TryGetValue((employeeId, date), out var leftAssignment);
                rightView.Assignments.TryGetValue((employeeId, date), out var rightAssignment);
                if (Equals(leftAssignment, rightAssignment))
                {
                    continue;
                }

                differences++;
                sb.AppendLine(
                    "  "
                        + _localization.Format(
                            "CompareCellLineFormat",
                            names[employeeId],
                            ScheduleFormatting.FormatDate(date, culture),
                            CellText(leftAssignment, _localization),
                            CellText(rightAssignment, _localization)
                        )
                );
            }
        }

        if (differences == 0)
        {
            sb.AppendLine("  " + _localization["CompareNoAssignmentChanges"]);
        }

        CompareText = sb.ToString().TrimEnd();
    }

    private static VersionSummary SummaryOf(ScheduleVersionView view, IReadOnlyList<VersionSummary> versions)
    {
        return versions.FirstOrDefault(item => item.Id == view.VersionId)
            ?? new VersionSummary(
                view.VersionId,
                view.VersionNumber,
                view.Status,
                view.CreatedAtUtc,
                view.ApprovedAtUtc,
                view.ApprovedWithViolations,
                view.ApprovedConflictCount,
                view.IsProposal,
                view.CalculationReport is not null,
                view.ArchivedAtUtc,
                view.ArchivedReason
            );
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
        var end = start + duration;
        var endMinute = end % ScheduleTimeRules.MinutesPerDay;
        var nextDay = end >= ScheduleTimeRules.MinutesPerDay;
        var endText = endMinute == 0 && nextDay ? "24:00" : ScheduleFormatting.FormatTime(endMinute);
        var range = $"{ScheduleFormatting.FormatTime(start)}-{endText}";
        return nextDay ? $"{range} {localization["CellNextDaySuffix"]}" : range;
    }
}
