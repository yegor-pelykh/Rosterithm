using System.Collections.ObjectModel;
using System.ComponentModel;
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

public enum AiGenerationStage
{
    Input,
    Interpreting,
    Review,
    Generating,
    Done,
}

public sealed record AiClarificationOption(string Value, string Label);

public sealed record AiClarificationItem(string Message, IReadOnlyList<AiClarificationOption> Options)
{
    public bool HasOptions => Options.Count > 0;
}

public sealed partial class AiGenerationViewModel : ObservableObject, IDisposable
{
    private readonly AiScheduleGenerationService _aiService;
    private readonly DocumentWorkspace _workspace;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;

    private CancellationTokenSource? _operationCts;
    private AiInterpretationResult? _result;
    private bool _closeRequested;
    private bool _initialized;
    private bool _disposed;
    private int _precheckGeneration;
    private IReadOnlyList<Employee> _activeEmployees = [];
    private IReadOnlyList<string> _activeEmployeeNames = [];
    private IReadOnlyList<string> _availablePositions = [];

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
    private string _reportDetails = string.Empty;

    [ObservableProperty]
    private OptimizationStatus? _reportStatus;

    [ObservableProperty]
    private bool _hasClarifications;

    [ObservableProperty]
    private bool _hasUnsupported;

    [ObservableProperty]
    private bool _hasActiveEmployees;

    [ObservableProperty]
    private string _periodWarningText = string.Empty;

    [ObservableProperty]
    private string _modelBlockReasonText = string.Empty;

    [ObservableProperty]
    private bool _isPrechecking = true;

    [ObservableProperty]
    private string _exampleText = string.Empty;

    public AiGenerationViewModel(
        int defaultYear,
        int defaultMonth,
        AiScheduleGenerationService aiService,
        ScheduleDiagnosisService diagnosisService,
        DocumentWorkspace workspace,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        IUserDialogService dialogs,
        LocalizationService localization
    )
    {
        _aiService = aiService;
        _workspace = workspace;
        _engine = engine;
        _settingsDialog = settingsDialog;
        _dialogs = dialogs;
        _localization = localization;
        Diagnosis = new AiDiagnosisViewModel(diagnosisService, engine, settingsDialog, localization);

        Months = BuildMonths(localization.Culture);
        var firstYear = Math.Min(defaultYear, DateTime.Today.Year) - 2;
        var lastYear = Math.Max(firstYear + 9, defaultYear);
        Years = Enumerable.Range(firstYear, lastYear - firstYear + 1).ToArray();
        _selectedYear = defaultYear;
        var safeMonth = Math.Clamp(defaultMonth, 1, 12);
        _selectedMonth = Months[safeMonth - 1];
        _modelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        UpdateModelBlockReason();

        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler<AiGenerationOutcome?>? CloseRequested;

    public AiDiagnosisViewModel Diagnosis { get; }

    public IReadOnlyList<PeriodMonthOption> Months { get; private set; }

    public IReadOnlyList<int> Years { get; }

    public ObservableCollection<AiClarificationItem> Clarifications { get; } = [];

    public ObservableCollection<string> Unsupported { get; } = [];

    public ObservableCollection<string> ActiveEmployees { get; } = [];

    public AiGenerationOutcome? Outcome { get; private set; }

    public bool IsInput => Stage == AiGenerationStage.Input;

    public bool IsInterpreting => Stage == AiGenerationStage.Interpreting;

    public bool IsReview => Stage == AiGenerationStage.Review;

    public bool IsGenerating => Stage == AiGenerationStage.Generating;

    public bool IsDone => Stage == AiGenerationStage.Done;

    public bool IsBusy => IsInterpreting || IsGenerating;

    public bool HasOperationMessage => !string.IsNullOrEmpty(OperationMessage);

    public bool HasNoActiveEmployees => !IsPrechecking && !HasActiveEmployees;

    public bool HasExample => !string.IsNullOrWhiteSpace(ExampleText);

    public bool HasPeriodWarning => !string.IsNullOrEmpty(PeriodWarningText);

    public bool HasModelBlockReason => !string.IsNullOrEmpty(ModelBlockReasonText);

    public bool CanInterpret =>
        Stage == AiGenerationStage.Input
        && !IsBusy
        && !IsPrechecking
        && HasActiveEmployees
        && !HasPeriodWarning
        && ModelStateAllowsRun(_engine.Status.State);

    public bool CanConfirm => Stage == AiGenerationStage.Review && _result?.CanConfirm == true;

    public bool HasBlockingReview => IsReview && (HasClarifications || HasUnsupported);

    public bool ShowBackSecondary => IsReview && !HasBlockingReview;

    public bool ShowEditTextPrimary => IsReview && HasBlockingReview;

    public bool ShowConfirmButton => IsReview && !HasBlockingReview;

    public bool CanCancel => IsBusy;

    public bool CanOpenSettings => !IsBusy;

    public bool CanSelectPeriod => IsInput;

    public bool HasReport => !string.IsNullOrEmpty(ReportText);

    public bool HasReportDetails => !string.IsNullOrEmpty(ReportDetails);

    public bool HasInterpretDisabledReason =>
        !CanInterpret && !IsBusy && !string.IsNullOrWhiteSpace(InterpretDisabledReason);

    public string InterpretDisabledReason
    {
        get
        {
            if (IsPrechecking)
            {
                return _localization["AiPrecheckLoading"];
            }

            if (!HasActiveEmployees)
            {
                return _localization["AiPrecheckNoEmployeesAction"];
            }

            if (HasPeriodWarning)
            {
                return PeriodWarningText;
            }

            if (!ModelStateAllowsRun(_engine.Status.State))
            {
                return ModelBlockReasonText;
            }

            return string.Empty;
        }
    }

    public bool HasConfirmBlockedReason => !CanConfirm && (HasClarifications || HasUnsupported);

    public string ConfirmBlockedReason =>
        HasConfirmBlockedReason ? _localization["AiConfirmBlockedHint"] : string.Empty;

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
        _ = RefreshPrecheckAsync();
        _ = StartModelLoadDeferredAsync();
    }

    private async Task StartModelLoadDeferredAsync()
    {
        await Task.Delay(250);
        if (_disposed)
        {
            return;
        }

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

    partial void OnSelectedMonthChanged(PeriodMonthOption value)
    {
        if (_initialized && !_disposed)
        {
            _ = RefreshPrecheckAsync();
        }
    }

    partial void OnSelectedYearChanged(int value)
    {
        if (_initialized && !_disposed)
        {
            _ = RefreshPrecheckAsync();
        }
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

    partial void OnReportDetailsChanged(string value)
    {
        OnPropertyChanged(nameof(HasReportDetails));
    }

    partial void OnHasActiveEmployeesChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoActiveEmployees));
        NotifyInterpretState();
    }

    partial void OnPeriodWarningTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasPeriodWarning));
        NotifyInterpretState();
    }

    partial void OnModelBlockReasonTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasModelBlockReason));
        NotifyInterpretState();
    }

    partial void OnIsPrecheckingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoActiveEmployees));
        NotifyInterpretState();
    }

    partial void OnExampleTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasExample));
    }

    private static bool ModelStateAllowsRun(InferenceEngineState state)
    {
        return state is not (InferenceEngineState.NotConfigured or InferenceEngineState.Failed);
    }

    private static IReadOnlyList<PeriodMonthOption> BuildMonths(System.Globalization.CultureInfo culture)
    {
        return Enumerable
            .Range(1, 12)
            .Select(month =>
            {
                var name = new DateTime(2000, month, 1).ToString("MMMM", culture);
                if (name.Length > 0)
                {
                    name = char.ToUpper(name[0], culture) + name[1..];
                }

                return new PeriodMonthOption(month, name);
            })
            .ToArray();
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
        Diagnosis.ClearContext();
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
        Diagnosis.ClearContext();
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
            ReportDetails = ScheduleReportFormatter.FormatTechnicalDetails(outcome.Report, _localization);
            ReportStatus = outcome.Status;
            OperationMessage = _localization["AiStatusGenerationDone"];
            Diagnosis.SetContext(outcome.Request, outcome.Report, outcome.VerificationFindings);
            SetStage(AiGenerationStage.Done);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                ReportText = _localization["AiStatusCancelled"];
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
        _ = RefreshPrecheckAsync();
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

    [RelayCommand]
    private void InsertExample()
    {
        if (IsBusy || !IsInput || string.IsNullOrWhiteSpace(ExampleText))
        {
            return;
        }

        var current = (SourceText ?? string.Empty).TrimEnd();
        SourceText =
            current.Length == 0 ? ExampleText : current + Environment.NewLine + Environment.NewLine + ExampleText;
    }

    [RelayCommand(CanExecute = nameof(CanGoBackToText))]
    private void BackToText()
    {
        if (IsBusy)
        {
            return;
        }

        Diagnosis.ClearContext();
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
        var formatContext = CreateFormatContext(result.Plan);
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

        if (!HasBlockingReview)
        {
            Diagnosis.ClearContext();
            return;
        }

        var plan = _result?.Plan;
        var year = plan?.Year ?? SelectedYear;
        var month = plan?.Month ?? SelectedMonth.Month;
        var periodStart = ScheduleValidator.GetPeriodStart(year, month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(year, month).AddDays(-1);
        var roster = _activeEmployees
            .Select(
                (employee, index) =>
                    new VersionEmployee(
                        employee.Id,
                        employee.LastName,
                        employee.FirstName,
                        employee.Position,
                        periodStart,
                        periodEnd,
                        index
                    )
            )
            .ToArray();
        var fixedAbsences = new Dictionary<(Guid, DateOnly), ScheduleAssignment>();
        if (plan is not null)
        {
            foreach (var absence in plan.Absences)
            {
                var from = absence.From < periodStart ? periodStart : absence.From;
                var to = absence.To > periodEnd ? periodEnd : absence.To;
                for (var date = from; date <= to; date = date.AddDays(1))
                {
                    fixedAbsences[(absence.EmployeeId, date)] = ScheduleAssignment.NonWorking(absence.Status);
                }
            }
        }

        var request = new ScheduleOptimizationRequest(
            year,
            month,
            plan?.Config ?? PlanningConfig.CreateDefault(),
            roster,
            fixedAbsences,
            null,
            null,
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

    private AiFormatContext CreateFormatContext(AiInterpretedPlan? plan)
    {
        var year = plan?.Year ?? SelectedYear;
        var month = plan?.Month ?? SelectedMonth.Month;
        return new AiFormatContext(
            AiFormatKind.Generation,
            ScheduleFormatting.FormatPeriodTitle(year, month, _localization.Culture),
            _activeEmployeeNames,
            _availablePositions
        );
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

    private string BuildReportText(AiGenerationOutcome outcome, AiInterpretedPlan plan)
    {
        var names = plan.Roster.ToDictionary(employee => employee.Id, employee => employee.DisplayName);
        var lines = new List<string>();
        if (outcome.Status == Rosterithm.Application.Scheduling.OptimizationStatus.Cancelled)
        {
            lines.Add(_localization["AiDoneCancelled"]);
            if (outcome.VerificationFindings.Count > 0)
            {
                lines.Add(_localization.Format("VerificationFailedFormat", outcome.VerificationFindings.Count));
            }

            return string.Join(Environment.NewLine, lines);
        }

        lines.Add(outcome.ProposalCreated ? _localization["AiDoneProposalCreated"] : _localization["AiDoneDraftSaved"]);

        lines.Add(string.Empty);
        lines.Add(ScheduleReportFormatter.FormatSummary(outcome.Report, names, _localization));
        if (outcome.VerificationFindings.Count > 0)
        {
            lines.Add(_localization.Format("VerificationFailedFormat", outcome.VerificationFindings.Count));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private async Task RefreshPrecheckAsync()
    {
        if (_disposed)
        {
            return;
        }

        var generation = ++_precheckGeneration;
        IsPrechecking = true;
        try
        {
            var employees = await _workspace.GetEmployeesAsync(includeArchived: false);
            var periods = await _workspace.GetPeriodsAsync();
            if (_disposed || generation != _precheckGeneration)
            {
                return;
            }

            var active = employees
                .Where(employee => !employee.IsArchived)
                .OrderBy(employee => employee.LastName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(employee => employee.FirstName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            _activeEmployees = active;
            _activeEmployeeNames = active.Select(employee => employee.DisplayName).ToArray();
            _availablePositions = active
                .Select(employee => employee.Position)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(position => position, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            ActiveEmployees.Clear();
            foreach (var employee in active)
            {
                ActiveEmployees.Add(
                    _localization.Format("AiEmployeeLineFormat", employee.DisplayName, employee.Position)
                );
            }

            BuildExample(active);
            HasActiveEmployees = active.Length > 0;
            var occupied = periods.Any(period => period.Year == SelectedYear && period.Month == SelectedMonth.Month);
            PeriodWarningText = occupied
                ? _localization.Format(
                    "AiPeriodOccupiedFormat",
                    ScheduleFormatting.FormatPeriodTitle(SelectedYear, SelectedMonth.Month, _localization.Culture)
                )
                : string.Empty;
        }
        catch (Exception) { }
        finally
        {
            if (!_disposed && generation == _precheckGeneration)
            {
                IsPrechecking = false;
                NotifyInterpretState();
            }
        }
    }

    private void BuildExample(IReadOnlyList<Employee> active)
    {
        if (active.Count == 0)
        {
            ExampleText = string.Empty;
            return;
        }

        var lines = new List<string>();
        var first = active[0].DisplayName;
        if (active.Count == 1)
        {
            lines.Add(_localization["AiGenerationExampleWeekdaySingle"]);
            lines.Add(_localization["AiGenerationExampleRest"]);
            lines.Add(_localization["AiGenerationExampleConsecutive"]);
        }
        else
        {
            var second = active[1].DisplayName;
            lines.Add(_localization["AiGenerationExampleDailyRange"]);
            lines.Add(_localization["AiGenerationExampleLimits"]);
            lines.Add(_localization["AiGenerationExampleRest"]);
            lines.Add(_localization["AiGenerationExampleConsecutive"]);
            lines.Add(_localization.Format("AiGenerationExampleVacationFormat", first));
            lines.Add(_localization.Format("AiGenerationExampleCycleFormat", second));
            if (active.Count >= 3)
            {
                lines.Add(_localization.Format("AiGenerationExamplePreferenceFormat", active[2].DisplayName));
            }

            lines.Add(_localization.Format("AiGenerationExampleTogetherFormat", first, second));
        }

        ExampleText = string.Join(Environment.NewLine, lines);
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
        if (_disposed)
        {
            return;
        }

        ModelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        UpdateModelBlockReason();
        NotifyInterpretState();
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
                var month = SelectedMonth?.Month ?? 1;
                Months = BuildMonths(_localization.Culture);
                OnPropertyChanged(nameof(Months));
                SelectedMonth = Months[Math.Clamp(month, 1, 12) - 1];
                _ = RefreshPrecheckAsync();
                if (_result is not null)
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

                    if (Outcome is not null && _result.Plan is not null)
                    {
                        ReportText = BuildReportText(Outcome, _result.Plan);
                        ReportDetails = ScheduleReportFormatter.FormatTechnicalDetails(Outcome.Report, _localization);
                        ReportStatus = Outcome.Status;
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
        OnPropertyChanged(nameof(HasBlockingReview));
        OnPropertyChanged(nameof(ShowBackSecondary));
        OnPropertyChanged(nameof(ShowEditTextPrimary));
        OnPropertyChanged(nameof(ShowConfirmButton));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenSettings));
        OnPropertyChanged(nameof(CanSelectPeriod));
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(HasInterpretDisabledReason));
        OnPropertyChanged(nameof(InterpretDisabledReason));
        OnPropertyChanged(nameof(HasConfirmBlockedReason));
        OnPropertyChanged(nameof(ConfirmBlockedReason));
        OnPropertyChanged(nameof(TextCounterText));
        InterpretCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
        CancelOperationCommand.NotifyCanExecuteChanged();
        OpenModelSettingsCommand.NotifyCanExecuteChanged();
        ChooseOptionCommand.NotifyCanExecuteChanged();
        BackToTextCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private void NotifyInterpretState()
    {
        OnPropertyChanged(nameof(CanInterpret));
        OnPropertyChanged(nameof(HasInterpretDisabledReason));
        OnPropertyChanged(nameof(InterpretDisabledReason));
        InterpretCommand.NotifyCanExecuteChanged();
    }
}
