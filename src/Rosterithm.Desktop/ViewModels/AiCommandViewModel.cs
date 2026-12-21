using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record AiCommandExampleItem(string Command, string Effect);

public sealed partial class AiCommandViewModel : ObservableObject, IDisposable
{
    private readonly Guid _periodId;
    private readonly Guid _versionId;
    private readonly AiScheduleCommandService _commandService;
    private readonly DocumentWorkspace _workspace;
    private readonly ScheduleContextService _contextService;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;

    private ScheduleVersionView? _sourceView;
    private AiCommandResult? _result;
    private CancellationTokenSource? _operationCts;
    private bool _closeRequested;
    private bool _initialized;
    private bool _disposed;

    [ObservableProperty]
    private string _sourceText = string.Empty;

    [ObservableProperty]
    private AiGenerationStage _stage = AiGenerationStage.Input;

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private string _operationMessage = string.Empty;

    [ObservableProperty]
    private string _targetText = string.Empty;

    [ObservableProperty]
    private string _contextText = string.Empty;

    [ObservableProperty]
    private string _sourceParametersText = string.Empty;

    [ObservableProperty]
    private string _visibilitySummaryText = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _reportText = string.Empty;

    [ObservableProperty]
    private string _reportDetails = string.Empty;

    [ObservableProperty]
    private OptimizationStatus? _reportStatus;

    [ObservableProperty]
    private bool _hasClarifications;

    [ObservableProperty]
    private bool _hasUnsupported;

    [ObservableProperty]
    private bool _hasSourceRoster;

    public AiCommandViewModel(
        Guid periodId,
        Guid versionId,
        AiScheduleCommandService commandService,
        ScheduleDiagnosisService diagnosisService,
        DocumentWorkspace workspace,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        IUserDialogService dialogs,
        LocalizationService localization
    )
    {
        _periodId = periodId;
        _versionId = versionId;
        _commandService = commandService;
        _workspace = workspace;
        _contextService = new ScheduleContextService(workspace);
        _engine = engine;
        _settingsDialog = settingsDialog;
        _dialogs = dialogs;
        _localization = localization;
        _modelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        Diagnosis = new AiDiagnosisViewModel(diagnosisService, engine, settingsDialog, localization);
        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler<AiCommandApplyOutcome?>? CloseRequested;

    public AiDiagnosisViewModel Diagnosis { get; }

    public ObservableCollection<AiClarificationItem> Clarifications { get; } = [];

    public ObservableCollection<string> Unsupported { get; } = [];

    public ObservableCollection<string> SourceRosterLines { get; } = [];

    public ObservableCollection<AiCommandExampleItem> Examples { get; } = [];

    public bool HasExamples => Examples.Count > 0;

    public AiCommandApplyOutcome? Outcome { get; private set; }

    public bool IsInput => Stage == AiGenerationStage.Input;

    public bool IsInterpreting => Stage == AiGenerationStage.Interpreting;

    public bool IsReview => Stage == AiGenerationStage.Review;

    public bool IsGenerating => Stage == AiGenerationStage.Generating;

    public bool IsDone => Stage == AiGenerationStage.Done;

    public bool IsBusy => IsInterpreting || IsGenerating;

    public bool CanInterpret => Stage == AiGenerationStage.Input && !IsBusy && _sourceView is not null;

    public bool CanApplyAssignments =>
        Stage == AiGenerationStage.Review
        && !IsBusy
        && _result?.CanApply == true
        && _result.Plan is { } plan
        && plan.AssignmentEdits.Count > 0
        && !HasCalculationChanges(plan);

    public bool CanApplyRules =>
        Stage == AiGenerationStage.Review
        && !IsBusy
        && _result?.CanApply == true
        && _result.Plan is { RulesChanged: true };

    public bool CanRegenerateCommand =>
        Stage == AiGenerationStage.Review
        && !IsBusy
        && _result?.CanApply == true
        && _result.Plan is { } plan
        && !plan.RulesChanged
        && (plan.Regenerate || plan.Area is not null);

    public bool HasAssignmentEdits =>
        Stage == AiGenerationStage.Review && _result?.Plan is { AssignmentEdits.Count: > 0 };

    public bool HasAssignmentAction => HasAssignmentEdits && _result?.Plan is { } plan && !HasCalculationChanges(plan);

    public bool HasRulesAction => Stage == AiGenerationStage.Review && _result?.Plan is { RulesChanged: true };

    public bool HasRegenerationAction =>
        Stage == AiGenerationStage.Review
        && _result?.Plan is { } plan
        && !plan.RulesChanged
        && (plan.Regenerate || plan.Area is not null);

    public bool HasMultipleActions =>
        _result?.CanApply == true
        && (HasAssignmentAction ? 1 : 0) + (HasRulesAction ? 1 : 0) + (HasRegenerationAction ? 1 : 0) > 1;

    public bool HasBlockingReview => IsReview && (HasClarifications || HasUnsupported);

    public bool ShowBackSecondary => IsReview && !HasBlockingReview;

    public bool ShowEditTextPrimary => IsReview && HasBlockingReview;

    public bool ShowApplyAssignments => HasAssignmentAction && !HasBlockingReview;

    public bool ShowApplyRules => HasRulesAction && !HasBlockingReview;

    public bool ShowRegenerationCommand => HasRegenerationAction && !HasBlockingReview;

    public bool ShowAssignmentConsequence => HasAssignmentEdits && !HasBlockingReview;

    public bool ShowRulesConsequence => HasRulesAction && !HasBlockingReview;

    public bool ShowRegenerationConsequence => HasRegenerationAction && !HasBlockingReview;

    private static bool HasCalculationChanges(AiCommandPlan plan) =>
        plan.RulesChanged || plan.Regenerate || plan.Area is not null;

    public string AssignmentConsequenceText =>
        _localization[
            _sourceView?.Status == ScheduleVersionStatus.Approved
                ? "AiCommandAssignmentConsequenceActive"
                : "AiCommandAssignmentConsequence"
        ];

    private bool IsActiveSource => _sourceView?.Status == ScheduleVersionStatus.Approved;

    public string RulesConsequenceText =>
        _localization[IsActiveSource ? "AiCommandRulesConsequence" : "AiCommandRulesConsequenceDraft"];

    public string RegenerationConsequenceText =>
        _localization[IsActiveSource ? "AiCommandRegenerationConsequence" : "AiCommandRegenerationConsequenceDraft"];

    public bool HasNoSourceRoster => !HasSourceRoster;

    public bool CanCancel => IsBusy;

    public bool CanOpenSettings => !IsBusy;

    public bool HasOperationMessage => !string.IsNullOrEmpty(OperationMessage);

    public bool HasApplyBlockedReason => HasClarifications || HasUnsupported;

    public string ApplyBlockedReason => HasApplyBlockedReason ? _localization["AiCommandBlockedHint"] : string.Empty;

    public string TextCounterText =>
        _localization.Format(
            "AiTextCounterFormat",
            (SourceText ?? string.Empty).Trim().Length,
            AiTextPolicy.MaxTextLength
        );

    public bool HasReportDetails => !string.IsNullOrEmpty(ReportDetails);

    partial void OnReportDetailsChanged(string value)
    {
        OnPropertyChanged(nameof(HasReportDetails));
    }

    public async Task InitializeAsync()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        RefreshModelStatus();
        try
        {
            _sourceView = await _workspace.GetScheduleAsync(_periodId, _versionId);
            if (_disposed)
            {
                return;
            }

            if (_sourceView is not null)
            {
                UpdateSourceVisibility();
                var preview = await _contextService.PreviewAsync(_sourceView.Year, _sourceView.Month);
                if (!_disposed)
                {
                    ContextText = AiFormatter.FormatContextPreview(preview, _localization);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
                TargetText = AiFormatter.DescribeError(ex, _localization);
            }
        }

        if (_disposed)
        {
            return;
        }

        RaiseStageState();
        StartModelLoadIfConfigured();
    }

    public void RequestClose()
    {
        if (_disposed || !IsBusy)
        {
            return;
        }

        _closeRequested = true;
        OperationMessage = _localization["AiStatusCancelling"];
        _operationCts?.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.StatusChanged -= OnEngineStatusChanged;
        _localization.PropertyChanged -= OnLocalizationChanged;
        Diagnosis.Dispose();
        try
        {
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    partial void OnSourceTextChanged(string value)
    {
        OnPropertyChanged(nameof(TextCounterText));
    }

    partial void OnStageChanged(AiGenerationStage value)
    {
        RaiseStageState();
    }

    partial void OnOperationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasOperationMessage));
    }

    [RelayCommand(CanExecute = nameof(CanInterpret))]
    private async Task InterpretAsync()
    {
        if (!CanInterpret || _sourceView is null)
        {
            return;
        }

        var text = (SourceText ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            _dialogs.ShowError(_localization["AiErrorEmptyText"]);
            return;
        }

        if (text.Length > AiTextPolicy.MaxTextLength)
        {
            _dialogs.ShowError(_localization.Format("AiErrorTextTooLongFormat", AiTextPolicy.MaxTextLength));
            return;
        }

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        _closeRequested = false;
        Outcome = null;
        Diagnosis.ClearContext();
        OperationMessage = _localization["AiStatusInterpreting"];
        SetStage(AiGenerationStage.Interpreting);
        try
        {
            var result = await _commandService.InterpretAsync(_periodId, _versionId, text, cts.Token);
            if (_disposed)
            {
                return;
            }

            ApplyResult(result);
            OperationMessage = _localization["AiStatusInterpretDone"];
            SetStage(AiGenerationStage.Review);
            UpdateReviewDiagnosis();
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                OperationMessage = _localization["AiStatusCancelled"];
                SetStage(AiGenerationStage.Input);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
                OperationMessage = string.Empty;
                SetStage(AiGenerationStage.Input);
                _dialogs.ShowError(AiFormatter.DescribeError(ex, _localization));
            }
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts))
            {
                _operationCts = null;
            }

            if (!_disposed)
            {
                RefreshModelStatus();
            }

            CompletePendingClose();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplyAssignments))]
    private async Task ApplyAssignmentsAsync()
    {
        if (!CanApplyAssignments || _result is null)
        {
            return;
        }

        await RunOperationAsync(async cts =>
        {
            var outcome = await _commandService.ApplyAssignmentsAsync(_result, SourceText.Trim(), cts.Token);
            return outcome;
        });
    }

    [RelayCommand(CanExecute = nameof(CanApplyRules))]
    private async Task ApplyRulesAsync()
    {
        if (!CanApplyRules || _result?.Plan is not { } plan || _sourceView is null)
        {
            return;
        }

        if (!ConfirmRuleChange(plan))
        {
            return;
        }

        if (!TryPrepareArea(plan.Area, out var area))
        {
            return;
        }

        await RunOperationAsync(cts =>
            _commandService.ApplyRulesAndRegenerateAsync(_result, SourceText.Trim(), area, cts.Token)
        );
    }

    [RelayCommand(CanExecute = nameof(CanRegenerateCommand))]
    private async Task ApplyRegenerationAsync()
    {
        if (!CanRegenerateCommand || _result?.Plan is not { } plan || _sourceView is null)
        {
            return;
        }

        var areaText = AiFormatter.FormatArea(plan.Area, plan.Year, plan.Month, _sourceView.Roster, _localization);
        var confirmMessage = _localization.Format(
            IsActiveSource ? "AiCommandRegenConfirmMessageFormat" : "AiCommandRegenConfirmMessageDraftFormat",
            areaText
        );
        if (plan.AssignmentEdits.Count > 0)
        {
            confirmMessage += Environment.NewLine + _localization["AiCommandEditsWillApply"];
        }

        if (
            !_dialogs.Confirm(
                _localization["AiCommandRegenConfirmTitle"],
                confirmMessage,
                _localization["ButtonRegenerate"],
                _localization["ButtonCancel"]
            )
        )
        {
            return;
        }

        if (!TryPrepareArea(plan.Area, out var area))
        {
            return;
        }

        await RunOperationAsync(cts =>
            _commandService.ApplyRegenerationAsync(_result, SourceText.Trim(), area, cts.Token)
        );
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelOperation()
    {
        if (!IsBusy)
        {
            return;
        }

        OperationMessage = _localization["AiStatusCancelling"];
        _operationCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private void OpenModelSettings()
    {
        if (IsBusy)
        {
            return;
        }

        _settingsDialog.ShowSettings(openModelSection: true);
        if (_disposed)
        {
            return;
        }

        RefreshModelStatus();
        if (_engine.Status.State != InferenceEngineState.Ready)
        {
            StartModelLoadIfConfigured();
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseOption))]
    private void ChooseOption(string? option)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(option))
        {
            return;
        }

        var addition = option.Trim();
        var current = (SourceText ?? string.Empty).TrimEnd();
        SourceText = current.Length == 0 ? addition : current + Environment.NewLine + addition;
        ClearResult();
        SetStage(AiGenerationStage.Input);
    }

    [RelayCommand(CanExecute = nameof(CanGoBackToText))]
    private void BackToText()
    {
        if (!IsBusy)
        {
            Diagnosis.ClearContext();
            SetStage(AiGenerationStage.Input);
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsBusy)
        {
            CloseRequested?.Invoke(this, Outcome);
        }
    }

    private bool CanChooseOption() => !IsBusy;

    private bool CanGoBackToText() => IsReview && !IsBusy;

    private bool ConfirmRuleChange(AiCommandPlan plan)
    {
        if (_sourceView is null)
        {
            return false;
        }

        var areaText = AiFormatter.FormatArea(plan.Area, plan.Year, plan.Month, _sourceView.Roster, _localization);
        var message = _localization.Format(
            IsActiveSource ? "AiCommandRulesConfirmMessageFormat" : "AiCommandRulesConfirmMessageDraftFormat",
            areaText
        );
        if (plan.AssignmentEdits.Count > 0)
        {
            message += Environment.NewLine + _localization["AiCommandEditsWillApply"];
        }

        return _dialogs.Confirm(
            _localization["AiCommandRulesConfirmTitle"],
            message,
            _localization["AiCommandRulesConfirmButton"],
            _localization["ButtonCancel"]
        );
    }

    private bool TryPrepareArea(RegenerationArea? area, out RegenerationArea? prepared)
    {
        prepared = area;
        if (area is null || _sourceView is null)
        {
            return true;
        }

        var conflicts = RegenerationAreaService.FindBoundaryConflicts(_sourceView, area);
        if (conflicts.Count == 0)
        {
            return true;
        }

        var expanded = RegenerationAreaService.ExpandForBoundaryConflicts(_sourceView, area);
        var names = _sourceView.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName);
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
            AiFormatter.FormatArea(expanded, _sourceView.Year, _sourceView.Month, _sourceView.Roster, _localization)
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
            return false;
        }

        prepared = expanded;
        return true;
    }

    private async Task RunOperationAsync(Func<CancellationTokenSource, Task<AiCommandApplyOutcome>> operation)
    {
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        _closeRequested = false;
        Outcome = null;
        Diagnosis.ClearContext();
        OperationMessage = _localization["AiStatusGenerating"];
        SetStage(AiGenerationStage.Generating);
        try
        {
            var outcome = await operation(cts);
            if (_disposed)
            {
                return;
            }

            Outcome = outcome;
            RefreshOutcomeText();
            Diagnosis.SetContext(outcome.Request, outcome.Report, outcome.VerificationFindings);
            SetStage(AiGenerationStage.Done);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                ReportText = _localization["AiCommandDoneCancelled"];
                ReportDetails = string.Empty;
                ReportStatus = null;
                OperationMessage = _localization["AiStatusCancelled"];
                SetStage(AiGenerationStage.Done);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
                Diagnosis.ClearContext();
                OperationMessage = string.Empty;
                SetStage(AiGenerationStage.Review);
                _dialogs.ShowError(AiFormatter.DescribeError(ex, _localization));
            }
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts))
            {
                _operationCts = null;
            }

            if (!_disposed)
            {
                RefreshModelStatus();
            }

            CompletePendingClose();
        }
    }

    private string BuildReportText(AiCommandApplyOutcome outcome)
    {
        var names = _sourceView?.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName)
            ?? new Dictionary<Guid, string>();
        var lines = new List<string>();
        var changed = outcome.AppliedAssignmentEdits > 0 || outcome.ConfigurationChanged;
        if (outcome.CalculationStatus is null)
        {
            lines.Add(
                outcome.AssignmentsChanged == false
                    ? _localization["AiCommandAssignmentsUnchanged"]
                    : _localization.Format("AiCommandAssignmentsAppliedFormat", outcome.AppliedAssignmentEdits)
            );
            return string.Join(Environment.NewLine, lines);
        }

        if (outcome.CalculationStatus == OptimizationStatus.Cancelled)
        {
            lines.Add(_localization[changed ? "AiCommandDoneCancelledWithEdits" : "AiCommandDoneCancelled"]);
        }
        else
        {
            lines.Add(
                outcome.RulesRegeneratedProposal ? _localization["AiCommandDoneProposalCreated"]
                : changed ? _localization["AiCommandDoneFailedWithEdits"]
                : _localization["AiCommandDoneFailed"]
            );
        }

        if (outcome.CalculationStatus is not OptimizationStatus.Cancelled)
        {
            if (outcome.AppliedAssignmentEdits > 0)
            {
                lines.Add(_localization.Format("AiCommandAssignmentsAppliedFormat", outcome.AppliedAssignmentEdits));
            }

            if (
                outcome.CalculationStatus is OptimizationStatus.Optimal or OptimizationStatus.Feasible
                && outcome.AssignmentsChanged == false
            )
            {
                lines.Add(_localization["AiCommandScheduleUnchanged"]);
            }

            if (outcome.Report is not null)
            {
                lines.Add(string.Empty);
                lines.Add(ScheduleReportFormatter.FormatSummary(outcome.Report, names, _localization));
            }
        }

        if (outcome.VerificationFindings.Count > 0)
        {
            lines.Add(_localization.Format("VerificationFailedFormat", outcome.VerificationFindings.Count));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private void RefreshOutcomeText()
    {
        if (Outcome is not { } outcome)
        {
            return;
        }

        ReportText = BuildReportText(outcome);
        ReportDetails = outcome.Report is not null
            ? ScheduleReportFormatter.FormatTechnicalDetails(outcome.Report, _localization)
            : string.Empty;
        ReportStatus = outcome.CalculationStatus ?? outcome.Report?.Status;
        OperationMessage =
            outcome.CalculationStatus == OptimizationStatus.Cancelled ? _localization["AiStatusCancelled"]
            : outcome.CalculationStatus is OptimizationStatus.Optimal or OptimizationStatus.Feasible
            && outcome.AssignmentsChanged == false
                ? _localization["AiCommandDoneUnchangedTitle"]
            : _localization["AiStatusGenerationDone"];
    }

    private void ApplyResult(AiCommandResult result)
    {
        _result = result;
        SummaryText =
            result.Plan is null || _sourceView is null
                ? _localization["AiSummaryNoPlan"]
                : AiFormatter.FormatCommandSummary(result.Plan, _sourceView, _localization);
        Unsupported.Clear();
        foreach (var item in result.Unsupported)
        {
            Unsupported.Add(item);
        }

        Clarifications.Clear();
        var formatContext = CreateFormatContext();
        foreach (var clarification in result.Clarifications)
        {
            Clarifications.Add(
                new AiClarificationItem(
                    AiFormatter.ClarificationText(clarification, _localization, formatContext),
                    clarification
                        .ChoiceOptions.Select(option => new AiClarificationOption(
                            option,
                            _localization.Format("AiClarificationOptionFormat", option)
                        ))
                        .ToArray()
                )
            );
        }

        HasUnsupported = Unsupported.Count > 0;
        HasClarifications = Clarifications.Count > 0;
        RaiseStageState();
    }

    private void UpdateReviewDiagnosis()
    {
        if (Stage != AiGenerationStage.Review)
        {
            return;
        }

        if (!HasBlockingReview || _sourceView is null)
        {
            Diagnosis.ClearContext();
            return;
        }

        var view = _sourceView;
        var request = new ScheduleOptimizationRequest(
            view.Year,
            view.Month,
            view.Config,
            view.Roster,
            view.Assignments.Where(pair => pair.Value.Status != AssignmentStatus.Work)
                .ToDictionary(pair => pair.Key, pair => pair.Value),
            null,
            view.Assignments,
            ScheduleContext.Empty
        );
        Diagnosis.SetCommandHelpContext(
            new CommandHelpContext(
                (SourceText ?? string.Empty).Trim(),
                SummaryText,
                Clarifications.Select(item => item.Message).ToArray(),
                Unsupported.ToArray(),
                request,
                ScheduleDescriptionService.NormalizeLanguage(_localization.Culture.TwoLetterISOLanguageName)
            )
        );
    }

    private AiFormatContext CreateFormatContext()
    {
        var periodTitle = _sourceView is null
            ? string.Empty
            : ScheduleFormatting.FormatPeriodTitle(_sourceView.Year, _sourceView.Month, _localization.Culture);
        return new AiFormatContext(
            AiFormatKind.Command,
            periodTitle,
            _sourceView?.Roster.Select(employee => employee.DisplayName).ToArray() ?? [],
            _sourceView?.Roster.Select(employee => employee.Position).Distinct(StringComparer.Ordinal).ToArray() ?? []
        );
    }

    private void UpdateSourceVisibility()
    {
        if (_sourceView is null)
        {
            return;
        }

        var summary = new VersionSummary(
            _sourceView.VersionId,
            _sourceView.VersionNumber,
            _sourceView.Status,
            _sourceView.CreatedAtUtc,
            _sourceView.ApprovedAtUtc,
            _sourceView.ApprovedWithViolations,
            _sourceView.ApprovedConflictCount,
            _sourceView.CalculationReport is not null,
            _sourceView.ArchivedAtUtc,
            _sourceView.ArchivedReason
        );
        TargetText = _localization.Format(
            "AiCommandTargetFormat",
            ScheduleFormatting.FormatPeriodTitle(_sourceView.Year, _sourceView.Month, _localization.Culture),
            _sourceView.VersionNumber,
            PeriodItemViewModel.VersionStatusText(summary, _localization)
        );

        var periodStart = ScheduleValidator.GetPeriodStart(_sourceView.Year, _sourceView.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(_sourceView.Year, _sourceView.Month).AddDays(-1);
        SourceRosterLines.Clear();
        foreach (
            var employee in _sourceView
                .Roster.OrderBy(employee => employee.SortOrder)
                .ThenBy(employee => employee.EmployeeId)
        )
        {
            var line = _localization.Format("AiEmployeeLineFormat", employee.DisplayName, employee.Position);
            if (employee.AvailableFrom > periodStart || employee.AvailableTo < periodEnd)
            {
                line += _localization.Format(
                    "AiSourceEmployeeAvailabilityFormat",
                    ScheduleFormatting.FormatDate(employee.AvailableFrom, _localization.Culture),
                    ScheduleFormatting.FormatDate(employee.AvailableTo, _localization.Culture)
                );
            }

            SourceRosterLines.Add(line);
        }

        HasSourceRoster = SourceRosterLines.Count > 0;
        OnPropertyChanged(nameof(HasNoSourceRoster));
        SourceParametersText = _localization.Format(
            "AiSourceParametersFormat",
            ScheduleFormatting.FormatTime(_sourceView.Config.NightWindow.StartMinute),
            ScheduleFormatting.FormatTime(_sourceView.Config.NightWindow.EndMinute)
        );
        VisibilitySummaryText = _localization.Format(
            "AiCommandRosterSummaryFormat",
            _sourceView.Roster.Count,
            SourceParametersText
        );
        BuildExamples();
    }

    private void BuildExamples()
    {
        Examples.Clear();
        var roster = _sourceView
            ?.Roster.OrderBy(employee => employee.SortOrder)
            .ThenBy(employee => employee.EmployeeId)
            .ToArray();
        if (_sourceView is null || roster is null || roster.Length == 0)
        {
            OnPropertyChanged(nameof(HasExamples));
            return;
        }

        var shiftEmployee = roster[0];
        var hoursEmployee = roster[1 % roster.Length];
        var recalcEmployee = roster[2 % roster.Length];
        var dailyHoursEmployee = roster[3 % roster.Length];
        var firstDate = new DateOnly(_sourceView.Year, _sourceView.Month, 10);
        var lastDate = new DateOnly(_sourceView.Year, _sourceView.Month, 12);

        Examples.Add(
            new AiCommandExampleItem(
                _localization.Format(
                    "AiCommandExampleShiftFormat",
                    shiftEmployee.DisplayName,
                    FormatCommandDate(firstDate)
                ),
                _localization["AiCommandExample1Effect"]
            )
        );
        Examples.Add(
            new AiCommandExampleItem(
                _localization.Format("AiCommandExampleHoursFormat", hoursEmployee.DisplayName),
                _localization["AiCommandExample2Effect"]
            )
        );
        Examples.Add(
            new AiCommandExampleItem(
                _localization.Format("AiCommandExampleDailyHoursFormat", dailyHoursEmployee.DisplayName),
                _localization["AiCommandExampleDailyHoursEffect"]
            )
        );
        Examples.Add(
            new AiCommandExampleItem(
                _localization.Format(
                    "AiCommandExampleRecalcFormat",
                    recalcEmployee.DisplayName,
                    FormatCommandDateRange(firstDate, lastDate)
                ),
                _localization["AiCommandExample3Effect"]
            )
        );
        OnPropertyChanged(nameof(HasExamples));
    }

    private string FormatCommandDate(DateOnly date)
    {
        var culture = _localization.Culture;
        return culture.TwoLetterISOLanguageName == "en"
            ? date.ToString("MMMM d", culture)
            : date.ToString("d MMMM", culture);
    }

    private string FormatCommandDateRange(DateOnly start, DateOnly end)
    {
        var culture = _localization.Culture;
        if (start.Year == end.Year && start.Month == end.Month)
        {
            return culture.TwoLetterISOLanguageName == "en"
                ? $"{start.ToString("MMMM d", culture)}-{end.Day}"
                : $"{start.Day}-{end.ToString("d MMMM", culture)}";
        }

        return $"{FormatCommandDate(start)}-{FormatCommandDate(end)}";
    }

    [RelayCommand]
    private void InsertExample(string? command)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        var current = (SourceText ?? string.Empty).TrimEnd();
        SourceText = current.Length == 0 ? command : current + Environment.NewLine + command;
    }

    private void ClearResult()
    {
        _result = null;
        SummaryText = string.Empty;
        ReportText = string.Empty;
        ReportDetails = string.Empty;
        ReportStatus = null;
        Diagnosis.ClearContext();
        Unsupported.Clear();
        Clarifications.Clear();
        HasUnsupported = false;
        HasClarifications = false;
        RaiseStageState();
    }

    private void SetStage(AiGenerationStage stage)
    {
        if (Stage == stage)
        {
            RaiseStageState();
            return;
        }

        Stage = stage;
    }

    private void StartModelLoadIfConfigured()
    {
        var state = _engine.Status.State;
        if (
            state
            is InferenceEngineState.NotConfigured
                or InferenceEngineState.Ready
                or InferenceEngineState.Loading
                or InferenceEngineState.WarmingUp
        )
        {
            RefreshModelStatus();
            return;
        }

        _ = LoadModelInBackgroundAsync();
    }

    private async Task LoadModelInBackgroundAsync()
    {
        try
        {
            await _engine.EnsureLoadedAsync();
        }
        catch (OperationCanceledException) { }
        catch (AiInferenceException) { }
        catch (Exception) { }
    }

    private void OnEngineStatusChanged(object? sender, InferenceEngineStatus e)
    {
        RunOnUiThread(RefreshModelStatus);
    }

    private void RefreshModelStatus()
    {
        if (!_disposed)
        {
            ModelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        }
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName is "Item[]" or nameof(LocalizationService.Culture) or "" or null)
        {
            RunOnUiThread(() =>
            {
                if (_disposed)
                {
                    return;
                }

                RefreshModelStatus();
                OnPropertyChanged(nameof(TextCounterText));
                UpdateSourceVisibility();
                if (_result is not null && _sourceView is not null)
                {
                    var stage = Stage;
                    ApplyResult(_result);
                    if (stage != Stage)
                    {
                        SetStage(stage);
                    }

                    if (stage == AiGenerationStage.Review)
                    {
                        UpdateReviewDiagnosis();
                    }
                }

                if (Outcome is not null)
                {
                    RefreshOutcomeText();
                }
            });
        }
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void CompletePendingClose()
    {
        if (!_closeRequested || _disposed)
        {
            return;
        }

        _closeRequested = false;
        RunOnUiThread(() => CloseRequested?.Invoke(this, Outcome));
    }

    private void RaiseStageState()
    {
        OnPropertyChanged(nameof(IsInput));
        OnPropertyChanged(nameof(IsInterpreting));
        OnPropertyChanged(nameof(IsReview));
        OnPropertyChanged(nameof(IsGenerating));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanInterpret));
        OnPropertyChanged(nameof(CanApplyAssignments));
        OnPropertyChanged(nameof(CanApplyRules));
        OnPropertyChanged(nameof(CanRegenerateCommand));
        OnPropertyChanged(nameof(HasAssignmentEdits));
        OnPropertyChanged(nameof(HasAssignmentAction));
        OnPropertyChanged(nameof(HasRulesAction));
        OnPropertyChanged(nameof(HasRegenerationAction));
        OnPropertyChanged(nameof(HasMultipleActions));
        OnPropertyChanged(nameof(HasBlockingReview));
        OnPropertyChanged(nameof(ShowBackSecondary));
        OnPropertyChanged(nameof(ShowEditTextPrimary));
        OnPropertyChanged(nameof(ShowApplyAssignments));
        OnPropertyChanged(nameof(ShowApplyRules));
        OnPropertyChanged(nameof(ShowRegenerationCommand));
        OnPropertyChanged(nameof(ShowAssignmentConsequence));
        OnPropertyChanged(nameof(ShowRulesConsequence));
        OnPropertyChanged(nameof(ShowRegenerationConsequence));
        OnPropertyChanged(nameof(AssignmentConsequenceText));
        OnPropertyChanged(nameof(RulesConsequenceText));
        OnPropertyChanged(nameof(RegenerationConsequenceText));
        OnPropertyChanged(nameof(HasApplyBlockedReason));
        OnPropertyChanged(nameof(ApplyBlockedReason));
        OnPropertyChanged(nameof(TextCounterText));
        OnPropertyChanged(nameof(HasNoSourceRoster));
        InterpretCommand.NotifyCanExecuteChanged();
        ApplyAssignmentsCommand.NotifyCanExecuteChanged();
        ApplyRulesCommand.NotifyCanExecuteChanged();
        ApplyRegenerationCommand.NotifyCanExecuteChanged();
        CancelOperationCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
        ChooseOptionCommand.NotifyCanExecuteChanged();
        BackToTextCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }
}
