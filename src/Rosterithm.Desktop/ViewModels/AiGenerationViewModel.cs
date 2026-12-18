using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Planning;

namespace Rosterithm.Desktop.ViewModels;

public enum AiGenerationStage
{
    Input,
    Interpreting,
    Review,
    Generating,
    Done,
}

public sealed record AiClarificationItem(string Message, IReadOnlyList<string> Options)
{
    public bool HasOptions => Options.Count > 0;
}

public sealed partial class AiGenerationViewModel : ObservableObject, IDisposable
{
    private readonly AiScheduleGenerationService _aiService;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;

    private CancellationTokenSource? _operationCts;
    private AiInterpretationResult? _result;
    private bool _closeRequested;
    private bool _initialized;
    private bool _disposed;

    [ObservableProperty]
    private PeriodMonthOption _selectedMonth = null!;

    [ObservableProperty]
    private int _selectedYear;

    [ObservableProperty]
    private string _sourceText = string.Empty;

    [ObservableProperty]
    private AiGenerationStage _stage = AiGenerationStage.Input;

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private string _operationMessage = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _reportText = string.Empty;

    [ObservableProperty]
    private bool _hasClarifications;

    [ObservableProperty]
    private bool _hasUnsupported;

    public AiGenerationViewModel(
        int defaultYear,
        int defaultMonth,
        AiScheduleGenerationService aiService,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        IUserDialogService dialogs,
        LocalizationService localization
    )
    {
        _aiService = aiService;
        _engine = engine;
        _settingsDialog = settingsDialog;
        _dialogs = dialogs;
        _localization = localization;

        Months = Enumerable
            .Range(1, 12)
            .Select(month =>
            {
                var name = new DateTime(2000, month, 1).ToString("MMMM", localization.Culture);
                if (name.Length > 0)
                {
                    name = char.ToUpper(name[0], localization.Culture) + name[1..];
                }

                return new PeriodMonthOption(month, name);
            })
            .ToArray();
        var firstYear = Math.Min(defaultYear, DateTime.Today.Year) - 2;
        Years = Enumerable.Range(firstYear, 10).ToArray();
        _selectedYear = defaultYear;
        var safeMonth = Math.Clamp(defaultMonth, 1, 12);
        _selectedMonth = Months[safeMonth - 1];
        _modelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);

        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler<AiGenerationOutcome?>? CloseRequested;

    public IReadOnlyList<PeriodMonthOption> Months { get; }

    public IReadOnlyList<int> Years { get; }

    public ObservableCollection<AiClarificationItem> Clarifications { get; } = [];

    public ObservableCollection<string> Unsupported { get; } = [];

    public AiGenerationOutcome? Outcome { get; private set; }

    public bool IsInput => Stage == AiGenerationStage.Input;

    public bool IsInterpreting => Stage == AiGenerationStage.Interpreting;

    public bool IsReview => Stage == AiGenerationStage.Review;

    public bool IsGenerating => Stage == AiGenerationStage.Generating;

    public bool IsDone => Stage == AiGenerationStage.Done;

    public bool IsBusy => IsInterpreting || IsGenerating;

    public bool HasOperationMessage => !string.IsNullOrEmpty(OperationMessage);

    public bool CanInterpret => Stage == AiGenerationStage.Input && !IsBusy;

    public bool CanConfirm => Stage == AiGenerationStage.Review && _result?.CanConfirm == true;

    public bool CanCancel => IsBusy;

    public bool CanOpenSettings => !IsBusy;

    public bool CanSelectPeriod => IsInput;

    public bool HasReport => !string.IsNullOrEmpty(ReportText);

    public string TextCounterText =>
        _localization.Format(
            "AiTextCounterFormat",
            (SourceText ?? string.Empty).Trim().Length,
            AiTextPolicy.MaxTextLength
        );

    public void Initialize()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        RefreshModelStatus();
        StartModelLoadIfConfigured();
    }

    public void RequestClose()
    {
        if (_disposed)
        {
            return;
        }

        if (IsBusy)
        {
            _closeRequested = true;
            OperationMessage = _localization["AiStatusCancelling"];
            OnPropertyChanged(nameof(HasOperationMessage));
            _operationCts?.Cancel();
        }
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

    partial void OnReportTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasReport));
    }

    [RelayCommand(CanExecute = nameof(CanInterpret))]
    private async Task InterpretAsync()
    {
        if (!CanInterpret)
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
            var result = await _aiService.InterpretAsync(SelectedYear, SelectedMonth.Month, text, cts.Token);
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

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (!CanConfirm || _result?.Plan is not { } plan)
        {
            return;
        }

        var rawJson = _result.RawJson;
        var text = (SourceText ?? string.Empty).Trim();
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        _closeRequested = false;
        Outcome = null;
        OperationMessage = _localization["AiStatusGenerating"];
        SetStage(AiGenerationStage.Generating);
        try
        {
            var outcome = await _aiService.GenerateAsync(plan, text, rawJson, cts.Token);
            if (_disposed)
            {
                return;
            }

            Outcome = outcome;
            ReportText = BuildReportText(outcome, plan);
            OperationMessage = _localization["AiStatusGenerationDone"];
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
        if (IsBusy)
        {
            return;
        }

        SetStage(AiGenerationStage.Input);
    }

    [RelayCommand]
    private void Close()
    {
        if (IsBusy)
        {
            return;
        }

        CloseRequested?.Invoke(this, Outcome);
    }

    private bool CanChooseOption() => !IsBusy;

    private bool CanGoBackToText() => IsReview && !IsBusy;

    private void SetStage(AiGenerationStage stage)
    {
        if (Stage == stage)
        {
            RaiseStageState();
            return;
        }

        Stage = stage;
    }

    private void ApplyResult(AiInterpretationResult result)
    {
        _result = result;
        SummaryText = result.Plan is null
            ? _localization["AiSummaryNoPlan"]
            : AiFormatter.FormatSummary(result.Plan, _localization);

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

    private string BuildReportText(AiGenerationOutcome outcome, AiInterpretedPlan plan)
    {
        var names = plan.Roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
        var lines = new List<string>();
        lines.Add(localizationText(outcome));
        lines.Add(string.Empty);
        lines.Add(ScheduleReportFormatter.FormatReport(outcome.Report, names, _localization));
        if (outcome.VerificationFindings.Count > 0)
        {
            lines.Add(_localization.Format("VerificationFailedFormat", outcome.VerificationFindings.Count));
        }

        return string.Join(Environment.NewLine, lines);

        string localizationText(AiGenerationOutcome value)
        {
            if (value.Status == Rosterithm.Application.Scheduling.OptimizationStatus.Cancelled)
            {
                return _localization["AiDoneCancelled"];
            }

            return value.ProposalCreated ? _localization["AiDoneProposalCreated"] : _localization["AiDoneDraftSaved"];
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
        catch (OperationCanceledException)
        {
            // Background loading was cancelled by a real request or application shutdown.
        }
        catch (AiInferenceException)
        {
            // The engine exposes the failure through Status; the dialog shows it next to the model.
        }
        catch (Exception)
        {
            // Status listeners and the explicit interpret call handle unexpected failures.
        }
    }

    private void OnEngineStatusChanged(object? sender, InferenceEngineStatus e)
    {
        RunOnUiThread(RefreshModelStatus);
    }

    private void RefreshModelStatus()
    {
        if (_disposed)
        {
            return;
        }

        ModelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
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
                if (_result is not null)
                {
                    var stage = Stage;
                    ApplyResult(_result);
                    if (stage != Stage)
                    {
                        SetStage(stage);
                    }

                    if (Outcome is not null && _result.Plan is not null)
                    {
                        ReportText = BuildReportText(Outcome, _result.Plan);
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
        OnPropertyChanged(nameof(CanConfirm));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenSettings));
        OnPropertyChanged(nameof(CanSelectPeriod));
        OnPropertyChanged(nameof(HasReport));
        InterpretCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
        CancelOperationCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
        ChooseOptionCommand.NotifyCanExecuteChanged();
        BackToTextCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }
}
