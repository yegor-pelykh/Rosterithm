using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Desktop.ViewModels;

public sealed record AiDiagnosisCauseItem(string Title, string Explanation);

public sealed record AiDiagnosisSuggestionItem(
    string Title,
    string Description,
    bool ConfirmedByCalculation,
    string BadgeText
)
{
    public bool IsAssumption => !ConfirmedByCalculation;
}

public sealed partial class AiDiagnosisViewModel : ObservableObject, IDisposable
{
    private readonly ScheduleDiagnosisService _service;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly LocalizationService _localization;

    private ScheduleOptimizationRequest? _request;
    private SolverReport? _report;
    private IReadOnlyList<VerificationFinding> _findings = [];
    private CommandHelpContext? _commandContext;
    private CancellationTokenSource? _operationCts;
    private int _contextVersion;
    private bool _disposed;

    [ObservableProperty]
    private bool _hasHelp;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _operationMessage = string.Empty;

    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private bool _hasFailure;

    [ObservableProperty]
    private string _failureText = string.Empty;

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private string _modelHintText = string.Empty;

    public AiDiagnosisViewModel(
        ScheduleDiagnosisService service,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        LocalizationService localization
    )
    {
        _service = service;
        _engine = engine;
        _settingsDialog = settingsDialog;
        _localization = localization;
        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
        UpdateModelStatus();
    }

    public ObservableCollection<AiDiagnosisCauseItem> Causes { get; } = [];

    public ObservableCollection<AiDiagnosisSuggestionItem> Suggestions { get; } = [];

    public bool CanRunAnalysis => HasHelp && !IsRunning && ModelStateAllowsRun(_engine.Status.State);

    public bool ShowRunButton => HasHelp && !IsRunning && ModelStateAllowsRun(_engine.Status.State);

    public bool ShowCompactCommandTrigger =>
        HasCommandContext
        && !IsRunning
        && !HasResult
        && !HasFailure
        && !ShowModelProblem
        && ModelStateAllowsRun(_engine.Status.State);

    public bool ShowPrimaryRunButton => ShowRunButton && !ShowCompactCommandTrigger;

    public bool ShowModelProblem => HasHelp && !IsRunning && !ModelStateAllowsRun(_engine.Status.State);

    public bool ShowModelLoadHint =>
        HasHelp
        && !IsRunning
        && ModelStateAllowsRun(_engine.Status.State)
        && _engine.Status.State != InferenceEngineState.Ready;

    public bool CanCancel => IsRunning;

    public bool CanOpenModelSettings => !IsRunning;

    public bool HasCauses => Causes.Count > 0;

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool HasOperationMessage => !string.IsNullOrEmpty(OperationMessage);

    public bool HasCommandContext => _commandContext is not null;

    public string PanelTitle => _localization[HasCommandContext ? "AiCommandHelpTitle" : "AiDiagnosisTitle"];

    public string PanelHint => _localization[HasCommandContext ? "AiCommandHelpHint" : "AiDiagnosisHint"];

    public string PanelFooterNote =>
        _localization[HasCommandContext ? "AiCommandHelpFooterNote" : "AiDiagnosisFooterNote"];

    public string RunButtonText =>
        HasResult || HasFailure
            ? _localization["AiDiagnosisRunAgainButton"]
            : _localization[HasCommandContext ? "AiCommandHelpRunButton" : "AiDiagnosisRunButton"];

    public void SetContext(
        ScheduleOptimizationRequest? request,
        SolverReport? report,
        IReadOnlyList<VerificationFinding>? findings
    )
    {
        CancelCurrentOperation();
        _contextVersion++;
        _commandContext = null;
        _request = request;
        _report = report;
        _findings = findings ?? [];
        ResetAnalysis();
        HasHelp =
            request is not null
            && report is not null
            && ScheduleReportFormatter.ShouldOfferAiDiagnosis(report, _findings);
        RaiseState();
    }

    public void SetCommandHelpContext(CommandHelpContext? context)
    {
        CancelCurrentOperation();
        _contextVersion++;
        _request = null;
        _report = null;
        _findings = [];
        _commandContext = context;
        ResetAnalysis();
        HasHelp = context is not null && (context.Clarifications.Count > 0 || context.Unsupported.Count > 0);
        RaiseState();
    }

    public void ClearContext()
    {
        CancelCurrentOperation();
        _contextVersion++;
        _request = null;
        _report = null;
        _findings = [];
        _commandContext = null;
        ResetAnalysis();
        HasHelp = false;
        RaiseState();
    }

    public void ResetAnalysis()
    {
        Causes.Clear();
        Suggestions.Clear();
        HasResult = false;
        HasFailure = false;
        FailureText = string.Empty;
        if (!IsRunning)
        {
            OperationMessage = string.Empty;
        }

        OnPropertyChanged(nameof(HasCauses));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(RunButtonText));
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
        catch (ObjectDisposedException) { }
    }

    partial void OnIsRunningChanged(bool value)
    {
        RaiseVisibilityState();
    }

    partial void OnHasHelpChanged(bool value)
    {
        RaiseVisibilityState();
    }

    partial void OnOperationMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasOperationMessage));
    }

    partial void OnHasResultChanged(bool value)
    {
        OnPropertyChanged(nameof(RunButtonText));
        RaiseVisibilityState();
    }

    partial void OnHasFailureChanged(bool value)
    {
        OnPropertyChanged(nameof(RunButtonText));
        RaiseVisibilityState();
    }

    private void RaiseVisibilityState()
    {
        OnPropertyChanged(nameof(CanRunAnalysis));
        OnPropertyChanged(nameof(ShowRunButton));
        OnPropertyChanged(nameof(ShowCompactCommandTrigger));
        OnPropertyChanged(nameof(ShowPrimaryRunButton));
        OnPropertyChanged(nameof(ShowModelProblem));
        OnPropertyChanged(nameof(ShowModelLoadHint));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenModelSettings));
        RunAnalysisCommand.NotifyCanExecuteChanged();
        CancelAnalysisCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRunAnalysis))]
    private async Task RunAnalysisAsync()
    {
        var commandContext = _commandContext;
        var request = _request;
        var report = _report;
        if (!CanRunAnalysis || (commandContext is null && (request is null || report is null)))
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        var contextVersion = _contextVersion;
        _operationCts = cts;
        ResetAnalysis();
        IsRunning = true;
        OperationMessage = _localization["AiDiagnosisAnalyzing"];
        try
        {
            if (_engine.Status.State != InferenceEngineState.Ready)
            {
                await _engine.EnsureLoadedAsync(cts.Token);
            }

            ScheduleDiagnosisResult result;
            if (commandContext is not null)
            {
                result = await _service.ExplainCommandAsync(commandContext, cts.Token);
            }
            else
            {
                var language = ScheduleDescriptionService.NormalizeLanguage(
                    _localization.Culture.TwoLetterISOLanguageName
                );
                result = await _service.DiagnoseAsync(
                    new ScheduleDiagnosisContext(request!, report!, _findings, language),
                    cts.Token
                );
            }
            if (_disposed || contextVersion != _contextVersion)
            {
                return;
            }

            if (!result.Succeeded)
            {
                HasFailure = true;
                FailureText = _localization["AiDiagnosisNoUsefulAnswer"];
                return;
            }

            foreach (var cause in result.Causes)
            {
                Causes.Add(new AiDiagnosisCauseItem(cause.Title, cause.Explanation));
            }

            foreach (var suggestion in result.Suggestions)
            {
                Suggestions.Add(
                    new AiDiagnosisSuggestionItem(
                        suggestion.Title,
                        suggestion.Description,
                        suggestion.ConfirmedByCalculation,
                        _localization[
                            suggestion.ConfirmedByCalculation
                                ? "AiDiagnosisConfirmedBadge"
                                : "AiDiagnosisAssumptionBadge"
                        ]
                    )
                );
            }

            HasResult = true;
            OnPropertyChanged(nameof(HasCauses));
            OnPropertyChanged(nameof(HasSuggestions));
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && contextVersion == _contextVersion)
            {
                OperationMessage = _localization["AiDiagnosisCancelled"];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed && contextVersion == _contextVersion)
            {
                HasFailure = true;
                FailureText = AiFormatter.DescribeError(ex, _localization);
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
                IsRunning = false;
                if (OperationMessage == _localization["AiDiagnosisAnalyzing"])
                {
                    OperationMessage = string.Empty;
                }

                UpdateModelStatus();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelAnalysis()
    {
        if (!IsRunning)
        {
            return;
        }

        OperationMessage = _localization["AiStatusCancelling"];
        try
        {
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand(CanExecute = nameof(CanOpenModelSettings))]
    private void OpenModelSettings()
    {
        if (IsRunning)
        {
            return;
        }

        _settingsDialog.ShowSettings(openModelSection: true);
        if (!_disposed)
        {
            UpdateModelStatus();
        }
    }

    private void CancelCurrentOperation()
    {
        try
        {
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    private void UpdateModelStatus()
    {
        var status = _engine.Status;
        ModelStatusText = AiFormatter.ModelStatusText(status, _localization);
        ModelHintText = status.State switch
        {
            InferenceEngineState.NotConfigured => _localization["AiModelBlockNotConfigured"],
            InferenceEngineState.Failed => _localization.Format(
                "AiModelBlockFailedFormat",
                AiFormatter.DescribeModelFailure(status.Detail, _localization)
            ),
            InferenceEngineState.Ready => string.Empty,
            _ => _localization["AiDiagnosisModelLoadHint"],
        };
        RaiseVisibilityState();
    }

    private static bool ModelStateAllowsRun(InferenceEngineState state) =>
        state is not (InferenceEngineState.NotConfigured or InferenceEngineState.Failed);

    private void OnEngineStatusChanged(object? sender, InferenceEngineStatus e)
    {
        RunOnUiThread(UpdateModelStatus);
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

                UpdateModelStatus();
                ResetAnalysis();
                RaiseState();
            });
        }
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(HasHelp));
        OnPropertyChanged(nameof(HasOperationMessage));
        OnPropertyChanged(nameof(HasCauses));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(PanelTitle));
        OnPropertyChanged(nameof(PanelHint));
        OnPropertyChanged(nameof(PanelFooterNote));
        OnPropertyChanged(nameof(RunButtonText));
        RaiseVisibilityState();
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
}
