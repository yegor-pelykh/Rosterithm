using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.AI.Models;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record BackendOption(InferenceBackendPreference Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ThemeOption(AppTheme Value, string DisplayName)
{
    public override string ToString() => DisplayName;

    private bool IsDark => Value == AppTheme.Dark;

    public Brush PreviewWindowBrush =>
        ThemeBrush(IsDark ? AppColors.DarkWindowBackground : AppColors.LightWindowBackground);

    public Brush PreviewSurfaceBrush => ThemeBrush(IsDark ? AppColors.DarkSurface : AppColors.LightSurface);

    public Brush PreviewPanelBrush => ThemeBrush(IsDark ? AppColors.DarkPanel : AppColors.LightPanel);

    public Brush PreviewBorderBrush => ThemeBrush(IsDark ? AppColors.DarkBorder : AppColors.LightBorder);

    public Brush PreviewPrimaryTextBrush => ThemeBrush(IsDark ? AppColors.DarkPrimaryText : AppColors.LightPrimaryText);

    public Brush PreviewSecondaryTextBrush =>
        ThemeBrush(IsDark ? AppColors.DarkSecondaryText : AppColors.LightSecondaryText);

    public Brush PreviewAccentBrush => ThemeBrush(IsDark ? AppColors.DarkAccent : AppColors.LightAccent);

    public Brush PreviewWorkBrush => PreviewPaletteBrush(static palette => palette.WorkBackground);

    public Brush PreviewDayOffBrush => PreviewPaletteBrush(static palette => palette.DayOffBackground);

    public Brush PreviewVacationBrush => PreviewPaletteBrush(static palette => palette.VacationBackground);

    public Brush PreviewSickBrush => PreviewPaletteBrush(static palette => palette.SickLeaveBackground);

    public Brush PreviewEmptyBrush => PreviewPaletteBrush(static palette => palette.EmptyBackground);

    public Brush PreviewConflictBrush => PreviewPaletteBrush(static palette => palette.ConflictColor);

    private Brush PreviewPaletteBrush(Func<AppearanceSettings, string> select) =>
        ThemeBrush(select(AppearanceSettingsPolicy.CreateDefaults(Value)));

    private static Brush ThemeBrush(string? hex) =>
        AppThemeService.TryParseColor(hex, out var color) ? AppThemeService.CreateBrush(color) : Brushes.Transparent;
}

public sealed partial class ColorSettingItem : ObservableObject
{
    [ObservableProperty]
    private string _value;

    public ColorSettingItem(string key, string name, string value)
    {
        Key = key;
        Name = name;
        _value = value;
    }

    public string Key { get; }

    public string Name { get; }

    public Brush PreviewBrush =>
        AppThemeService.TryParseColor(Value, out var color) ? AppThemeService.CreateBrush(color) : Brushes.Transparent;

    public bool IsValidColor => AppearanceSettingsPolicy.IsValidColor(Value);

    partial void OnValueChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewBrush));
        OnPropertyChanged(nameof(IsValidColor));
    }
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;
    private readonly ModelDownloadService _modelDownloadService;
    private readonly IFileDialogService _fileDialogs;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;
    private readonly AppThemeService _themeService;
    private readonly IColorPickerService _colorPicker;

    private CancellationTokenSource? _downloadCts;
    private string? _lastDownloadFolder;
    private bool _closing;
    private bool _initializingAppearance;
    private bool _isSaving;

    [ObservableProperty]
    private LanguageOption _selectedLanguage = null!;

    [ObservableProperty]
    private string _modelPath = string.Empty;

    [ObservableProperty]
    private int _selectedContextSize;

    [ObservableProperty]
    private int _selectedThreads;

    [ObservableProperty]
    private BackendOption _selectedBackend = null!;

    [ObservableProperty]
    private ThemeOption _selectedTheme = null!;

    [ObservableProperty]
    private double _rowHeight;

    [ObservableProperty]
    private double _dayColumnWidth;

    [ObservableProperty]
    private double _employeeColumnWidth;

    [ObservableProperty]
    private double _cellFontSize;

    [ObservableProperty]
    private bool _showShiftTime;

    [ObservableProperty]
    private bool _showShiftDuration;

    [ObservableProperty]
    private bool _showPosition;

    [ObservableProperty]
    private bool _highlightWeekends;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadPercent;

    [ObservableProperty]
    private string _downloadStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasDownloadError;

    public SettingsViewModel(
        AppSettingsService settingsService,
        ModelDownloadService modelDownloadService,
        IFileDialogService fileDialogs,
        IUserDialogService dialogs,
        LocalizationService localization,
        AppThemeService themeService,
        IColorPickerService colorPicker
    )
    {
        _settingsService = settingsService;
        _modelDownloadService = modelDownloadService;
        _fileDialogs = fileDialogs;
        _dialogs = dialogs;
        _localization = localization;
        _themeService = themeService;
        _colorPicker = colorPicker;

        Languages =
        [
            new LanguageOption("ru", localization["LanguageRussian"]),
            new LanguageOption("uk", localization["LanguageUkrainian"]),
            new LanguageOption("en", localization["LanguageEnglish"]),
        ];
        ContextSizes = AppSettingsPolicy.SupportedContextSizes;
        ThreadChoices = Enumerable.Range(1, settingsService.MaxThreads).ToArray();
        Backends =
        [
            new BackendOption(InferenceBackendPreference.Auto, localization["SettingsBackendAuto"]),
            new BackendOption(InferenceBackendPreference.Vulkan, localization["SettingsBackendVulkan"]),
            new BackendOption(InferenceBackendPreference.Cpu, localization["SettingsBackendCpu"]),
        ];
        Themes =
        [
            new ThemeOption(AppTheme.Light, localization["ThemeLight"]),
            new ThemeOption(AppTheme.Dark, localization["ThemeDark"]),
        ];

        var current = settingsService.Current;
        var appearance = AppearanceSettingsPolicy.Normalize(current.Appearance);
        _selectedLanguage = Languages.FirstOrDefault(option => option.Code == current.Language) ?? Languages[0];
        _modelPath = current.ModelPath ?? string.Empty;
        _selectedContextSize = current.ContextSize;
        _selectedThreads = current.Threads;
        _selectedBackend = Backends.FirstOrDefault(option => option.Value == current.Backend) ?? Backends[0];

        _initializingAppearance = true;
        _selectedTheme = Themes.FirstOrDefault(option => option.Value == appearance.Theme) ?? Themes[0];
        _rowHeight = appearance.RowHeight;
        _dayColumnWidth = appearance.DayColumnWidth;
        _employeeColumnWidth = appearance.EmployeeColumnWidth;
        _cellFontSize = appearance.CellFontSize;
        _showShiftTime = appearance.ShowShiftTime;
        _showShiftDuration = appearance.ShowShiftDuration;
        _showPosition = appearance.ShowPosition;
        _highlightWeekends = appearance.HighlightWeekends;
        ColorItems =
        [
            new ColorSettingItem(
                "WorkBackground",
                localization["SettingsColorWorkBackground"],
                appearance.WorkBackground
            ),
            new ColorSettingItem(
                "WorkForeground",
                localization["SettingsColorWorkForeground"],
                appearance.WorkForeground
            ),
            new ColorSettingItem(
                "DayOffBackground",
                localization["SettingsColorDayOffBackground"],
                appearance.DayOffBackground
            ),
            new ColorSettingItem(
                "DayOffForeground",
                localization["SettingsColorDayOffForeground"],
                appearance.DayOffForeground
            ),
            new ColorSettingItem(
                "VacationBackground",
                localization["SettingsColorVacationBackground"],
                appearance.VacationBackground
            ),
            new ColorSettingItem(
                "VacationForeground",
                localization["SettingsColorVacationForeground"],
                appearance.VacationForeground
            ),
            new ColorSettingItem(
                "SickLeaveBackground",
                localization["SettingsColorSickLeaveBackground"],
                appearance.SickLeaveBackground
            ),
            new ColorSettingItem(
                "SickLeaveForeground",
                localization["SettingsColorSickLeaveForeground"],
                appearance.SickLeaveForeground
            ),
            new ColorSettingItem("EmptyBackground", localization["SettingsColorEmpty"], appearance.EmptyBackground),
            new ColorSettingItem(
                "EmptyWeekendBackground",
                localization["SettingsColorEmptyWeekend"],
                appearance.EmptyWeekendBackground
            ),
            new ColorSettingItem("ConflictColor", localization["SettingsColorConflict"], appearance.ConflictColor),
        ];
        _initializingAppearance = false;

        var memoryGb = Math.Round(settingsService.TotalPhysicalMemoryBytes / 1073741824d, 1);
        HardwareSummary = string.Format(
            localization.Culture,
            localization["SettingsHardwareSummaryFormat"],
            settingsService.LogicalProcessors,
            memoryGb.ToString("0.0", localization.Culture)
        );

        ModelDetailsText = localization.Format(
            "SettingsModelDetailsFormat",
            (ModelCatalog.FileSize / 1073741824d).ToString("0.0", localization.Culture),
            ModelCatalog.Repository,
            ModelCatalog.SourceRevision,
            ModelCatalog.Sha256
        );
    }

    public event EventHandler<bool>? CloseRequested;

    public IReadOnlyList<LanguageOption> Languages { get; }

    public IReadOnlyList<int> ContextSizes { get; }

    public IReadOnlyList<int> ThreadChoices { get; }

    public IReadOnlyList<BackendOption> Backends { get; }

    public IReadOnlyList<ThemeOption> Themes { get; }

    public ObservableCollection<ColorSettingItem> ColorItems { get; }

    public string HardwareSummary { get; }

    public string ModelDetailsText { get; }

    public bool IsNotDownloading => !IsDownloading;

    public bool IsSaving => _isSaving;

    public bool HasDownloadStatus => !string.IsNullOrEmpty(DownloadStatusText);

    public bool CanRetryDownload => !IsDownloading && HasDownloadError && !string.IsNullOrEmpty(_lastDownloadFolder);

    partial void OnIsDownloadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotDownloading));
        OnPropertyChanged(nameof(CanRetryDownload));
        SaveCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        DownloadModelCommand.NotifyCanExecuteChanged();
        CancelDownloadCommand.NotifyCanExecuteChanged();
        RetryDownloadCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (_initializingAppearance || value is null)
        {
            return;
        }

        ApplyColorPalette(AppearanceSettingsPolicy.CreateDefaults(value.Value));
    }

    [RelayCommand]
    private void PickColor(ColorSettingItem? item)
    {
        if (item is null)
        {
            return;
        }

        var picked = _colorPicker.PickColor(item.Value, _localization["SettingsColorDialogTitle"]);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            item.Value = picked;
        }
    }

    [RelayCommand]
    private void ResetAppearance()
    {
        if (SelectedTheme is null)
        {
            return;
        }

        var defaults = AppearanceSettingsPolicy.CreateDefaults(SelectedTheme.Value);
        _initializingAppearance = true;
        RowHeight = defaults.RowHeight;
        DayColumnWidth = defaults.DayColumnWidth;
        EmployeeColumnWidth = defaults.EmployeeColumnWidth;
        CellFontSize = defaults.CellFontSize;
        ShowShiftTime = defaults.ShowShiftTime;
        ShowShiftDuration = defaults.ShowShiftDuration;
        ShowPosition = defaults.ShowPosition;
        HighlightWeekends = defaults.HighlightWeekends;
        _initializingAppearance = false;
        ApplyColorPalette(defaults);
    }

    partial void OnShowShiftTimeChanged(bool value)
    {
        if (!_initializingAppearance && !value && !ShowShiftDuration)
        {
            ShowShiftDuration = true;
        }
    }

    partial void OnShowShiftDurationChanged(bool value)
    {
        if (!_initializingAppearance && !value && !ShowShiftTime)
        {
            ShowShiftTime = true;
        }
    }

    partial void OnDownloadStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDownloadStatus));
    }

    partial void OnHasDownloadErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRetryDownload));
        RetryDownloadCommand.NotifyCanExecuteChanged();
    }

    public void CancelOnClosing()
    {
        _closing = true;
        try
        {
            _downloadCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand(CanExecute = nameof(IsNotDownloading))]
    private void BrowseModel()
    {
        var selectedPath = _fileDialogs.ShowOpenModelFile();
        if (!string.IsNullOrEmpty(selectedPath))
        {
            ModelPath = selectedPath;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotDownloading))]
    private async Task DownloadModelAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        var initialDirectory = ResolveInitialDownloadDirectory();
        var folder = _fileDialogs.ShowChooseFolder(_localization["SettingsModelDownloadFolderTitle"], initialDirectory);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        _lastDownloadFolder = folder;
        await StartDownloadAsync(folder);
    }

    private async Task StartDownloadAsync(string folder)
    {
        if (IsDownloading)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        IsDownloading = true;
        HasDownloadError = false;
        DownloadPercent = 0;
        DownloadStatusText = _localization["SettingsDownloadStarting"];

        var progress = new Progress<ModelDownloadProgress>(report =>
        {
            if (_closing)
            {
                return;
            }

            var total = Math.Max(1, report.TotalBytes);
            DownloadPercent = Math.Clamp(report.Bytes * 100d / total, 0, 100);
            DownloadStatusText =
                report.Phase == ModelDownloadPhase.Downloading
                    ? _localization.Format(
                        "SettingsDownloadPhaseDownloadFormat",
                        FormatBytes(report.Bytes),
                        FormatBytes(report.TotalBytes),
                        DownloadPercent.ToString("0", _localization.Culture)
                    )
                    : _localization.Format(
                        "SettingsDownloadPhaseVerifyFormat",
                        DownloadPercent.ToString("0", _localization.Culture)
                    );
        });

        try
        {
            var path = await Task.Run(
                () => _modelDownloadService.DownloadAsync(folder, progress, cts.Token),
                cts.Token
            );
            if (_closing)
            {
                return;
            }

            HasDownloadError = false;
            DownloadPercent = 100;
            ModelPath = path;
            DownloadStatusText = _localization.Format("SettingsDownloadCompletedFormat", path);
        }
        catch (OperationCanceledException)
        {
            if (!_closing)
            {
                HasDownloadError = false;
                DownloadStatusText = _localization["SettingsDownloadCancelled"];
            }
        }
        catch (ModelDownloadException ex)
        {
            if (!_closing)
            {
                HasDownloadError = true;
                DownloadStatusText = DescribeDownloadError(ex);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_closing)
            {
                HasDownloadError = true;
                DownloadStatusText = _localization.Format("SettingsModelDownloadErrorIoFormat", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
            {
                _downloadCts = null;
            }

            cts.Dispose();
            if (!_closing)
            {
                IsDownloading = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    private bool CanCancelDownload() => IsDownloading;

    [RelayCommand(CanExecute = nameof(CanRetryDownload))]
    private Task RetryDownloadAsync()
    {
        var folder = _lastDownloadFolder;
        return !string.IsNullOrEmpty(folder) && !IsDownloading ? StartDownloadAsync(folder) : Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanSaveOrCancel))]
    private async Task SaveAsync()
    {
        if (_isSaving)
        {
            return;
        }

        _isSaving = true;
        SaveCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        var appearance = new AppearanceSettings
        {
            Theme = SelectedTheme.Value,
            WorkBackground = ColorValue("WorkBackground"),
            WorkForeground = ColorValue("WorkForeground"),
            DayOffBackground = ColorValue("DayOffBackground"),
            DayOffForeground = ColorValue("DayOffForeground"),
            VacationBackground = ColorValue("VacationBackground"),
            VacationForeground = ColorValue("VacationForeground"),
            SickLeaveBackground = ColorValue("SickLeaveBackground"),
            SickLeaveForeground = ColorValue("SickLeaveForeground"),
            EmptyBackground = ColorValue("EmptyBackground"),
            EmptyWeekendBackground = ColorValue("EmptyWeekendBackground"),
            ConflictColor = ColorValue("ConflictColor"),
            RowHeight = RowHeight,
            DayColumnWidth = DayColumnWidth,
            EmployeeColumnWidth = EmployeeColumnWidth,
            CellFontSize = CellFontSize,
            ShowShiftTime = ShowShiftTime,
            ShowShiftDuration = ShowShiftDuration,
            ShowPosition = ShowPosition,
            HighlightWeekends = HighlightWeekends,
        };
        var settings = new AppSettings
        {
            Language = SelectedLanguage.Code,
            ModelPath = string.IsNullOrWhiteSpace(ModelPath) ? null : ModelPath.Trim(),
            ContextSize = SelectedContextSize,
            Threads = SelectedThreads,
            Backend = SelectedBackend.Value,
            Appearance = appearance,
            Export = _settingsService.Current.Export,
        };

        try
        {
            await _settingsService.SaveAsync(settings);
            _localization.SetLanguage(settings.Language);
            _themeService.Apply(_settingsService.Current.Appearance);
            _isSaving = false;
            SaveCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
            CloseRequested?.Invoke(this, true);
        }
        catch (SettingsValidationException ex)
        {
            _dialogs.ShowError(UiErrorMapper.Describe(ex, _localization));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _dialogs.ShowError(_localization.Format("ErrorSettingsSave", ex.Message));
        }
        finally
        {
            _isSaving = false;
            SaveCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveOrCancel))]
    private void Cancel()
    {
        CloseRequested?.Invoke(this, false);
    }

    private bool CanSaveOrCancel() => !IsDownloading && !_isSaving;

    private string ResolveInitialDownloadDirectory()
    {
        var currentDirectory = string.IsNullOrWhiteSpace(ModelPath) ? null : Path.GetDirectoryName(ModelPath.Trim());
        if (!string.IsNullOrEmpty(currentDirectory) && Directory.Exists(currentDirectory))
        {
            return currentDirectory;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Directory.Exists(localAppData) ? localAppData : string.Empty;
    }

    private string DescribeDownloadError(ModelDownloadException exception)
    {
        return exception.Code switch
        {
            ModelDownloadErrorCode.InsufficientSpace => _localization["SettingsModelDownloadErrorInsufficientSpace"],
            ModelDownloadErrorCode.HttpError => _localization.Format(
                "SettingsModelDownloadErrorHttpFormat",
                exception.Detail ?? string.Empty
            ),
            ModelDownloadErrorCode.ChecksumMismatch => _localization.Format(
                "SettingsModelDownloadErrorChecksumFormat",
                exception.Detail ?? string.Empty
            ),
            ModelDownloadErrorCode.ExistingFileMismatch => _localization["SettingsModelDownloadErrorExistingMismatch"],
            _ => _localization.Format("SettingsModelDownloadErrorIoFormat", exception.Detail ?? exception.Message),
        };
    }

    private string ColorValue(string key) => ColorItems.FirstOrDefault(item => item.Key == key)?.Value ?? string.Empty;

    private void ApplyColorPalette(AppearanceSettings palette)
    {
        foreach (var item in ColorItems)
        {
            item.Value = item.Key switch
            {
                "WorkBackground" => palette.WorkBackground,
                "WorkForeground" => palette.WorkForeground,
                "DayOffBackground" => palette.DayOffBackground,
                "DayOffForeground" => palette.DayOffForeground,
                "VacationBackground" => palette.VacationBackground,
                "VacationForeground" => palette.VacationForeground,
                "SickLeaveBackground" => palette.SickLeaveBackground,
                "SickLeaveForeground" => palette.SickLeaveForeground,
                "EmptyBackground" => palette.EmptyBackground,
                "EmptyWeekendBackground" => palette.EmptyWeekendBackground,
                "ConflictColor" => palette.ConflictColor,
                _ => item.Value,
            };
        }
    }

    private string FormatBytes(long bytes)
    {
        var gb = bytes / 1073741824d;
        return gb >= 0.1
            ? string.Format(_localization.Culture, "{0:0.00} {1}", gb, _localization["SettingsUnitGb"])
            : string.Format(_localization.Culture, "{0:0} {1}", bytes / 1048576d, _localization["SettingsUnitMb"]);
    }
}
