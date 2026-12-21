using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public enum DescriptionStatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed partial class ScheduleDescriptionViewModel : ObservableObject, IDisposable
{
    private readonly Guid _periodId;
    private readonly Guid _versionId;
    private readonly int _year;
    private readonly int _month;
    private readonly int _versionNumber;
    private readonly ScheduleDescriptionService _service;
    private readonly IInferenceEngine _engine;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly LocalizationService _localization;
    private readonly AppThemeService _themeService;

    private ScheduleDescriptionDraft? _draft;
    private string? _narrativeText;
    private CancellationTokenSource? _operationCts;
    private bool _initialized;
    private bool _disposed;
    private bool _closeRequested;
    private bool _isReloading;
    private int _loadSequence;
    private string? _statusKey;

    [ObservableProperty]
    private LanguageOption _selectedLanguage = null!;

    [ObservableProperty]
    private string _targetText = string.Empty;

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private string _descriptionText = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private DescriptionStatusKind _statusKind = DescriptionStatusKind.Info;

    [ObservableProperty]
    private bool _isGenerating;

    public ScheduleDescriptionViewModel(
        ScheduleDescriptionDialogContext context,
        ScheduleDescriptionService service,
        IInferenceEngine engine,
        ISettingsDialogService settingsDialog,
        LocalizationService localization,
        AppThemeService themeService
    )
    {
        _periodId = context.PeriodId;
        _versionId = context.VersionId;
        _year = context.Year;
        _month = context.Month;
        _versionNumber = context.VersionNumber;
        _service = service;
        _engine = engine;
        _settingsDialog = settingsDialog;
        _localization = localization;
        _themeService = themeService;

        Languages =
        [
            new LanguageOption("ru", localization["LanguageRussian"]),
            new LanguageOption("uk", localization["LanguageUkrainian"]),
            new LanguageOption("en", localization["LanguageEnglish"]),
        ];
        var uiLanguage = ScheduleDescriptionService.NormalizeLanguage(localization.Culture.TwoLetterISOLanguageName);
        _selectedLanguage = Languages.FirstOrDefault(option => option.Code == uiLanguage) ?? Languages[0];
        _targetText = localization
            .Format(
                "DescriptionTargetFormat",
                ScheduleFormatting.FormatPeriodTitle(_year, _month, localization.Culture),
                _versionNumber,
                string.Empty
            )
            .TrimEnd(' ', '(', ')', ',');
        _modelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);

        _engine.StatusChanged += OnEngineStatusChanged;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public event EventHandler? CloseRequested;

    public IReadOnlyList<LanguageOption> Languages { get; }

    public bool IsNotGenerating => !IsGenerating;

    public bool IsIdle => _draft is not null && !IsGenerating && !_isReloading;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public string StatusGlyph =>
        StatusKind switch
        {
            DescriptionStatusKind.Success => "✓",
            DescriptionStatusKind.Warning => "!",
            DescriptionStatusKind.Error => "×",
            _ => "i",
        };

    public bool HasDescription => !string.IsNullOrWhiteSpace(DescriptionText);

    public async Task InitializeAsync()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        RefreshModelStatus();
        await ReloadAsync(SelectedLanguage.Code, CancellationToken.None);
        if (_disposed)
        {
            return;
        }

        StartModelLoadIfConfigured();
    }

    public void RequestClose()
    {
        if (_disposed || !IsGenerating)
        {
            return;
        }

        _closeRequested = true;
        _operationCts?.Cancel();
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (!_initialized || value is null || IsGenerating)
        {
            return;
        }

        _ = ReloadAsync(value.Code, CancellationToken.None);
    }

    partial void OnIsGeneratingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotGenerating));
        OnPropertyChanged(nameof(IsIdle));
        GenerateNarrativeCommand.NotifyCanExecuteChanged();
        CancelGenerationCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        SaveToFileCommand.NotifyCanExecuteChanged();
    }

    partial void OnDescriptionTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(IsIdle));
        CopyCommand.NotifyCanExecuteChanged();
        SaveToFileCommand.NotifyCanExecuteChanged();
    }

    partial void OnStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
    }

    partial void OnStatusKindChanged(DescriptionStatusKind value)
    {
        OnPropertyChanged(nameof(StatusGlyph));
    }

    private void SetStatus(string text, DescriptionStatusKind kind = DescriptionStatusKind.Info)
    {
        _statusKey = null;
        StatusKind = kind;
        StatusText = text;
    }

    private void SetStatusKey(string key, DescriptionStatusKind kind = DescriptionStatusKind.Info)
    {
        _statusKey = key;
        StatusKind = kind;
        StatusText = _localization[key];
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task GenerateNarrativeAsync()
    {
        var draft = _draft;
        if (!CanGenerate() || draft is null)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        _closeRequested = false;
        IsGenerating = true;
        SetStatusKey("DescriptionGenerating");
        try
        {
            var factual = draft.FactualText;
            var language = draft.Language;
            var narrative = await _service.WriteNarrativeAsync(factual, language, cts.Token);
            if (_disposed || !ReferenceEquals(_draft, draft))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(narrative))
            {
                throw new AiInferenceException(AiInferenceErrorCode.GenerationFailed, "empty_description");
            }

            _narrativeText = narrative.Trim();
            UpdateDescriptionText();
            SetStatusKey("DescriptionNarrativeReady", DescriptionStatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && !_closeRequested)
            {
                SetStatusKey("AiStatusCancelled", DescriptionStatusKind.Warning);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed)
            {
                _narrativeText = null;
                UpdateDescriptionText();
                SetStatus(
                    _localization.Format("DescriptionModelFailedFormat", AiFormatter.DescribeError(ex, _localization)),
                    DescriptionStatusKind.Warning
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
                IsGenerating = false;
                RefreshModelStatus();
            }

            if (_closeRequested && !_disposed)
            {
                _closeRequested = false;
                FinishAndClose();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelGeneration))]
    private void CancelGeneration()
    {
        if (!IsGenerating)
        {
            return;
        }

        SetStatusKey("AiStatusCancelling");
        _operationCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanUseText))]
    private void Copy()
    {
        try
        {
            Clipboard.SetText(DescriptionText);
            SetStatusKey("DescriptionCopied", DescriptionStatusKind.Success);
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or ThreadStateException)
        {
            SetStatus(_localization.Format("DescriptionCopyFailedFormat", ex.Message), DescriptionStatusKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseText))]
    private async Task SaveToFileAsync()
    {
        if (!CanUseText())
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = _localization["DescriptionFileDialogTitle"],
            Filter = _localization["DescriptionFileDialogFilter"],
            AddExtension = true,
            OverwritePrompt = true,
            FileName = BuildDefaultFileName(),
        };
        var owner = System
            .Windows.Application.Current?.Windows.OfType<Window>()
            .FirstOrDefault(candidate => candidate.IsActive && candidate.IsVisible)
            ?? System.Windows.Application.Current?.MainWindow;
        var dialogOwner = owner is { IsVisible: true } ? owner : null;

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(dialogOwner);
        }

        if (accepted != true)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(dialog.FileName, DescriptionText, new UTF8Encoding(false));
            if (!_disposed)
            {
                SetStatus(
                    _localization.Format("DescriptionSavedFileFormat", dialog.FileName),
                    DescriptionStatusKind.Success
                );
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!_disposed)
            {
                SetStatus(
                    _localization.Format("DescriptionSaveFileErrorFormat", ex.Message),
                    DescriptionStatusKind.Error
                );
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private void OpenModelSettings()
    {
        if (IsGenerating)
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

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (IsGenerating)
        {
            return;
        }

        FinishAndClose();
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

    private async Task ReloadAsync(string languageCode, CancellationToken cancellationToken)
    {
        var sequence = Interlocked.Increment(ref _loadSequence);
        _isReloading = true;
        OnPropertyChanged(nameof(IsIdle));
        GenerateNarrativeCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        SaveToFileCommand.NotifyCanExecuteChanged();
        try
        {
            var draft = await _service.PrepareAsync(_periodId, _versionId, languageCode, cancellationToken);
            if (_disposed || sequence != _loadSequence)
            {
                return;
            }

            _draft = draft;
            _narrativeText = null;
            TargetText = FormatTarget(draft);
            UpdateDescriptionText();
            SetStatusKey("DescriptionFactualReady");
            CopyCommand.NotifyCanExecuteChanged();
            SaveToFileCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed && sequence == _loadSequence)
            {
                _draft = null;
                _narrativeText = null;
                DescriptionText = string.Empty;
                SetStatus(UiErrorMapper.Describe(ex, _localization), DescriptionStatusKind.Error);
            }
        }
        finally
        {
            if (!_disposed && sequence == _loadSequence)
            {
                _isReloading = false;
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(IsNotGenerating));
                GenerateNarrativeCommand.NotifyCanExecuteChanged();
                CopyCommand.NotifyCanExecuteChanged();
                SaveToFileCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string BuildDefaultFileName()
    {
        var name = _localization.Format(
            "DescriptionDefaultFileNameFormat",
            _year,
            _month,
            _versionNumber,
            SelectedLanguage.Code
        );
        return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private void UpdateDescriptionText()
    {
        if (_draft is null)
        {
            DescriptionText = string.Empty;
            return;
        }

        DescriptionText = ScheduleDescriptionService.ComposeDocument(
            _draft.FactualText,
            _narrativeText,
            _draft.Language
        );
    }

    private string FormatTarget(ScheduleDescriptionDraft draft)
    {
        var view = draft.View;
        var summary = new VersionSummary(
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
        return _localization.Format(
            "DescriptionTargetFormat",
            ScheduleFormatting.FormatPeriodTitle(draft.Year, draft.Month, _localization.Culture),
            draft.VersionNumber,
            PeriodItemViewModel.VersionStatusText(summary, _localization)
        );
    }

    private void FinishAndClose()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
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

    private void RefreshModelStatus()
    {
        if (!_disposed)
        {
            ModelStatusText = AiFormatter.ModelStatusText(_engine.Status, _localization);
        }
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
            if (_draft is not null && !_disposed)
            {
                TargetText = FormatTarget(_draft);
            }

            if (_statusKey is not null && !_disposed)
            {
                StatusText = _localization[_statusKey];
            }
        }
    }

    private bool CanGenerate() => _draft is not null && !IsGenerating && !_isReloading;

    private bool CanCancelGeneration() => IsGenerating;

    private bool CanUseText() => !IsGenerating && !_isReloading && !string.IsNullOrWhiteSpace(DescriptionText);

    private bool CanOpenSettings() => !IsGenerating;

    private bool CanClose() => !IsGenerating;
}
