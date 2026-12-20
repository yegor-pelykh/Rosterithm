using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class CalculationResultViewModel : ObservableObject, IDisposable
{
    private readonly SolverReport _report;
    private readonly CalculationResultDialogContext _context;
    private readonly LocalizationService _localization;
    private readonly IReadOnlyList<VerificationFinding> _verificationFindings;
    private IReadOnlyList<CalculationReportReasonItem> _reasons;

    private CalculationResultFollowUp _result = CalculationResultFollowUp.Close;
    private bool _closeRequested;
    private bool _disposed;

    public CalculationResultViewModel(
        CalculationResultDialogContext context,
        FailureAnalysisService analysisService,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        LocalizationService localization
    )
    {
        _context = context;
        _report = context.Report;
        _verificationFindings = context.VerificationFindings ?? [];
        _localization = localization;
        _reasons = ScheduleReportFormatter.FormatFailureReasons(_report, _localization);
        Analysis = new FailureAnalysisViewModel(
            analysisService,
            engine,
            settingsDialog,
            localization,
            context.Request,
            _report,
            _verificationFindings,
            context.UserText,
            context.SourceKind
        );

        Analysis.PropertyChanged += OnAnalysisPropertyChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler? CloseRequested;

    public FailureAnalysisViewModel Analysis { get; }

    public OptimizationStatus Status => _report.Status;

    public string StatusText => ScheduleReportFormatter.StatusText(_report.Status, _localization);

    public string TimeText => _localization.Format("CalculationTimeLineFormat", _report.WallTimeSeconds);

    public string PeriodTitle =>
        ScheduleFormatting.FormatPeriodTitle(_context.Request.Year, _context.Request.Month, _localization.Culture);

    public bool HasVerificationFindings => _verificationFindings.Count > 0;

    public string VerificationSummaryText =>
        _localization.Format("VerificationFailedFormat", _verificationFindings.Count);

    public bool ShowInfeasibleReasons => _report.Status == OptimizationStatus.Infeasible;

    public IReadOnlyList<CalculationReportReasonItem> Reasons => _reasons;

    public bool HasReasons => _reasons.Count > 0;

    public bool ShowUnknownReason => ShowInfeasibleReasons && _reasons.Count == 0;

    public string UnknownReasonText => _localization["CalculationInfeasibleUnknownReason"];

    public string TechnicalDetailsText => ScheduleReportFormatter.FormatTechnicalDetails(_report, _localization);

    public bool HasTechnicalDetails => !string.IsNullOrWhiteSpace(TechnicalDetailsText);

    public bool AllowNavigation => _context.AllowSettingsNavigation;

    public bool ShowSettingsHint => !AllowNavigation;

    public bool IsAnalyzing => Analysis.IsAnalyzing;

    public bool IsNotAnalyzing => !IsAnalyzing;

    public CalculationResultFollowUp Result => _result;

    public void RequestClose()
    {
        if (_disposed)
        {
            return;
        }

        if (Analysis.IsAnalyzing)
        {
            _closeRequested = true;
            Analysis.RequestCancel();
            return;
        }

        Finish();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Analysis.PropertyChanged -= OnAnalysisPropertyChanged;
        _localization.PropertyChanged -= OnLocalizationChanged;
        Analysis.Dispose();
    }

    [RelayCommand]
    private void Close()
    {
        _result = CalculationResultFollowUp.Close;
        RequestClose();
    }

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void OpenPlanningSettings()
    {
        _result = CalculationResultFollowUp.OpenPlanningSettings;
        RequestClose();
    }

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void OpenPeriodSettings()
    {
        _result = CalculationResultFollowUp.OpenPeriodSettings;
        RequestClose();
    }

    private bool CanNavigate() => AllowNavigation && !Analysis.IsAnalyzing;

    private void Finish()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnAnalysisPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FailureAnalysisViewModel.IsAnalyzing))
        {
            return;
        }

        OnPropertyChanged(nameof(IsAnalyzing));
        OnPropertyChanged(nameof(IsNotAnalyzing));
        OpenPlanningSettingsCommand.NotifyCanExecuteChanged();
        OpenPeriodSettingsCommand.NotifyCanExecuteChanged();
        if (!Analysis.IsAnalyzing && _closeRequested)
        {
            _closeRequested = false;
            Finish();
        }
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("Item[]" or nameof(LocalizationService.Culture) or "" or null))
        {
            return;
        }

        _reasons = ScheduleReportFormatter.FormatFailureReasons(_report, _localization);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(PeriodTitle));
        OnPropertyChanged(nameof(VerificationSummaryText));
        OnPropertyChanged(nameof(Reasons));
        OnPropertyChanged(nameof(HasReasons));
        OnPropertyChanged(nameof(ShowUnknownReason));
        OnPropertyChanged(nameof(UnknownReasonText));
        OnPropertyChanged(nameof(TechnicalDetailsText));
        OnPropertyChanged(nameof(HasTechnicalDetails));
    }
}
