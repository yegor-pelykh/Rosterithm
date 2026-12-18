using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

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
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _reportText = string.Empty;

    [ObservableProperty]
    private bool _hasClarifications;

    [ObservableProperty]
    private bool _hasUnsupported;

    public AiCommandViewModel(
        Guid periodId,
        Guid versionId,
        AiScheduleCommandService commandService,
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
        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler<AiCommandApplyOutcome?>? CloseRequested;

    public ObservableCollection<AiClarificationItem> Clarifications { get; } = [];

    public ObservableCollection<string> Unsupported { get; } = [];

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
        && _result.Plan is { AssignmentEdits.Count: > 0 };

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
        && plan.AssignmentEdits.Count == 0
        && (plan.Regenerate || plan.Area is not null);

    public bool CanCancel => IsBusy;

    public bool CanOpenSettings => !IsBusy;

    public bool HasOperationMessage => !string.IsNullOrEmpty(OperationMessage);

    public string TextCounterText =>
        _localization.Format(
            "AiTextCounterFormat",
            (SourceText ?? string.Empty).Trim().Length,
            AiTextPolicy.MaxTextLength
        );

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
                var summary = new VersionSummary(
                    _sourceView.VersionId,
                    _sourceView.VersionNumber,
                    _sourceView.Status,
                    _sourceView.CreatedAtUtc,
                    _sourceView.ApprovedAtUtc,
                    _sourceView.ApprovedWithViolations,
                    _sourceView.ApprovedConflictCount,
                    _sourceView.IsProposal,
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
        try
        {
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Operation already completed.
        }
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

        await RunOperationAsync(
            async cts =>
            {
                var outcome = await _commandService.ApplyAssignmentsAsync(_result, SourceText.Trim(), cts.Token);
                return outcome;
            },
            outcome => _localization.Format("AiCommandAssignmentsAppliedFormat", outcome.AppliedAssignmentEdits)
        );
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

        await RunOperationAsync(
            cts => _commandService.ApplyRulesAndRegenerateAsync(_result, SourceText.Trim(), area, cts.Token),
            BuildReportText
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
        if (
            !_dialogs.Confirm(
                _localization["AiCommandRegenConfirmTitle"],
                _localization.Format("AiCommandRegenConfirmMessageFormat", areaText),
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

        await RunOperationAsync(
            cts => _commandService.ApplyRegenerationAsync(_result, SourceText.Trim(), area, cts.Token),
            BuildReportText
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

        _settingsDialog.ShowSettings();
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
        return _dialogs.Confirm(
            _localization["AiCommandRulesConfirmTitle"],
            _localization.Format("AiCommandRulesConfirmMessageFormat", areaText),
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

    private async Task RunOperationAsync(
        Func<CancellationTokenSource, Task<AiCommandApplyOutcome>> operation,
        Func<AiCommandApplyOutcome, string> reportFactory
    )
    {
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        _closeRequested = false;
        Outcome = null;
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
            ReportText = reportFactory(outcome);
            OperationMessage =
                outcome.CalculationStatus == OptimizationStatus.Cancelled
                    ? _localization["AiStatusCancelled"]
                    : _localization["AiStatusGenerationDone"];
            SetStage(AiGenerationStage.Done);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                ReportText = _localization["AiDoneCancelled"];
                OperationMessage = _localization["AiStatusCancelled"];
                SetStage(AiGenerationStage.Done);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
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

            CompletePendingClose();
        }
    }

    private string BuildReportText(AiCommandApplyOutcome outcome)
    {
        var names = _sourceView?.Roster.ToDictionary(employee => employee.EmployeeId, employee => employee.DisplayName)
            ?? new Dictionary<Guid, string>();
        var lines = new List<string>();
        if (outcome.CalculationStatus == OptimizationStatus.Cancelled)
        {
            lines.Add(_localization["AiDoneCancelled"]);
        }
        else
        {
            lines.Add(
                outcome.RulesRegeneratedProposal
                    ? _localization["AiDoneProposalCreated"]
                    : _localization["AiDoneDraftSaved"]
            );
        }

        if (outcome.Report is not null)
        {
            lines.Add(string.Empty);
            lines.Add(ScheduleReportFormatter.FormatReport(outcome.Report, names, _localization));
        }

        if (outcome.VerificationFindings.Count > 0)
        {
            lines.Add(_localization.Format("VerificationFailedFormat", outcome.VerificationFindings.Count));
        }

        return string.Join(Environment.NewLine, lines);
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
        foreach (var clarification in result.Clarifications)
        {
            Clarifications.Add(
                new AiClarificationItem(
                    AiFormatter.ClarificationText(clarification, _localization),
                    clarification.ChoiceOptions
                )
            );
        }

        HasUnsupported = Unsupported.Count > 0;
        HasClarifications = Clarifications.Count > 0;
        RaiseStageState();
    }

    private void ClearResult()
    {
        _result = null;
        SummaryText = string.Empty;
        ReportText = string.Empty;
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
                if (_result is not null && _sourceView is not null)
                {
                    var stage = Stage;
                    ApplyResult(_result);
                    if (stage != Stage)
                    {
                        SetStage(stage);
                    }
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
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenSettings));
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
