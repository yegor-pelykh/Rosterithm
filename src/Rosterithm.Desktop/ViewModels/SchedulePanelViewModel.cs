using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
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
    private bool _hasPendingSelectionLoad;
    private bool _pendingPeriodChanged;
    private PeriodItemViewModel? _pendingPeriod;
    private VersionItemViewModel? _pendingVersion;
    private int _selectionLoadGeneration;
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

    public bool HasPeriods => Periods.Count > 0;

    public bool IsDraft => _view?.Status == ScheduleVersionStatus.Draft;

    public bool IsApproved => _view?.Status == ScheduleVersionStatus.Approved;

    public bool IsArchived => _view?.Status == ScheduleVersionStatus.Archived;

    public bool IsNotBusy => !_isBusy;

    public bool IsBusy => _isBusy;

    public bool IsEditableVersion => _view?.IsEditable == true;

    public bool IsRejectedVersion => _view?.IsRejected == true;

    public bool IsArchivedNotRejected => _view is { Status: ScheduleVersionStatus.Archived, IsRejected: false };

    public bool HasCalculationReport => _view?.CalculationReport is not null;

    public bool HasMultipleVersions => (SelectedPeriod?.Versions.Count ?? Versions.Count) > 1;

    public bool IsPlanningConfigured => _view?.Config?.Demand?.IsConfigured == true;

    public bool IsContextStale => _view?.IsContextStale == true;

    public bool HasNewGraphBlock => HasVersion;

    public bool ShowPeopleGroup => HasVersion && IsEditableVersion;

    public bool ShowCalculationGroup => HasVersion && (IsEditableVersion || ShowReportButton);

    public bool ShowCalculateButton => HasVersion && IsEditableVersion;

    public bool ShowEditGroup => HasVersion && (IsEditableVersion || IsArchivedNotRejected);

    public bool ShowEditTextButton => IsEditableVersion;

    public bool ShowClearAssignmentsButton => HasVersion && IsEditableVersion;

    public bool ShowCreateNewEditionButton =>
        _view is { Status: ScheduleVersionStatus.Approved or ScheduleVersionStatus.Archived } && !_view.IsRejected;

    public bool ShowApproveButton => IsDraft;

    public bool ShowRejectButton => IsDraft;

    public bool ShowRestoreButton => IsArchivedNotRejected;

    public bool ShowReportButton => HasCalculationReport;

    public bool ShowCompareButton => HasMultipleVersions;

    public bool ShowDescriptionButton => HasVersion;

    public bool ShowExportButton => HasVersion;

    public bool ShowCancelCalculationButton => IsCalculating;

    public bool IsApprovePrimary => IsDraft && !_isBusy;

    public bool IsRestorePrimary => IsArchivedNotRejected && !_isBusy;

    public bool CanEditDraft => !_isBusy && _view?.IsEditable == true;

    public bool CanCreateNewEdition =>
        !_isBusy
        && _view is { Status: ScheduleVersionStatus.Approved or ScheduleVersionStatus.Archived }
        && !_view.IsRejected;

    public bool CanShowReport => !_isBusy && HasCalculationReport;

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

    public string VersionStatusText => _view is null ? string.Empty : GetVersionStatusText(_view);

    public string ModeTitleText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            return _localization[
                _view.Status switch
                {
                    ScheduleVersionStatus.Draft => "ModeCreationTitle",
                    ScheduleVersionStatus.Approved => "ModeActiveEditTitle",
                    _ => "ModeViewTitle",
                }
            ];
        }
    }

    public string ModeDescriptionText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            return _localization[
                _view.Status switch
                {
                    ScheduleVersionStatus.Draft => "ModeCreationDescription",
                    ScheduleVersionStatus.Approved => "ModeActiveEditDescription",
                    _ => "ModeViewDescription",
                }
            ];
        }
    }

    public string VersionExplanationText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            return _localization[
                _view.Status switch
                {
                    ScheduleVersionStatus.Draft when _view.CalculationReport is not null =>
                        "VersionDraftWithReportExplanation",
                    ScheduleVersionStatus.Draft => "VersionDraftExplanation",
                    ScheduleVersionStatus.Approved => "VersionApprovedExplanation",
                    _ when _view.IsRejected => "VersionRejectedExplanation",
                    _ => "VersionArchivedExplanation",
                }
            ];
        }
    }

    public string NextStepText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            if (_isBusy)
            {
                return _localization[IsCalculating ? "NextStepCalculating" : "NextStepBusy"];
            }

            if (_view.Status == ScheduleVersionStatus.Draft)
            {
                if (_view.CalculationReport is not null)
                {
                    return _localization["NextStepDraftCalculated"];
                }

                return _localization[IsPlanningConfigured ? "NextStepDraftReady" : "NextStepDraftNotReady"];
            }

            if (_view.Status == ScheduleVersionStatus.Approved)
            {
                return _localization["NextStepApproved"];
            }

            return _localization[_view.IsRejected ? "NextStepRejected" : "NextStepArchived"];
        }
    }

    public string VersionStatusExplanationText =>
        _view is null
            ? string.Empty
            : _localization.Format("VersionStatusExplanationFormat", VersionExplanationText, ModeDescriptionText);

    public string PlanningReadinessText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            return _localization[IsPlanningConfigured ? "PlanningReadinessReady" : "PlanningReadinessMissing"];
        }
    }

    public GridLength PeopleGroupColumnWidth =>
        ShowPeopleGroup ? new GridLength(1.1, GridUnitType.Star) : new GridLength(0);

    public GridLength PeopleSeparatorColumnWidth =>
        ShowPeopleGroup ? new GridLength(AppMetrics.ScheduleGroupSeparatorWidth) : new GridLength(0);

    public GridLength CalculationGroupColumnWidth =>
        ShowCalculationGroup ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

    public GridLength CalculationSeparatorColumnWidth =>
        ShowCalculationGroup ? new GridLength(AppMetrics.ScheduleGroupSeparatorWidth) : new GridLength(0);

    public GridLength EditGroupColumnWidth => ShowEditGroup ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

    public GridLength EditSeparatorColumnWidth =>
        ShowEditGroup ? new GridLength(AppMetrics.ScheduleGroupSeparatorWidth) : new GridLength(0);

    public GridLength ReviewGroupColumnWidth =>
        HasVersion ? new GridLength(1.35, GridUnitType.Star) : new GridLength(0);

    public string CalculationHintText
    {
        get
        {
            if (!HasVersion)
            {
                return string.Empty;
            }

            if (!IsEditableVersion)
            {
                return _localization["GroupCalculationReportHint"];
            }

            return _localization[
                _view?.Status == ScheduleVersionStatus.Approved ? "GroupCalculationHint" : "GroupCalculationDraftHint"
            ];
        }
    }

    public string CalculateButtonToolTip =>
        _view is null ? string.Empty
        : IsPlanningConfigured ? _localization["ButtonCalculateGraph"]
        : _localization["ButtonCalculateGraph"] + Environment.NewLine + _localization["CalculateDisabledToolTip"];

    public string EditGroupHintText
    {
        get
        {
            if (_view is null)
            {
                return string.Empty;
            }

            return _localization[IsEditableVersion ? "EditGroupEditableHint" : "EditGroupArchivedHint"];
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
        RaiseViewState();
        if (_suppressPeriodSelection)
        {
            return;
        }

        _pendingPeriodChanged = true;
        _pendingPeriod = value;
        _pendingVersion = null;
        RequestSelectionReload();
    }

    partial void OnSelectedVersionChanged(VersionItemViewModel? value)
    {
        RaiseViewState();
        if (_suppressVersionSelection)
        {
            return;
        }

        if (!_pendingPeriodChanged)
        {
            _pendingPeriod = SelectedPeriod;
        }

        _pendingVersion = value;
        RequestSelectionReload();
    }

    public Task LoadForDocumentAsync()
    {
        return RunBusyAsync(() => ReloadPeriodsAndSelectAsync(null, null));
    }

    public void Clear()
    {
        _view = null;
        _hasPendingSelectionLoad = false;
        _pendingPeriodChanged = false;
        _pendingPeriod = null;
        _pendingVersion = null;
        _selectionLoadGeneration++;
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
        CancelCurrentOperation();
    }

    [RelayCommand(CanExecute = nameof(CanManageEmployees))]
    private Task ManageEmployeesAsync()
    {
        return RunBusyAsync(async () =>
        {
            var periodId = _view?.PeriodId ?? SelectedPeriod?.Id;
            var versionId = _view?.VersionId ?? SelectedVersion?.Id;
            _employeeDialogs.ShowEmployees();
            await ReloadPeriodsAndSelectAsync(periodId, versionId);
            _onWorkspaceChanged();
        });
    }

    [RelayCommand(CanExecute = nameof(CanCreatePeriod))]
    private async Task CreatePeriodAsync()
    {
        var (defaultYear, defaultMonth) = ResolveDefaultPeriod();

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
        var (defaultYear, defaultMonth) = ResolveDefaultPeriod();

        var outcome = _scheduleDialogs.ShowAiGeneration(defaultYear, defaultMonth);
        if (!_workspace.HasDocument)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(
                outcome?.PeriodId ?? SelectedPeriod?.Id,
                outcome?.VersionId ?? SelectedVersion?.Id
            );
            if (outcome is not null)
            {
                _setStatus(outcome.ProposalCreated ? "StatusAiScheduleCreated" : "StatusAiScheduleDraftOnly", []);
            }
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
        if (!_workspace.HasDocument)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(view.PeriodId, outcome?.VersionId ?? view.VersionId);
            if (outcome is null)
            {
                return;
            }

            if (outcome.CalculationStatus is OptimizationStatus status)
            {
                if (
                    status == OptimizationStatus.Cancelled
                    && (outcome.AppliedAssignmentEdits > 0 || outcome.ConfigurationChanged)
                )
                {
                    _setStatus("StatusCalculationCancelledWithChanges", []);
                }
                else
                {
                    _setStatus(
                        status is OptimizationStatus.Optimal or OptimizationStatus.Feasible
                        && outcome.AssignmentsChanged == false
                            ? "StatusCalculationUnchanged"
                            : status switch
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
            }
            else if (outcome.AssignmentsChanged == false)
            {
                _setStatus("StatusCommandAssignmentsUnchanged", []);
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

        var result = _scheduleDialogs.ShowPlanningSettings(
            new PlanningSettingsContext(
                view.VersionId,
                view.Year,
                view.Month,
                CreateVersionSummary(view),
                view.Config,
                view.Roster
            )
        );
        if (result is null)
        {
            return;
        }

        if (!result.HasChanges)
        {
            _setStatus("StatusSettingsNoChanges", []);
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.SavePlanningConfigAsync(view.VersionId, result.Config);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
            _setStatus(
                view.Status == ScheduleVersionStatus.Approved
                    ? "StatusSettingsSavedInNewDraft"
                    : "StatusSettingsSavedNoRecalc",
                []
            );
        });
    }

    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private async Task RegenerateAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        await RunCalculationFlowAsync(view);
    }

    private async Task RunCalculationFlowAsync(ScheduleVersionView view)
    {
        var rosterIds = view.Roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(view.Config, view.Year, view.Month, rosterIds, out var configError))
        {
            _dialogs.ShowError(ScheduleReportFormatter.PlanningErrorText(configError, _localization));
            return;
        }

        ScheduleContext? context = null;
        string? contextText = null;
        await RunBusyAsync(async () =>
        {
            var built = await BuildContextAsync(view);
            context = built.Context;
            contextText = built.Text;
        });
        if (context is null || contextText is null)
        {
            return;
        }

        var request = _scheduleDialogs.ShowRegeneration(
            new RegenerationDialogContext(
                view.Year,
                view.Month,
                CreateVersionSummary(view),
                view.Roster,
                contextText,
                view.Assignments.Values.Any(assignment => assignment.Status == AssignmentStatus.Work)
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
                    _localization["ButtonContinue"],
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

        await RunCalculationAsync(view, view.Config, area, context, "StatusCalculationStarted");
    }

    [RelayCommand(CanExecute = nameof(CanShowDescription))]
    private void ShowDescription()
    {
        var view = _view;
        if (view is null)
        {
            return;
        }

        _scheduleDialogs.ShowScheduleDescription(
            new ScheduleDescriptionDialogContext(
                view.PeriodId,
                view.VersionId,
                view.Year,
                view.Month,
                view.VersionNumber
            )
        );
    }

    [RelayCommand(CanExecute = nameof(CanShowExport))]
    private void ShowExport()
    {
        var view = _view;
        if (view is null)
        {
            return;
        }

        _scheduleDialogs.ShowScheduleExport(new ScheduleExportDialogContext(view, _themeService.CurrentAppearance));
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

    [RelayCommand(CanExecute = nameof(CanCancelCalculationCommand))]
    private void CancelCalculation()
    {
        CancelCurrentOperation();
    }

    public void CancelCurrentOperation()
    {
        try
        {
            _calculationCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand(CanExecute = nameof(CanShowReportCommand))]
    private async Task ShowReportAsync()
    {
        var view = _view;
        if (view?.CalculationReport is null)
        {
            return;
        }

        var report = view.CalculationReport;
        if (
            report.Status is OptimizationStatus.Optimal or OptimizationStatus.Feasible
            && !ScheduleReportFormatter.ShouldOfferAiDiagnosis(report)
        )
        {
            _dialogs.ShowInformation(
                _localization["CalculationReportTitle"],
                ScheduleReportFormatter.FormatSummary(report, view.Roster, _localization),
                ScheduleReportFormatter.FormatTechnicalDetails(report, _localization),
                report.Status
            );
            return;
        }

        var followUp = _scheduleDialogs.ShowCalculationResult(
            new CalculationResultDialogContext(
                report,
                CreateDiagnosticRequest(view, view.Config, null, ScheduleContext.Empty),
                [],
                view.IsEditable
            )
        );
        await HandleCalculationResultFollowUpAsync(followUp);
    }

    [RelayCommand(CanExecute = nameof(CanEditDraftCommand))]
    private async Task EditPeriodSettingsAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable)
        {
            return;
        }

        IReadOnlyList<Employee>? employees = null;
        await RunBusyAsync(async () =>
        {
            employees = await LoadEmployeesAsync();
        });
        if (employees is null)
        {
            return;
        }

        var withAssignments = view.Assignments.Keys.Select(key => key.EmployeeId).ToHashSet();
        var withPlanningRules = view
            .Config.Cycles.Select(cycle => cycle.EmployeeId)
            .Concat(view.Config.JointRules.SelectMany(rule => new[] { rule.FirstEmployeeId, rule.SecondEmployeeId }))
            .Concat(view.Config.Preferences.Select(preference => preference.EmployeeId))
            .ToHashSet();
        var context = new PeriodSettingsContext(
            view.VersionId,
            view.Year,
            view.Month,
            CreateVersionSummary(view),
            view.Roster,
            employees,
            withAssignments,
            withPlanningRules
        );
        var result = _scheduleDialogs.ShowPeriodSettings(context);
        if (result is null)
        {
            return;
        }

        if (!result.HasChanges)
        {
            _setStatus("StatusSettingsNoChanges", []);
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.UpdateDraftSettingsAsync(view.VersionId, result.RosterEdit);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
            _setStatus(
                view.Status == ScheduleVersionStatus.Approved
                    ? "StatusSettingsSavedInNewDraft"
                    : "StatusSettingsSavedNoRecalc",
                []
            );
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

        var removesPeriod =
            SelectedPeriod is { } period
            && !period.Versions.Any(version =>
                version.Id != view.VersionId && version.Status != ScheduleVersionStatus.Archived
            );

        if (
            !_dialogs.Confirm(
                _localization[removesPeriod ? "DeleteLastDraftTitle" : "RejectVersionTitle"],
                _localization[removesPeriod ? "DeleteLastDraftMessage" : "RejectVersionMessage"],
                _localization[removesPeriod ? "ButtonDelete" : "ButtonReject"],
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
            if (rejected is null)
            {
                await ReloadPeriodsAndSelectAsync(null, null);
                _setStatus("StatusLastDraftDeleted", []);
            }
            else
            {
                await ReloadPeriodsAndSelectAsync(rejected.PeriodId, null);
                _setStatus("StatusVersionRejected", []);
            }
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

    [RelayCommand(CanExecute = nameof(CanClearAssignmentsCommand))]
    private async Task ClearAssignmentsAsync()
    {
        var view = _view;
        if (view is null || !view.IsEditable || view.Assignments.Count == 0)
        {
            return;
        }

        var messageKey =
            view.Status == ScheduleVersionStatus.Approved ? "ClearAssignmentsActiveMessage" : "ClearAssignmentsMessage";
        if (
            !_dialogs.Confirm(
                _localization["ClearAssignmentsTitle"],
                _localization[messageKey],
                _localization["ButtonClearConfirm"],
                _localization["ButtonCancel"]
            )
        )
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updated = await _workspace.ClearAssignmentsAsync(view.VersionId);
            _onWorkspaceChanged();
            await ReloadPeriodsAndSelectAsync(updated.PeriodId, updated.VersionId);
            _setStatus(
                view.Status == ScheduleVersionStatus.Approved
                    ? "StatusAssignmentsClearedDraft"
                    : "StatusAssignmentsCleared",
                []
            );
        });
    }

    [RelayCommand]
    private async Task EditCellAsync(DayCellViewModel? cell)
    {
        if (cell is null || _isBusy)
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
            if (view.Status == ScheduleVersionStatus.Approved && updated.VersionId != view.VersionId)
            {
                _setStatus("StatusEditCreatedDraft", []);
            }
        });
    }

    private (int Year, int Month) ResolveDefaultPeriod()
    {
        var baseYear = _view?.Year ?? SelectedPeriod?.Year;
        var baseMonth = _view?.Month ?? SelectedPeriod?.Month;
        var candidate =
            baseYear is null || baseMonth is null
                ? new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1)
                : new DateOnly(baseYear.Value, baseMonth.Value, 1).AddMonths(1);
        while (Periods.Any(period => period.Year == candidate.Year && period.Month == candidate.Month))
        {
            candidate = candidate.AddMonths(1);
        }

        return (candidate.Year, candidate.Month);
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
        ScheduleCalculationResult? calculationResult = null;
        await RunBusyAsync(async () =>
        {
            using var cts = new CancellationTokenSource();
            _calculationCts = cts;
            IsCalculating = true;
            _setStatus(startedStatusKey, []);
            try
            {
                calculationResult = await _calculationService.CalculateAsync(source, config, cts.Token, area, context);
                _onWorkspaceChanged();
                if (calculationResult.Version is not null)
                {
                    await ReloadPeriodsAndSelectAsync(
                        calculationResult.Version.PeriodId,
                        calculationResult.Version.VersionId
                    );
                }

                _setStatus(CalculationStatusKey(calculationResult.Status), []);
            }
            catch (OperationCanceledException)
            {
                _onWorkspaceChanged();
                _setStatus("StatusCalculationCancelled", []);
            }
            finally
            {
                _calculationCts = null;
                IsCalculating = false;
            }
        });

        if (calculationResult is null || calculationResult.Status == OptimizationStatus.Cancelled)
        {
            return;
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            await dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }

        if (
            calculationResult.Status is OptimizationStatus.Optimal or OptimizationStatus.Feasible
            && !ScheduleReportFormatter.ShouldOfferAiDiagnosis(
                calculationResult.Report,
                calculationResult.VerificationFindings
            )
        )
        {
            _dialogs.ShowInformation(
                _localization["CalculationReportTitle"],
                ScheduleReportFormatter.FormatSummary(calculationResult.Report, source.Roster, _localization),
                ScheduleReportFormatter.FormatTechnicalDetails(calculationResult.Report, _localization),
                calculationResult.Report.Status
            );
            return;
        }

        var request = calculationResult.Request ?? CreateDiagnosticRequest(source, config, area, context);
        var followUp = _scheduleDialogs.ShowCalculationResult(
            new CalculationResultDialogContext(
                calculationResult.Report,
                request,
                calculationResult.VerificationFindings,
                true
            )
        );
        await HandleCalculationResultFollowUpAsync(followUp);
    }

    private async Task HandleCalculationResultFollowUpAsync(CalculationResultFollowUp followUp)
    {
        if (followUp == CalculationResultFollowUp.OpenPlanningSettings)
        {
            await EditPlanningAsync();
        }
        else if (followUp == CalculationResultFollowUp.OpenPeriodSettings)
        {
            await EditPeriodSettingsAsync();
        }
    }

    private static ScheduleOptimizationRequest CreateDiagnosticRequest(
        ScheduleVersionView source,
        PlanningConfig config,
        RegenerationArea? area,
        ScheduleContext context
    )
    {
        var existingNonWorking = source
            .Assignments.Where(pair => pair.Value.Status != AssignmentStatus.Work)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var effectiveArea =
            area is not null && !RegenerationAreaService.IsWholePeriod(source, area)
                ? RegenerationAreaService.Normalize(source, area)
                : null;
        return new ScheduleOptimizationRequest(
            source.Year,
            source.Month,
            config,
            source.Roster,
            existingNonWorking,
            effectiveArea,
            source.Assignments,
            context
        );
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

    private void RequestSelectionReload()
    {
        _hasPendingSelectionLoad = true;
        _selectionLoadGeneration++;
        TryStartPendingSelectionLoad();
    }

    private void TryStartPendingSelectionLoad()
    {
        if (!_hasPendingSelectionLoad || _isBusy)
        {
            return;
        }

        var generation = _selectionLoadGeneration;
        var periodChanged = _pendingPeriodChanged;
        var period = _pendingPeriod;
        var version = _pendingVersion;
        _hasPendingSelectionLoad = false;
        _pendingPeriodChanged = false;
        _pendingPeriod = null;
        _pendingVersion = null;
        _ = RunBusyAsync(() => LoadSelectionCoreAsync(period, version, periodChanged, generation));
    }

    private async Task LoadSelectionCoreAsync(
        PeriodItemViewModel? period,
        VersionItemViewModel? version,
        bool periodChanged,
        int generation
    )
    {
        if (generation != _selectionLoadGeneration || !ReferenceEquals(SelectedPeriod, period))
        {
            return;
        }

        if (periodChanged)
        {
            _suppressVersionSelection = true;
            try
            {
                PopulateVersions(period);
                var targetVersion = (version is null ? null : Versions.FirstOrDefault(item => item.Id == version.Id))
                    ?? Versions.FirstOrDefault(item => item.Status == ScheduleVersionStatus.Approved)
                    ?? Versions.FirstOrDefault();
                SelectedVersion = targetVersion;
            }
            finally
            {
                _suppressVersionSelection = false;
            }
        }

        if (generation != _selectionLoadGeneration || !ReferenceEquals(SelectedPeriod, period))
        {
            return;
        }

        if (period is null || SelectedVersion is null)
        {
            ApplyVersion(null);
            return;
        }

        var requestedVersion = SelectedVersion;
        var view = await _workspace.GetScheduleAsync(period.Id, requestedVersion.Id);
        if (
            generation != _selectionLoadGeneration
            || !ReferenceEquals(SelectedPeriod, period)
            || !ReferenceEquals(SelectedVersion, requestedVersion)
        )
        {
            return;
        }

        ApplyVersion(view);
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
                            _themeService.CurrentAppearance.ShowShiftTime,
                            _themeService.CurrentAppearance.ShowShiftDuration,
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
        if (view.ContextVersionId is not null)
        {
            if (
                view.ContextSourceYear is int year
                && view.ContextSourceMonth is int month
                && view.ContextSourceVersionNumber is int number
            )
            {
                var period = ScheduleFormatting.FormatPeriodTitle(year, month, _localization.Culture);
                return view.IsContextStale
                    ? _localization.Format("ContextStaleFormat", period, number)
                    : _localization.Format("ContextAppliedFormat", period, number);
            }

            if (view.IsContextStale)
            {
                return _localization["ContextStaleMissingSource"];
            }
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
            TryStartPendingSelectionLoad();
        }
    }

    private void RaiseViewState()
    {
        OnPropertyChanged(nameof(HasVersion));
        OnPropertyChanged(nameof(HasNoVersion));
        OnPropertyChanged(nameof(HasPeriods));
        OnPropertyChanged(nameof(IsDraft));
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(IsArchived));
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsEditableVersion));
        OnPropertyChanged(nameof(IsRejectedVersion));
        OnPropertyChanged(nameof(IsArchivedNotRejected));
        OnPropertyChanged(nameof(HasCalculationReport));
        OnPropertyChanged(nameof(HasMultipleVersions));
        OnPropertyChanged(nameof(IsPlanningConfigured));
        OnPropertyChanged(nameof(IsContextStale));
        OnPropertyChanged(nameof(HasNewGraphBlock));
        OnPropertyChanged(nameof(ShowPeopleGroup));
        OnPropertyChanged(nameof(ShowCalculationGroup));
        OnPropertyChanged(nameof(ShowCalculateButton));
        OnPropertyChanged(nameof(ShowEditGroup));
        OnPropertyChanged(nameof(ShowEditTextButton));
        OnPropertyChanged(nameof(ShowClearAssignmentsButton));
        OnPropertyChanged(nameof(ShowCreateNewEditionButton));
        OnPropertyChanged(nameof(ShowApproveButton));
        OnPropertyChanged(nameof(ShowRejectButton));
        OnPropertyChanged(nameof(ShowRestoreButton));
        OnPropertyChanged(nameof(ShowReportButton));
        OnPropertyChanged(nameof(ShowCompareButton));
        OnPropertyChanged(nameof(ShowDescriptionButton));
        OnPropertyChanged(nameof(ShowExportButton));
        OnPropertyChanged(nameof(ShowCancelCalculationButton));
        OnPropertyChanged(nameof(IsApprovePrimary));
        OnPropertyChanged(nameof(IsRestorePrimary));
        OnPropertyChanged(nameof(CanEditDraft));
        OnPropertyChanged(nameof(CanCreateNewEdition));
        OnPropertyChanged(nameof(CanShowReport));
        OnPropertyChanged(nameof(PeriodTitle));
        OnPropertyChanged(nameof(VersionSummaryText));
        OnPropertyChanged(nameof(VersionStatusText));
        OnPropertyChanged(nameof(ModeTitleText));
        OnPropertyChanged(nameof(ModeDescriptionText));
        OnPropertyChanged(nameof(VersionExplanationText));
        OnPropertyChanged(nameof(NextStepText));
        OnPropertyChanged(nameof(VersionStatusExplanationText));
        OnPropertyChanged(nameof(PlanningReadinessText));
        OnPropertyChanged(nameof(CalculationHintText));
        OnPropertyChanged(nameof(PeopleGroupColumnWidth));
        OnPropertyChanged(nameof(PeopleSeparatorColumnWidth));
        OnPropertyChanged(nameof(CalculationGroupColumnWidth));
        OnPropertyChanged(nameof(CalculationSeparatorColumnWidth));
        OnPropertyChanged(nameof(EditGroupColumnWidth));
        OnPropertyChanged(nameof(EditSeparatorColumnWidth));
        OnPropertyChanged(nameof(ReviewGroupColumnWidth));
        OnPropertyChanged(nameof(CalculateButtonToolTip));
        OnPropertyChanged(nameof(EditGroupHintText));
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
        ClearAssignmentsCommand.NotifyCanExecuteChanged();
        RegenerateCommand.NotifyCanExecuteChanged();
        CancelCalculationCommand.NotifyCanExecuteChanged();
        ShowReportCommand.NotifyCanExecuteChanged();
        ShowVersionCompareCommand.NotifyCanExecuteChanged();
        ShowDescriptionCommand.NotifyCanExecuteChanged();
        ShowExportCommand.NotifyCanExecuteChanged();
    }

    private bool CanManageEmployees() => !_isBusy;

    private bool CanCreatePeriod() => !_isBusy;

    private bool CanGenerateFromText() => !_isBusy && _workspace.HasDocument;

    private bool CanEditText() => !_isBusy && _view?.IsEditable == true;

    private bool CanClearAssignmentsCommand() => !_isBusy && _view is { IsEditable: true, Assignments.Count: > 0 };

    private bool CanEditDraftCommand() => !_isBusy && _view?.IsEditable == true;

    private bool CanEditPlanningCommand() => CanEditDraftCommand();

    private bool CanApproveCommand() => !_isBusy && _view?.Status == ScheduleVersionStatus.Draft;

    private bool CanRejectCommand() => !_isBusy && _view?.Status == ScheduleVersionStatus.Draft;

    private bool CanRestoreCommand() =>
        !_isBusy && _view is { Status: ScheduleVersionStatus.Archived, IsRejected: false };

    private bool CanRegenerate() => CanEditDraftCommand() && IsPlanningConfigured;

    private bool CanCancelCalculationCommand() => IsCalculating;

    private bool CanShowReportCommand() => !_isBusy && _view?.CalculationReport is not null;

    private bool CanShowVersionCompare() => !_isBusy && SelectedPeriod is { Versions.Count: > 1 };

    private bool CanShowDescription() => !_isBusy && _view is not null && _workspace.HasDocument;

    private bool CanShowExport() => !_isBusy && _view is not null && _workspace.HasDocument;

    private bool CanCreateNewEditionCommand() =>
        !_isBusy
        && _view is { Status: ScheduleVersionStatus.Approved or ScheduleVersionStatus.Archived }
        && !_view.IsRejected;

    private string GetVersionStatusText(ScheduleVersionView view)
    {
        if (view.Status == ScheduleVersionStatus.Draft)
        {
            return _localization["PeriodStatusDraft"];
        }

        if (view.Status == ScheduleVersionStatus.Approved)
        {
            return view.ApprovedWithViolations
                ? _localization.Format("PeriodStatusApprovedWithViolationsFormat", view.ApprovedConflictCount)
                : _localization["PeriodStatusApproved"];
        }

        if (view.IsRejected)
        {
            return _localization["PeriodStatusRejected"];
        }

        return _localization["PeriodStatusSuperseded"];
    }

    private static VersionSummary CreateVersionSummary(ScheduleVersionView view)
    {
        return new VersionSummary(
            view.VersionId,
            view.VersionNumber,
            view.Status,
            view.CreatedAtUtc,
            view.ApprovedAtUtc,
            view.ApprovedWithViolations,
            view.ApprovedConflictCount,
            view.CalculationReport is not null,
            view.ArchivedAtUtc,
            view.ArchivedReason
        );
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
