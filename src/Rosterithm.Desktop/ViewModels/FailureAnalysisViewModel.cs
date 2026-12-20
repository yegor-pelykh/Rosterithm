using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public enum AnalysisStatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record FailureAnalysisCauseItem(string Title, string Explanation, string Evidence)
{
    public bool HasEvidence => !string.IsNullOrWhiteSpace(Evidence);
}

public sealed record FailureAnalysisSuggestionItem(string Title, string Explanation, string Effect, bool Recommended)
{
    public bool HasEffect => !string.IsNullOrWhiteSpace(Effect);
}

public sealed partial class FailureAnalysisViewModel : ObservableObject, IDisposable
{
    private readonly FailureAnalysisService _service;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly LocalizationService _localization;
    private readonly ScheduleOptimizationRequest _request;
    private readonly SolverReport _report;
    private readonly IReadOnlyList<VerificationFinding> _verificationFindings;
    private readonly string? _userText;
    private readonly FailureAnalysisSourceKind _sourceKind;

    private CancellationTokenSource? _operationCts;
    private bool _disposed;
    private string? _statusKey;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private AnalysisStatusKind _statusKind = AnalysisStatusKind.Info;

    [ObservableProperty]
    private bool _isAnalyzing;

    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private string _modelBlockReasonText = string.Empty;

    public FailureAnalysisViewModel(
        FailureAnalysisService service,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        LocalizationService localization,
        ScheduleOptimizationRequest request,
        SolverReport report,
        IReadOnlyList<VerificationFinding> verificationFindings,
        string? userText = null,
        FailureAnalysisSourceKind sourceKind = FailureAnalysisSourceKind.ManualCalculation
    )
    {
        _service = service;
        _engine = engine;
        _settingsDialog = settingsDialog;
        _localization = localization;
        _request = request;
        _report = report;
        _verificationFindings = verificationFindings;
        _userText = userText;
        _sourceKind = sourceKind;
        _modelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        UpdateModelBlockReason();

        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public ObservableCollection<FailureAnalysisCauseItem> Causes { get; } = [];

    public ObservableCollection<FailureAnalysisSuggestionItem> Suggestions { get; } = [];

    public bool IsNotAnalyzing => !IsAnalyzing;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool HasCauses => Causes.Count > 0;

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool HasModelBlockReason => !string.IsNullOrWhiteSpace(ModelBlockReasonText);

    public bool CanAnalyze => !IsAnalyzing && ModelStateAllowsRun(_engine.Status.State);

    public bool CanCancel => IsAnalyzing;

    public bool CanOpenSettings => !IsAnalyzing;

    public string StatusGlyph =>
        StatusKind switch
        {
            AnalysisStatusKind.Success => "✓",
            AnalysisStatusKind.Warning => "!",
            AnalysisStatusKind.Error => "×",
            _ => "i",
        };

    public string AnalyzeButtonText =>
        _localization[HasResult ? "FailureAnalysisButtonRepeat" : "FailureAnalysisButtonAnalyze"];

    public void RequestCancel()
    {
        if (!IsAnalyzing)
        {
            return;
        }

        SetStatusKey("FailureAnalysisCancelling", AnalysisStatusKind.Info);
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
        catch (ObjectDisposedException) { }
    }

    partial void OnIsAnalyzingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotAnalyzing));
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenSettings));
        AnalyzeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasResultChanged(bool value)
    {
        OnPropertyChanged(nameof(AnalyzeButtonText));
    }

    partial void OnStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
    }

    partial void OnStatusKindChanged(AnalysisStatusKind value)
    {
        OnPropertyChanged(nameof(StatusGlyph));
    }

    partial void OnModelBlockReasonTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasModelBlockReason));
    }

    private void SetStatus(string text, AnalysisStatusKind kind)
    {
        _statusKey = null;
        StatusKind = kind;
        StatusText = text;
    }

    private void SetStatusKey(string key, AnalysisStatusKind kind)
    {
        _statusKey = key;
        StatusKind = kind;
        StatusText = _localization[key];
    }

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        if (!CanAnalyze)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        ClearResult();
        IsAnalyzing = true;
        SetStatusKey("FailureAnalysisAnalyzing", AnalysisStatusKind.Info);
        try
        {
            var language = FailureAnalysisService.NormalizeLanguage(_localization.Culture.TwoLetterISOLanguageName);
            var result = await _service.AnalyzeAsync(
                _request,
                _report,
                _verificationFindings,
                language,
                _userText,
                _sourceKind,
                cts.Token
            );
            if (_disposed)
            {
                return;
            }

            ApplyResult(result);
            SetStatusKey("FailureAnalysisReady", AnalysisStatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                SetStatusKey("FailureAnalysisCancelled", AnalysisStatusKind.Warning);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
                SetStatus(
                    _localization.Format("FailureAnalysisFailedFormat", AiFormatter.DescribeError(ex, _localization)),
                    AnalysisStatusKind.Warning
                );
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
                IsAnalyzing = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        RequestCancel();
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private void OpenModelSettings()
    {
        if (IsAnalyzing)
        {
            return;
        }

        _settingsDialog.ShowSettings(openModelSection: true);
        if (!_disposed)
        {
            RefreshModelStatus();
            StartModelLoadIfConfigured();
        }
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

    private void ApplyResult(FailureAnalysisResult result)
    {
        SummaryText = result.Summary ?? string.Empty;
        Causes.Clear();
        foreach (var cause in result.Causes)
        {
            Causes.Add(new FailureAnalysisCauseItem(cause.Title, cause.Explanation, cause.Evidence));
        }

        Suggestions.Clear();
        foreach (var suggestion in result.Suggestions)
        {
            Suggestions.Add(
                new FailureAnalysisSuggestionItem(
                    suggestion.Title,
                    suggestion.Explanation,
                    suggestion.Effect,
                    suggestion.Recommended
                )
            );
        }

        HasResult = !string.IsNullOrWhiteSpace(SummaryText) || Causes.Count > 0 || Suggestions.Count > 0;
        OnPropertyChanged(nameof(HasCauses));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(AnalyzeButtonText));
        AnalyzeCommand.NotifyCanExecuteChanged();
    }

    private void ClearResult()
    {
        SummaryText = string.Empty;
        Causes.Clear();
        Suggestions.Clear();
        HasResult = false;
        OnPropertyChanged(nameof(HasCauses));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(AnalyzeButtonText));
    }

    private static bool ModelStateAllowsRun(InferenceEngineState state)
    {
        return state is not (InferenceEngineState.NotConfigured or InferenceEngineState.Failed);
    }

    private void UpdateModelBlockReason()
    {
        var status = _engine.Status;
        ModelBlockReasonText = status.State switch
        {
            InferenceEngineState.NotConfigured => _localization["AiModelBlockNotConfigured"],
            InferenceEngineState.Failed => _localization.Format(
                "AiModelBlockFailedFormat",
                AiFormatter.DescribeModelFailure(status.Detail, _localization)
            ),
            _ => string.Empty,
        };
    }

    private void RefreshModelStatus()
    {
        if (_disposed)
        {
            return;
        }

        ModelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        UpdateModelBlockReason();
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(AnalyzeButtonText));
        AnalyzeCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
    }

    private void OnEngineStatusChanged(object? sender, InferenceEngineStatus e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(RefreshModelStatus));
            return;
        }

        RefreshModelStatus();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "Item[]" or nameof(LocalizationService.Culture) or "" or null)
        {
            RefreshModelStatus();
            if (_statusKey is not null && !_disposed)
            {
                StatusText = _localization[_statusKey];
            }
        }
    }
}
