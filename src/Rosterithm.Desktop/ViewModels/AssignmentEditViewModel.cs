using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record AssignmentStatusOption(AssignmentStatus? Status, string DisplayName);

public sealed record StartTimeOption(int Minute, string DisplayText);

public sealed record ShiftDurationOption(int Minutes, string DisplayText);

public sealed partial class AssignmentEditViewModel : ObservableObject
{
    private readonly LocalizationService _localization;

    public AssignmentEditViewModel(AssignmentEditContext context, LocalizationService localization)
    {
        _localization = localization;
        EmployeeDisplayName = context.EmployeeDisplayName;
        DateText = ScheduleFormatting.FormatDate(context.Date, localization.Culture);
        StatusOptions =
        [
            new AssignmentStatusOption(null, localization["AssignmentNone"]),
            new AssignmentStatusOption(AssignmentStatus.Work, localization["StatusWork"]),
            new AssignmentStatusOption(AssignmentStatus.DayOff, localization["StatusDayOff"]),
            new AssignmentStatusOption(AssignmentStatus.Vacation, localization["StatusVacation"]),
            new AssignmentStatusOption(AssignmentStatus.SickLeave, localization["StatusSickLeave"]),
        ];
        StartOptions = Enumerable
            .Range(0, ScheduleTimeRules.MinutesPerDay / ScheduleTimeRules.StepMinutes)
            .Select(index => index * ScheduleTimeRules.StepMinutes)
            .Select(minute => new StartTimeOption(minute, ScheduleFormatting.FormatTime(minute)))
            .ToArray();
        DurationOptions = Enumerable
            .Range(1, ScheduleTimeRules.TechnicalMaxShiftMinutes / ScheduleTimeRules.StepMinutes)
            .Select(index => index * ScheduleTimeRules.StepMinutes)
            .Select(minutes => new ShiftDurationOption(
                minutes,
                ScheduleFormatting.FormatDuration(minutes, localization)
            ))
            .ToArray();

        var assignment = context.Assignment;
        SelectedStatus = StatusOptions.FirstOrDefault(option => option.Status == assignment?.Status)
            ?? StatusOptions[0];
        SelectedStart = StartOptions.FirstOrDefault(option => option.Minute == (assignment?.StartMinute ?? 9 * 60))
            ?? StartOptions[0];
        SelectedDuration = DurationOptions.FirstOrDefault(option =>
            option.Minutes == (assignment?.DurationMinutes ?? 8 * 60)
        )
            ?? DurationOptions.FirstOrDefault(option => option.Minutes == 8 * 60)
            ?? DurationOptions[0];
    }

    public event EventHandler? CloseRequested;

    public string EmployeeDisplayName { get; }

    public string DateText { get; }

    public IReadOnlyList<AssignmentStatusOption> StatusOptions { get; }

    public IReadOnlyList<StartTimeOption> StartOptions { get; }

    public IReadOnlyList<ShiftDurationOption> DurationOptions { get; }

    [ObservableProperty]
    private AssignmentStatusOption _selectedStatus = null!;

    [ObservableProperty]
    private StartTimeOption _selectedStart = null!;

    [ObservableProperty]
    private ShiftDurationOption _selectedDuration = null!;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    public bool IsWorkSelected => SelectedStatus.Status == AssignmentStatus.Work;

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    public string EndText
    {
        get
        {
            if (!IsWorkSelected)
            {
                return string.Empty;
            }

            var endAbsolute = SelectedStart.Minute + SelectedDuration.Minutes;
            var endMinute = endAbsolute % ScheduleTimeRules.MinutesPerDay;
            var time = ScheduleFormatting.FormatTime(endMinute);
            return endAbsolute >= ScheduleTimeRules.MinutesPerDay
                ? _localization.Format("EndNextDayFormat", time)
                : time;
        }
    }

    public AssignmentEditResult Result { get; private set; } = new(false, null);

    partial void OnSelectedStatusChanged(AssignmentStatusOption value)
    {
        ValidationMessage = string.Empty;
        OnPropertyChanged(nameof(IsWorkSelected));
        OnPropertyChanged(nameof(EndText));
    }

    partial void OnSelectedStartChanged(StartTimeOption value)
    {
        OnPropertyChanged(nameof(EndText));
    }

    partial void OnSelectedDurationChanged(ShiftDurationOption value)
    {
        OnPropertyChanged(nameof(EndText));
    }

    partial void OnValidationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasValidationMessage));
    }

    [RelayCommand]
    private void Save()
    {
        ScheduleAssignment? assignment;
        if (SelectedStatus.Status is null)
        {
            assignment = null;
        }
        else if (SelectedStatus.Status == AssignmentStatus.Work)
        {
            assignment = ScheduleAssignment.Work(SelectedStart.Minute, SelectedDuration.Minutes);
        }
        else
        {
            assignment = ScheduleAssignment.NonWorking(SelectedStatus.Status.Value);
        }

        if (!ScheduleTimeRules.IsValidAssignment(assignment))
        {
            ValidationMessage = _localization["ErrorInvalidAssignmentInput"];
            return;
        }

        Result = new AssignmentEditResult(true, assignment);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = new AssignmentEditResult(false, null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
