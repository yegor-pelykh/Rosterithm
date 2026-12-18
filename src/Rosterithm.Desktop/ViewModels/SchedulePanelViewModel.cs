using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class SchedulePanelViewModel : ObservableObject, IDisposable
{
    private readonly DocumentWorkspace _workspace;
    private readonly ScheduleCalculationService _calculationService;
    private readonly ScheduleContextService _contextService;
    private readonly IScheduleDialogService _scheduleDialogs;
    private readonly IEmployeeDialogService _employeeDialogs;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;
    private readonly AppThemeService _themeService;
    private readonly Action _onWorkspaceChanged;
    private readonly Action<string, object?[]> _setStatus;

    private ScheduleVersionView? _view;
    private SchedulePalette _palette;
    private bool _suppressPeriodSelection;
    private bool _suppressVersionSelection;
    private bool _isBusy;
    private CancellationTokenSource? _calculationCts;
    private IReadOnlyList<DayHeader> _dayHeaders = [];
    private string _contextHintText = string.Empty;

    [ObservableProperty]
    private PeriodItemViewModel? _selectedPeriod;

    [ObservableProperty]
    private VersionItemViewModel? _selectedVersion;

    [ObservableProperty]
    private string _employeesCountText = string.Empty;

    [ObservableProperty]
    private bool _isCalculating;

    public SchedulePanelViewModel(
        DocumentWorkspace workspace,
        ScheduleCalculationService calculationService,
        IScheduleDialogService scheduleDialogs,
        IEmployeeDialogService employeeDialogs,
        IUserDialogService dialogs,
        LocalizationService localization,
        AppThemeService themeService,
        Action onWorkspaceChanged,
        Action<string, object?[]> setStatus
    )
    {
        _workspace = workspace;
        _calculationService = calculationService;
        _contextService = new ScheduleContextService(workspace);
        _scheduleDialogs = scheduleDialogs;
        _employeeDialogs = employeeDialogs;
        _dialogs = dialogs;
        _localization = localization;
        _themeService = themeService;
        _palette = SchedulePalette.Create(themeService.CurrentAppearance);
        _onWorkspaceChanged = onWorkspaceChanged;
        _setStatus = setStatus;
        _localization.PropertyChanged += OnLocalizationPropertyChanged;
        _themeService.AppearanceChanged += OnAppearanceChanged;
    }

    public event EventHandler? LayoutChanged;

    public ObservableCollection<PeriodItemViewModel> Periods { get; } = [];

    public ObservableCollection<VersionItemViewModel> Versions { get; } = [];

    public ObservableCollection<ScheduleRowViewModel> Rows { get; } = [];

    public ObservableCollection<string> ConflictMessages { get; } = [];

    public IReadOnlyList<DayHeader> DayHeaders => _dayHeaders;

    public bool HasVersion => _view is not null;

    public bool HasNoVersion => _view is null;

    public bool IsDraft => _view?.Status == ScheduleVersionStatus.Draft;

    public bool IsApproved => _view?.Status == ScheduleVersionStatus.Approved;

    public bool IsArchived => _view?.Status == ScheduleVersionStatus.Archived;

    public bool IsNotBusy => !_isBusy;

    public bool CanEditDraft => !_isBusy && _view?.IsEditable == true;

    public bool CanCreateNewEdition =>
        !_isBusy
        && _view is { Status: ScheduleVersionStatus.Approved or ScheduleVersionStatus.Archived }
        && !_view.IsRejected;

    public bool CanShowReport => _view?.CalculationReport is not null;

    public bool HasVersionHint => !string.IsNullOrEmpty(VersionHintText);

    public bool HasContextHint => !string.IsNullOrEmpty(_contextHintText);

    public double CellFontSize => _themeService.CurrentAppearance.CellFontSize;

    public double RowHeight => _themeService.CurrentAppearance.RowHeight;

    public bool ShowPosition => _themeService.CurrentAppearance.ShowPosition;

    public string ContextHintText => _contextHintText;

    public string PeriodTitle =>
        _view is null
            ? string.Empty
            : ScheduleFormatting.FormatPeriodTitle(_view.Year, _view.Month, _localization.Culture);

    public string VersionSummaryText =>
        _view is null
            ? string.Empty
            : _localization.Format("VersionItemFormat", _view.VersionNumber, GetVersionStatusText(_view));

    public string VersionHintText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            if (_view.Status == ScheduleVersionStatus.Approved)
            {
                return _localization["VersionActiveEditHint"];
            }

            if (_view.Status == ScheduleVersionStatus.Archived)
            {
                return _localization[_view.IsRejected ? "VersionRejectedHint" : "VersionArchivedHint"];
            }

            return string.Empty;
        }
    }

    public string ConflictsHeader =>
        _view is null ? string.Empty : _localization.Format("ConflictsTitleFormat", _view.Conflicts.Count);

    public bool HasConflicts => _view is { Conflicts.Count: > 0 };

    public bool NoConflicts => _view is { Conflicts.Count: 0 };

    partial void OnIsCalculatingChanged(bool value)
    {
        RaiseViewState();
    }

    partial void OnSelectedPeriodChanged(PeriodItemViewModel? value)
    {
        if (_suppressPeriodSelection)
        {
            return;
        }

        _ = LoadSelectedPeriodSafeAsync(value);
    }

    partial void OnSelectedVersionChanged(VersionItemViewModel? value)
    {
        if (_suppressVersionSelection)
        {
            return;
        }

        _ = LoadSelectedVersionSafeAsync(value);
    }

    public Task LoadForDocumentAsync()
    {
        return RunBusyAsync(() => ReloadPeriodsAndSelectAsync(null, null));
    }

    public async Task RefreshAfterEmployeesChangedAsync()
    {
        await RunBusyAsync(async () =>
        {
            await LoadEmployeesAsync();
            _onWorkspaceChanged();
        });
    }

    public void Clear()
    {
        _view = null;
        _suppressPeriodSelection = true;
        _suppressVersionSelection = true;
        Periods.Clear();
        Versions.Clear();
        SelectedPeriod = null;
        SelectedVersion = null;
        _suppressPeriodSelection = false;
        _suppressVersionSelection = false;
        Rows.Clear();
        ConflictMessages.Clear();
        _dayHeaders = [];
        _contextHintText = string.Empty;
        EmployeesCountText = string.Empty;
        RaiseViewState();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _localization.PropertyChanged -= OnLocalizationPropertyChanged;
        _themeService.AppearanceChanged -= OnAppearanceChanged;
        _calculationCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanManageEmployees))]
    private Task ManageEmployeesAsync()
    {
        return RunBusyAsync(() =>
        {
            _employeeDialogs.ShowEmployees();
            return LoadEmployeesAndNotifyAsync();
        });
    }

    [RelayCommand(CanExecute = nameof(CanCreatePeriod))]
    private async Task CreatePeriodAsync()
    {
        var defaultYear = DateTime.Today.Year;
        var defaultMonth = DateTime.Today.Month;
        if (_view is not null)
        {
            var next = new DateOnly(_view.Year, _view.Month, 1).AddMonths(1);
            defaultYear = next.Year;
            defaultMonth = next.Month;
        }

        var request = _scheduleDialogs.ShowNewPeriod(defaultYear, defaultMonth);
        if (request is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var view = await _workspace.CreatePeriodAsync(request.Year, request.Month);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(view.PeriodId, view.VersionId);
            _setStatus(
                "PeriodCreatedStatus",
                [ScheduleFormatting.FormatPeriodTitle(view.Year, view.Month, _localization.Culture)]
            );
        });
    }

    [RelayCommand(CanExecute = nameof(CanGenerateFromText))]
    private async Task GenerateFromTextAsync()
    {
        var defaultYear = DateTime.Today.Year;
        var defaultMonth = DateTime.Today.Month;
        if (_view is not null)
        {
            var next = new DateOnly(_view.Year, _view.Month, 1).AddMonths(1);
            defaultYear = next.Year;
            defaultMonth = next.Month;
        }

        var outcome = _scheduleDialogs.ShowAiGeneration(defaultYear, defaultMonth);
        if (outcome is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(outcome.PeriodId, outcome.VersionId);
            _setStatus(outcome.ProposalCreated ? "StatusAiScheduleCreated" : "StatusAiScheduleDraftOnly", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditText))]
    private async Task EditTextAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        var outcome = _scheduleDialogs.ShowAiCommand(view.PeriodId, view.VersionId);
        if (outcome is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(outcome.PeriodId, outcome.VersionId);
            if (outcome.CalculationStatus is OptimizationStatus status)
            {
                _setStatus(
                    status switch
                    {
                        OptimizationStatus.Optimal => "StatusCalculationOptimal",
                        OptimizationStatus.Feasible => "StatusCalculationFeasible",
                        OptimizationStatus.Infeasible => "StatusCalculationInfeasible",
                        OptimizationStatus.Unknown => "StatusCalculationUnknown",
                        OptimizationStatus.Cancelled => "StatusCalculationCancelled",
                        _ => "StatusCalculationError",
                    },
                    []
                );
            }
            else
            {
                _setStatus("StatusCommandAssignmentsAppliedFormat", [outcome.AppliedAssignmentEdits]);
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditPlanningCommand))]
    private async Task EditPlanningAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        var config = _scheduleDialogs.ShowPlanningSettings(view.Year, view.Month, view.Config, view.Roster);
        if (config is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.SavePlanningConfigAsync(view.VersionId, config);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
            _setStatus("StatusPlanningSaved", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanCalculateCommand))]
    private async Task CalculateAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        var rosterIds = view.Roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(view.Config, rosterIds, out var configError))
        {
            _dialogs.ShowError(ScheduleReportFormatter.PlanningErrorText(configError, _localization));
            return;
        }

        var (context, contextText) = await BuildContextAsync(view);
        if (
            !_dialogs.Confirm(
                _localization["CalculationContextTitle"],
                contextText,
                _localization["ButtonContinue"],
                _localization["ButtonCancel"]
            )
        )
        {
            return;
        }

        await RunCalculationAsync(view, view.Config, null, context, "StatusCalculationStarted");
    }

    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private async Task RegenerateAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        var rosterIds = view.Roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(view.Config, rosterIds, out var configError))
        {
            _dialogs.ShowError(ScheduleReportFormatter.PlanningErrorText(configError, _localization));
            return;
        }

        var (context, contextText) = await BuildContextAsync(view);
        var lastDay = ScheduleValidator.GetDaysInPeriod(view.Year, view.Month);
        var request = _scheduleDialogs.ShowRegeneration(
            new RegenerationDialogContext(
                view.Year,
                view.Month,
                view.Roster,
                contextText,
                1,
                lastDay,
                view.Roster.Select(employee => employee.EmployeeId).ToArray()
            )
        );
        if (request is null)
        {
            return;
        }

        var area = request.ToArea(view.Year, view.Month);
        if (!request.FullMonth && RegenerationAreaService.IsWholePeriod(view, area))
        {
            if (
                !_dialogs.Confirm(
                    _localization["FullRegenerationConfirmTitle"],
                    _localization["FullRegenerationConfirmMessage"],
                    _localization["ButtonRegenerate"],
                    _localization["ButtonCancel"]
                )
            )
            {
                return;
            }
        }

        var conflicts = RegenerationAreaService.FindBoundaryConflicts(view, area);
        if (conflicts.Count > 0)
        {
            var expanded = RegenerationAreaService.ExpandForBoundaryConflicts(view, area);
            var names = view.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);
            var lines = conflicts.Select(conflict =>
                _localization.Format(
                    "BoundaryConflictLineFormat",
                    names.GetValueOrDefault(conflict.EmployeeId, conflict.EmployeeId.ToString("D")),
                    ScheduleFormatting.FormatDate(conflict.Date, _localization.Culture),
                    ScheduleFormatting.FormatTime(conflict.EndMinuteAfterMidnight)
                )
            );
            var message = _localization.Format(
                "BoundaryConflictMessageFormat",
                string.Join(Environment.NewLine, lines),
                AiFormatter.FormatArea(expanded, view.Year, view.Month, view.Roster, _localization)
            );
            if (
                !_dialogs.Confirm(
                    _localization["BoundaryConflictTitle"],
                    message,
                    _localization["ButtonExpandArea"],
                    _localization["ButtonCancel"]
                )
            )
            {
                return;
            }

            area = expanded;
        }

        await RunCalculationAsync(view, view.Config, area, context, "StatusRecalculationStarted");
    }

    [RelayCommand(CanExecute = nameof(CanShowDescription))]
    private async Task ShowDescriptionAsync()
    {
        var view = _view;
        if (view is null)
        {
            return;
        }

        var outcome = _scheduleDialogs.ShowScheduleDescription(
            new ScheduleDescriptionDialogContext(
                view.PeriodId,
                view.VersionId,
                view.Year,
                view.Month,
                view.VersionNumber
            )
        );
        if (outcome?.DescriptionSaved == true)
        {
            await RunBusyAsync(async () =>
            {
                _onWorkspaceChanged();
                _setStatus("StatusDescriptionSavedInDocument", []);
                await Task.CompletedTask;
            });
        }
    }

    [RelayCommand(CanExecute = nameof(CanShowVersionCompare))]
    private void ShowVersionCompare()
    {
        var period = SelectedPeriod;
        if (period is null || period.Versions.Count < 2)
        {
            return;
        }

        _scheduleDialogs.ShowVersionCompare(
            new VersionCompareContext(
                period.Id,
                period.Year,
                period.Month,
                period.Versions,
                _view?.VersionId ?? SelectedVersion?.Id
            )
        );
    }

    [RelayCommand(CanExecute = nameof(CanCalculateCommand))]
    private void CancelCalculation()
    {
        _calculationCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanShowReportCommand))]
    private void ShowReport()
    {
        var view = _view;
        if (view?.CalculationReport is null)
        {
            return;
        }

        _dialogs.ShowInformation(
            _localization["CalculationReportTitle"],
            ScheduleReportFormatter.FormatReport(view.CalculationReport, view.Roster, _localization)
        );
    }

    [RelayCommand(CanExecute = nameof(CanEditDraftCommand))]
    private async Task EditPeriodSettingsAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        var employees = await LoadEmployeesAsync();
        var withAssignments = view.Assignments.Keys.Select(key => key.EmployeeId).ToHashSet();
        var context = new PeriodSettingsContext(
            view.VersionId,
            view.Year,
            view.Month,
            view.Parameters,
            view.Roster,
            employees,
            withAssignments
        );
        var result = _scheduleDialogs.ShowPeriodSettings(context);
        if (result is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.UpdateDraftSettingsAsync(
                view.VersionId,
                result.Parameters,
                result.RosterEdit
            );
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
            _setStatus("SettingsUpdatedStatus", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanApproveCommand))]
    private async Task ApproveAsync()
    {
        var view = _view;
        if (view is null || view.Status != ScheduleVersionStatus.Draft)
        {
            return;
        }

        var conflictCount = view.Conflicts.Count;
        var message =
            conflictCount > 0
                ? _localization.Format("ApproveWithViolationsMessageFormat", conflictCount)
                : _localization["ApproveConfirmMessage"];
        var confirmed = _dialogs.Confirm(
            _localization["ApproveTitle"],
            message,
            _localization["ButtonApprove"],
            _localization["ButtonCancel"]
        );
        if (!confirmed)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var approved = await _workspace.ApproveVersionAsync(view.VersionId, conflictCount > 0);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(approved.PeriodId, approved.VersionId);
            _setStatus("ApproveSuccessStatus", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanRejectCommand))]
    private async Task RejectAsync()
    {
        var view = _view;
        if (view is null || view.Status != ScheduleVersionStatus.Draft)
        {
            return;
        }

        if (
            !_dialogs.Confirm(
                _localization["RejectVersionTitle"],
                _localization["RejectVersionMessage"],
                _localization["ButtonReject"],
                _localization["ButtonCancel"]
            )
        )
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var rejected = await _workspace.RejectVersionAsync(view.VersionId);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(rejected.PeriodId, null);
            _setStatus("StatusVersionRejected", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanRestoreCommand))]
    private async Task RestoreAsync()
    {
        var view = _view;
        if (view is null || !view.IsArchived || view.IsRejected)
        {
            return;
        }

        if (
            !_dialogs.Confirm(
                _localization["RestoreVersionTitle"],
                _localization.Format("RestoreVersionMessageFormat", view.VersionNumber),
                _localization["ButtonRestore"],
                _localization["ButtonCancel"]
            )
        )
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var restored = await _workspace.RestoreVersionAsActiveAsync(view.VersionId);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(restored.PeriodId, restored.VersionId);
            _setStatus("StatusVersionRestored", []);
        });
    }

    [RelayCommand(CanExecute = nameof(CanCreateNewEditionCommand))]
    private async Task CreateNewEditionAsync()
    {
        var view = _view;
        if (view is null || view.Status == ScheduleVersionStatus.Draft || view.IsRejected)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var draft = await _workspace.CreateDraftFromVersionAsync(view.VersionId);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(draft.PeriodId, draft.VersionId);
            _setStatus("DraftCreatedStatus", []);
        });
    }

    [RelayCommand]
    private async Task EditCellAsync(DayCellViewModel? cell)
    {
        if (cell is null)
        {
            return;
        }

        var view = _view;
        if (view is null || !view.IsEditable)
        {
            _setStatus(view?.IsArchived == true ? "VersionArchivedStatus" : "VersionReadOnlyStatus", []);
            return;
        }

        var result = _scheduleDialogs.ShowAssignment(
            new AssignmentEditContext(cell.EmployeeId, cell.EmployeeDisplayName, cell.Date, cell.Assignment)
        );
        if (!result.Saved)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.SetAssignmentAsync(
                view.VersionId,
                cell.EmployeeId,
                cell.Date,
                result.Assignment
            );
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
        });
    }

    private async Task<(ScheduleContext Context, string Text)> BuildContextAsync(ScheduleVersionView view)
    {
        var context = await _contextService.BuildAsync(view.Year, view.Month, view.Roster);
        var text =
            context.HasSource
            && context.SourceYear is int sourceYear
            && context.SourceMonth is int sourceMonth
            && context.SourceVersionNumber is int number
                ? _localization.Format(
                    "CalculationContextWithSourceFormat",
                    ScheduleFormatting.FormatPeriodTitle(sourceYear, sourceMonth, _localization.Culture),
                    number
                )
                : _localization["CalculationContextEmptyMessage"];
        return (context, text);
    }

    private async Task RunCalculationAsync(
        ScheduleVersionView source,
        PlanningConfig config,
        RegenerationArea? area,
        ScheduleContext context,
        string startedStatusKey
    )
    {
        await RunBusyAsync(async () =>
        {
            using var cts = new CancellationTokenSource();
            _calculationCts = cts;
            IsCalculating = true;
            _setStatus(startedStatusKey, []);
            try
            {
                var result = await _calculationService.CalculateAsync(source, config, cts.Token, area, context);
                _onWorkspaceChanged();
                if (result.Version is not null)
                {
                    await ReloadPeriodsAndSelectAsync(result.Version.PeriodId, result.Version.VersionId);
                }

                _setStatus(CalculationStatusKey(result.Status), []);
                if (result.Status == OptimizationStatus.Cancelled)
                {
                    return;
                }

                if (result.Status == OptimizationStatus.Error && result.VerificationFindings.Count > 0)
                {
                    _dialogs.ShowError(
                        _localization.Format("VerificationFailedFormat", result.VerificationFindings.Count)
                    );
                }
                else
                {
                    _dialogs.ShowInformation(
                        _localization["CalculationReportTitle"],
                        ScheduleReportFormatter.FormatReport(result.Report, source.Roster, _localization)
                    );
                }
            }
            catch (OperationCanceledException)
            {
                _setStatus("StatusCalculationCancelled", []);
            }
            finally
            {
                _calculationCts = null;
                IsCalculating = false;
            }
        });
    }

    private static string CalculationStatusKey(OptimizationStatus status) =>
        status switch
        {
            OptimizationStatus.Optimal => "StatusCalculationOptimal",
            OptimizationStatus.Feasible => "StatusCalculationFeasible",
            OptimizationStatus.Infeasible => "StatusCalculationInfeasible",
            OptimizationStatus.Unknown => "StatusCalculationUnknown",
            OptimizationStatus.Cancelled => "StatusCalculationCancelled",
            _ => "StatusCalculationError",
        };

    private async Task LoadSelectedPeriodSafeAsync(PeriodItemViewModel? item)
    {
        await RunBusyAsync(async () =>
        {
            _suppressVersionSelection = true;
            PopulateVersions(item);
            var targetVersion = Versions.FirstOrDefault(version => version.Status == ScheduleVersionStatus.Approved)
                ?? Versions.FirstOrDefault();
            SelectedVersion = targetVersion;
            _suppressVersionSelection = false;

            if (item is null || targetVersion is null)
            {
                ApplyVersion(null);
                return;
            }

            var view = await _workspace.GetScheduleAsync(item.Id, targetVersion.Id);
            ApplyVersion(view);
        });
    }

    private async Task LoadSelectedVersionSafeAsync(VersionItemViewModel? item)
    {
        var period = SelectedPeriod;
        if (period is null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            if (item is null)
            {
                ApplyVersion(null);
                return;
            }

            var view = await _workspace.GetScheduleAsync(period.Id, item.Id);
            ApplyVersion(view);
        });
    }

    private async Task ReloadPeriodsAndSelectAsync(Guid? periodId, Guid? versionId)
    {
        var periods = await _workspace.GetPeriodsAsync();
        var employees = await _workspace.GetEmployeesAsync(includeArchived: true);
        UpdateEmployeesCount(employees);

        _suppressPeriodSelection = true;
        _suppressVersionSelection = true;
        try
        {
            Periods.Clear();
            foreach (var period in periods)
            {
                Periods.Add(new PeriodItemViewModel(period, _localization));
            }

            var targetPeriod = Periods.FirstOrDefault(period => period.Id == periodId) ?? Periods.FirstOrDefault();
            SelectedPeriod = targetPeriod;

            Versions.Clear();
            if (targetPeriod is not null)
            {
                foreach (var version in targetPeriod.Versions)
                {
                    Versions.Add(new VersionItemViewModel(version, _localization));
                }
            }

            VersionItemViewModel? targetVersion = null;
            if (versionId is Guid requestedVersion)
            {
                targetVersion = Versions.FirstOrDefault(version => version.Id == requestedVersion);
            }

            targetVersion ??= Versions.FirstOrDefault(version => version.Status == ScheduleVersionStatus.Approved)
                ?? Versions.FirstOrDefault();
            SelectedVersion = targetVersion;
        }
        finally
        {
            _suppressPeriodSelection = false;
            _suppressVersionSelection = false;
        }

        ScheduleVersionView? view = null;
        if (SelectedPeriod is not null && SelectedVersion is not null)
        {
            view = await _workspace.GetScheduleAsync(SelectedPeriod.Id, SelectedVersion.Id);
        }

        ApplyVersion(view);
    }

    private async Task LoadEmployeesAndNotifyAsync()
    {
        await LoadEmployeesAsync();
        _onWorkspaceChanged();
    }

    private async Task<IReadOnlyList<Employee>> LoadEmployeesAsync()
    {
        var employees = await _workspace.GetEmployeesAsync(includeArchived: true);
        UpdateEmployeesCount(employees);
        return employees;
    }

    private void UpdateEmployeesCount(IReadOnlyList<Employee> employees)
    {
        EmployeesCountText = _localization.Format(
            "EmployeesCountFormat",
            employees.Count(employee => !employee.IsArchived)
        );
    }

    private void PopulateVersions(PeriodItemViewModel? period)
    {
        Versions.Clear();
        if (period is null)
        {
            return;
        }

        foreach (var version in period.Versions)
        {
            Versions.Add(new VersionItemViewModel(version, _localization));
        }
    }

    private void ApplyVersion(ScheduleVersionView? view)
    {
        _view = view;
        Rows.Clear();
        ConflictMessages.Clear();
        _dayHeaders = [];

        if (view is not null)
        {
            var culture = _localization.Culture;
            var days = ScheduleValidator.GetDaysInPeriod(view.Year, view.Month);
            var headers = new List<DayHeader>(days);
            for (var day = 1; day <= days; day++)
            {
                var date = new DateOnly(view.Year, view.Month, day);
                var weekday = date.ToString("ddd", culture);
                headers.Add(new DayHeader(day, weekday, date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday));
            }

            _dayHeaders = headers;

            var conflictsByCell = view
                .Conflicts.GroupBy(conflict => (conflict.EmployeeId, conflict.Date))
                .ToDictionary(group => group.Key, group => (IReadOnlyList<ScheduleConflict>)group.ToList());
            var employeesById = view.Roster.ToDictionary(employee => employee.EmployeeId);

            foreach (var conflict in view.Conflicts)
            {
                employeesById.TryGetValue(conflict.EmployeeId, out var employee);
                ConflictMessages.Add(
                    ScheduleFormatting.LocalizeConflict(conflict, employee?.DisplayName, _localization)
                );
            }

            foreach (var employee in view.Roster.OrderBy(e => e.SortOrder).ThenBy(e => e.EmployeeId))
            {
                var cells = new List<DayCellViewModel>(days);
                for (var day = 1; day <= days; day++)
                {
                    var date = new DateOnly(view.Year, view.Month, day);
                    view.Assignments.TryGetValue((employee.EmployeeId, date), out var assignment);
                    conflictsByCell.TryGetValue((employee.EmployeeId, date), out var cellConflicts);
                    cells.Add(
                        new DayCellViewModel(
                            employee.EmployeeId,
                            employee.DisplayName,
                            date,
                            assignment,
                            cellConflicts ?? [],
                            _localization,
                            date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                            _palette,
                            _themeService.CurrentAppearance.CellFontSize
                        )
                    );
                }

                var metrics = view.Metrics.TryGetValue(employee.EmployeeId, out var value)
                    ? value
                    : new EmployeeScheduleMetrics(0, 0, 0);
                var summary = _localization.Format(
                    "EmployeeSummaryFormat",
                    ScheduleFormatting.FormatDuration(metrics.WorkMinutesInPeriod, _localization),
                    metrics.ShiftCount,
                    ScheduleFormatting.FormatDuration(metrics.NightMinutesInPeriod, _localization)
                );
                Rows.Add(
                    new ScheduleRowViewModel(
                        employee.EmployeeId,
                        employee.DisplayName,
                        employee.Position,
                        summary,
                        cells,
                        EditCellCommand,
                        view.IsEditable
                    )
                );
            }

            _contextHintText = BuildContextHint(view);
        }
        else
        {
            _contextHintText = string.Empty;
        }

        RaiseViewState();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private string BuildContextHint(ScheduleVersionView view)
    {
        if (
            view.ContextVersionId is Guid
            && view.ContextSourceYear is int year
            && view.ContextSourceMonth is int month
            && view.ContextSourceVersionNumber is int number
        )
        {
            var period = ScheduleFormatting.FormatPeriodTitle(year, month, _localization.Culture);
            return view.IsContextStale
                ? _localization.Format("ContextStaleFormat", period, number)
                : _localization.Format("ContextAppliedFormat", period, number);
        }

        return view.CalculationReport is not null ? _localization["ContextEmptyAfterCalculation"] : string.Empty;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        RaiseViewState();
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(ex);
        }
        finally
        {
            _isBusy = false;
            RaiseViewState();
        }
    }

    private void RaiseViewState()
    {
        OnPropertyChanged(nameof(HasVersion));
        OnPropertyChanged(nameof(HasNoVersion));
        OnPropertyChanged(nameof(IsDraft));
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(IsArchived));
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(CanEditDraft));
        OnPropertyChanged(nameof(CanCreateNewEdition));
        OnPropertyChanged(nameof(CanShowReport));
        OnPropertyChanged(nameof(PeriodTitle));
        OnPropertyChanged(nameof(VersionSummaryText));
        OnPropertyChanged(nameof(VersionHintText));
        OnPropertyChanged(nameof(HasVersionHint));
        OnPropertyChanged(nameof(ContextHintText));
        OnPropertyChanged(nameof(HasContextHint));
        OnPropertyChanged(nameof(CellFontSize));
        OnPropertyChanged(nameof(RowHeight));
        OnPropertyChanged(nameof(ShowPosition));
        OnPropertyChanged(nameof(ConflictsHeader));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(NoConflicts));
        ManageEmployeesCommand.NotifyCanExecuteChanged();
        CreatePeriodCommand.NotifyCanExecuteChanged();
        EditPeriodSettingsCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        CreateNewEditionCommand.NotifyCanExecuteChanged();
        EditPlanningCommand.NotifyCanExecuteChanged();
        GenerateFromTextCommand.NotifyCanExecuteChanged();
        EditTextCommand.NotifyCanExecuteChanged();
        CalculateCommand.NotifyCanExecuteChanged();
        RegenerateCommand.NotifyCanExecuteChanged();
        CancelCalculationCommand.NotifyCanExecuteChanged();
        ShowReportCommand.NotifyCanExecuteChanged();
        ShowVersionCompareCommand.NotifyCanExecuteChanged();
        ShowDescriptionCommand.NotifyCanExecuteChanged();
    }

    private bool CanManageEmployees() => !_isBusy;

    private bool CanCreatePeriod() => !_isBusy;

    private bool CanGenerateFromText() => !_isBusy && _workspace.HasDocument;

    private bool CanEditText() => !_isBusy && _view?.IsEditable == true;

    private bool CanEditDraftCommand() => !_isBusy && _view?.IsEditable == true;

    private bool CanEditPlanningCommand() => CanEditDraftCommand();

    private bool CanApproveCommand() => !_isBusy && _view?.Status == ScheduleVersionStatus.Draft;

    private bool CanRejectCommand() => !_isBusy && _view?.Status == ScheduleVersionStatus.Draft;

    private bool CanRestoreCommand() =>
        !_isBusy && _view is { Status: ScheduleVersionStatus.Archived, IsRejected: false };

    private bool CanCalculateCommand() => CanEditDraftCommand();

    private bool CanRegenerate() => CanEditDraftCommand();

    private bool CanCancelCalculationCommand() => IsCalculating;

    private bool CanShowReportCommand() => _view?.CalculationReport is not null;

    private bool CanShowVersionCompare() => !_isBusy && SelectedPeriod is { Versions.Count: > 1 };

    private bool CanShowDescription() => !_isBusy && _view is not null && _workspace.HasDocument;

    private bool CanCreateNewEditionCommand() =>
        !_isBusy
        && _view is { Status: ScheduleVersionStatus.Approved or ScheduleVersionStatus.Archived }
        && !_view.IsRejected;

    private string GetVersionStatusText(ScheduleVersionView view)
    {
        if (view.Status == ScheduleVersionStatus.Draft)
        {
            return _localization[view.IsProposal ? "PeriodStatusProposal" : "PeriodStatusDraft"];
        }

        if (view.Status == ScheduleVersionStatus.Approved)
        {
            return view.ApprovedWithViolations
                ? _localization.Format("PeriodStatusApprovedWithViolationsFormat", view.ApprovedConflictCount)
                : _localization["PeriodStatusApproved"];
        }

        return _localization[view.IsRejected ? "PeriodStatusRejected" : "PeriodStatusArchivedRevision"];
    }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        _palette = SchedulePalette.Create(_themeService.CurrentAppearance);
        if (_view is not null)
        {
            ApplyVersion(_view);
        }
        else
        {
            RaiseViewState();
        }
    }

    private void OnLocalizationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "Item[]" or nameof(LocalizationService.Culture) or "" or null)
        {
            RaiseViewState();
            if (_workspace.HasDocument && !_isBusy)
            {
                var periodId = _view?.PeriodId ?? SelectedPeriod?.Id;
                var versionId = _view?.VersionId ?? SelectedVersion?.Id;
                _ = RunBusyAsync(() => ReloadPeriodsAndSelectAsync(periodId, versionId));
            }
        }
    }

    private void ShowError(Exception exception)
    {
        _dialogs.ShowError(UiErrorMapper.Describe(exception, _localization));
    }
}
