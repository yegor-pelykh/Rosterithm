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
    private string _summaryText;

    private CalculationResultFollowUp _result = CalculationResultFollowUp.Close;
    private bool _disposed;

    public CalculationResultViewModel(
        CalculationResultDialogContext context,
        ScheduleDiagnosisService diagnosisService,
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
        _summaryText = BuildSummaryText();
        Diagnosis = new AiDiagnosisViewModel(diagnosisService, engine, settingsDialog, localization);
        Diagnosis.SetContext(context.Request, _report, _verificationFindings);
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler? CloseRequested;

    public AiDiagnosisViewModel Diagnosis { get; }

    public OptimizationStatus Status => _report.Status;

    public string StatusText => ScheduleReportFormatter.StatusText(_report.Status, _localization);

    public string TimeText => _localization.Format("CalculationTimeLineFormat", _report.WallTimeSeconds);

    public string PeriodTitle =>
        ScheduleFormatting.FormatPeriodTitle(_context.Request.Year, _context.Request.Month, _localization.Culture);

    public bool HasVerificationFindings => _verificationFindings.Count > 0;

    public string VerificationSummaryText =>
        _localization.Format("VerificationFailedFormat", _verificationFindings.Count);

    public bool ShowInfeasibleReasons => _report.Status == OptimizationStatus.Infeasible;

    public bool ShowFailureAiHelpCallout =>
        Diagnosis.HasHelp
        && _report.Status is OptimizationStatus.Infeasible or OptimizationStatus.Unknown or OptimizationStatus.Error;

    public IReadOnlyList<CalculationReportReasonItem> Reasons => _reasons;

    public bool HasReasons => _reasons.Count > 0;

    public bool ShowUnknownReason => ShowInfeasibleReasons && _reasons.Count == 0;

    public string UnknownReasonText => _localization["CalculationInfeasibleUnknownReason"];

    public string SummaryText => _summaryText;

    public bool HasSummaryText => !string.IsNullOrWhiteSpace(_summaryText);

    public string TechnicalDetailsText => ScheduleReportFormatter.FormatTechnicalDetails(_report, _localization);

    public bool HasTechnicalDetails => !string.IsNullOrWhiteSpace(TechnicalDetailsText);

    public bool AllowNavigation => _context.AllowSettingsNavigation;

    public bool ShowSettingsHint => !AllowNavigation;

    public CalculationResultFollowUp Result => _result;

    public void RequestClose()
    {
        if (_disposed)
        {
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
        _localization.PropertyChanged -= OnLocalizationChanged;
        Diagnosis.Dispose();
    }

    private string BuildSummaryText()
    {
        return _report.Status == OptimizationStatus.Infeasible
            ? string.Empty
            : ScheduleReportFormatter.FormatSummary(_report, _context.Request.Roster, _localization);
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

    private bool CanNavigate() => AllowNavigation;

    private void Finish()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("Item[]" or nameof(LocalizationService.Culture) or "" or null))
        {
            return;
        }

        _reasons = ScheduleReportFormatter.FormatFailureReasons(_report, _localization);
        _summaryText = BuildSummaryText();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(PeriodTitle));
        OnPropertyChanged(nameof(VerificationSummaryText));
        OnPropertyChanged(nameof(Reasons));
        OnPropertyChanged(nameof(HasReasons));
        OnPropertyChanged(nameof(ShowUnknownReason));
        OnPropertyChanged(nameof(UnknownReasonText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(HasSummaryText));
        OnPropertyChanged(nameof(TechnicalDetailsText));
        OnPropertyChanged(nameof(HasTechnicalDetails));
    }
}
