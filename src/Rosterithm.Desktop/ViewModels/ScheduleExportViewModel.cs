using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Export;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Export;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public sealed record ExportPaperSizeOption(ExportPaperSize Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class ScheduleExportViewModel : ObservableObject
{
    private readonly ScheduleExportDialogContext _context;
    private readonly AppSettingsService _settingsService;
    private readonly IScheduleDialogService _scheduleDialogs;
    private readonly IFileDialogService _fileDialogs;
    private readonly LocalizationService _localization;

    private ExportPalette _palette;
    private bool _isExporting;

    [ObservableProperty]
    private ExportFormat _selectedFormat;

    [ObservableProperty]
    private ExportPaperSizeOption _selectedPaperSize = null!;

    [ObservableProperty]
    private LanguageOption _selectedLanguage = null!;

    [ObservableProperty]
    private bool _includeLegend;

    [ObservableProperty]
    private bool _includeTotals;

    [ObservableProperty]
    private bool _includeConflicts;

    [ObservableProperty]
    private bool _showShiftTime;

    [ObservableProperty]
    private bool _showShiftDuration;

    [ObservableProperty]
    private bool _hasImageReadabilityWarning;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private DescriptionStatusKind _statusKind = DescriptionStatusKind.Info;

    [ObservableProperty]
    private string _exportedFilePath = string.Empty;

    public ScheduleExportViewModel(
        ScheduleExportDialogContext context,
        AppSettingsService settingsService,
        IScheduleDialogService scheduleDialogs,
        IFileDialogService fileDialogs,
        LocalizationService localization
    )
    {
        _context = context;
        _settingsService = settingsService;
        _scheduleDialogs = scheduleDialogs;
        _fileDialogs = fileDialogs;
        _localization = localization;

        var settings = ExportSettingsPolicy.Normalize(settingsService.Current.Export);
        _palette = ExportPalettePolicy.Normalize(settings.Palette);
        _selectedFormat = settings.Format;
        _includeLegend = settings.IncludeLegend;
        _includeTotals = settings.IncludeTotals;
        _includeConflicts = settings.IncludeConflicts;
        _showShiftTime = settings.ShowShiftTime;
        _showShiftDuration = settings.ShowShiftDuration;

        PaperSizes =
        [
            new ExportPaperSizeOption(ExportPaperSize.A4, "A4"),
            new ExportPaperSizeOption(ExportPaperSize.A3, "A3"),
        ];
        _selectedPaperSize = PaperSizes.FirstOrDefault(option => option.Value == settings.PaperSize) ?? PaperSizes[0];

        Languages =
        [
            new LanguageOption("ru", localization["LanguageRussian"]),
            new LanguageOption("uk", localization["LanguageUkrainian"]),
            new LanguageOption("en", localization["LanguageEnglish"]),
        ];
        var uiLanguage = LocalizationService.NormalizeLanguageCode(localization.Culture.TwoLetterISOLanguageName);
        _selectedLanguage = Languages.FirstOrDefault(option => option.Code == uiLanguage) ?? Languages[0];

        var text = CreateUiText();
        TargetText = _localization.Format(
            "ExportTargetFormat",
            text.FormatPeriodTitle(context.View.Year, context.View.Month),
            context.View.VersionNumber,
            text.VersionStatusText(context.View)
        );
        UpdateImageReadabilityWarning();
    }

    public event EventHandler? CloseRequested;

    public string TargetText { get; }

    public IReadOnlyList<LanguageOption> Languages { get; }

    public IReadOnlyList<ExportPaperSizeOption> PaperSizes { get; }

    public bool IsExcelSelected
    {
        get => SelectedFormat == ExportFormat.Xlsx;
        set
        {
            if (value)
            {
                SelectedFormat = ExportFormat.Xlsx;
            }
        }
    }

    public bool IsImageSelected
    {
        get => SelectedFormat == ExportFormat.Png;
        set
        {
            if (value)
            {
                SelectedFormat = ExportFormat.Png;
            }
        }
    }

    public bool IsNotExporting => !_isExporting;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool HasExportedFile => !string.IsNullOrEmpty(ExportedFilePath) && File.Exists(ExportedFilePath);

    public string StatusGlyph =>
        StatusKind switch
        {
            DescriptionStatusKind.Success => "✓",
            DescriptionStatusKind.Warning => "!",
            DescriptionStatusKind.Error => "×",
            _ => "i",
        };

    public Brush WorkBackgroundSwatch => PreviewBrush(_palette.WorkBackground);

    public Brush DayOffBackgroundSwatch => PreviewBrush(_palette.DayOffBackground);

    public Brush VacationBackgroundSwatch => PreviewBrush(_palette.VacationBackground);

    public Brush SickLeaveBackgroundSwatch => PreviewBrush(_palette.SickLeaveBackground);

    public Brush EmptyBackgroundSwatch => PreviewBrush(_palette.EmptyBackground);

    public Brush EmptyWeekendBackgroundSwatch => PreviewBrush(_palette.EmptyWeekendBackground);

    public Brush ConflictSwatch => PreviewBrush(_palette.ConflictColor);

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (_isExporting == value)
            {
                return;
            }

            _isExporting = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsNotExporting));
            ExportCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
            CustomizeColorsCommand.NotifyCanExecuteChanged();
            ResetColorsCommand.NotifyCanExecuteChanged();
            OpenFileCommand.NotifyCanExecuteChanged();
            ShowInFolderCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnSelectedFormatChanged(ExportFormat value)
    {
        OnPropertyChanged(nameof(IsExcelSelected));
        OnPropertyChanged(nameof(IsImageSelected));
        UpdateImageReadabilityWarning();
    }

    partial void OnSelectedPaperSizeChanged(ExportPaperSizeOption value)
    {
        UpdateImageReadabilityWarning();
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        UpdateImageReadabilityWarning();
    }

    partial void OnShowShiftTimeChanged(bool value)
    {
        if (!value && !ShowShiftDuration)
        {
            ShowShiftDuration = true;
        }

        UpdateImageReadabilityWarning();
    }

    partial void OnShowShiftDurationChanged(bool value)
    {
        if (!value && !ShowShiftTime)
        {
            ShowShiftTime = true;
        }

        UpdateImageReadabilityWarning();
    }

    partial void OnStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
    }

    partial void OnStatusKindChanged(DescriptionStatusKind value)
    {
        OnPropertyChanged(nameof(StatusGlyph));
    }

    partial void OnExportedFilePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasExportedFile));
        OpenFileCommand.NotifyCanExecuteChanged();
        ShowInFolderCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCustomizeColors))]
    private void CustomizeColors()
    {
        if (IsExporting)
        {
            return;
        }

        var result = _scheduleDialogs.ShowScheduleExportColors(_palette);
        if (result is not null)
        {
            _palette = ExportPalettePolicy.Normalize(result);
            OnPaletteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCustomizeColors))]
    private void ResetColors()
    {
        if (IsExporting)
        {
            return;
        }

        _palette = ExportPalette.CreateLight();
        OnPaletteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (IsExporting)
        {
            return;
        }

        var settings = BuildSettings();
        var document = ScheduleExportDocumentFactory.Create(
            _context.View,
            _context.Appearance,
            _localization,
            SelectedLanguage.Code,
            settings.Palette,
            settings.ShowShiftTime,
            settings.ShowShiftDuration
        );

        var exportText = new ScheduleExportText(_localization, SelectedLanguage.Code);
        var suggestedFileName = exportText.Format(
            "ExportDefaultFileNameFormat",
            _context.View.Year,
            _context.View.Month,
            _context.View.VersionNumber
        );
        var filter =
            SelectedFormat == ExportFormat.Xlsx
                ? _localization["ExportXlsxFileDialogFilter"]
                : _localization["ExportPngFileDialogFilter"];
        var defaultExtension = SelectedFormat == ExportFormat.Xlsx ? ".xlsx" : ".png";
        var targetPath = _fileDialogs.ShowSaveExportFile(
            _localization["ExportFileDialogTitle"],
            filter,
            defaultExtension,
            suggestedFileName
        );
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        IsExporting = true;
        ExportedFilePath = string.Empty;
        SetStatus(_localization["ExportingStatus"], DescriptionStatusKind.Info);
        var tempPath = BuildTempPath(targetPath);
        try
        {
            if (settings.Format == ExportFormat.Xlsx)
            {
                await Task.Run(() =>
                {
                    using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    new XlsxScheduleExporter().Write(document, settings, stream);
                    stream.Flush(true);
                });
            }
            else
            {
                var renderResult = await Task.Run(() => ScheduleImageRenderer.RenderPng(document, settings.PaperSize));
                await File.WriteAllBytesAsync(tempPath, renderResult.PngBytes);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            ExportedFilePath = targetPath;

            try
            {
                await _settingsService.SaveExportSettingsAsync(settings);
                SetStatus(_localization.Format("ExportSuccessFormat", targetPath), DescriptionStatusKind.Success);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                SetStatus(
                    _localization.Format("ExportSuccessSettingsWarningFormat", targetPath),
                    DescriptionStatusKind.Warning
                );
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteTempFile(tempPath);
            SetStatus(
                _localization.Format(
                    "ExportFailedFormat",
                    ex
                        is IOException
                            or UnauthorizedAccessException
                            or NotSupportedException
                            or System.Security.SecurityException
                        ? _localization.Format("ExportFileIoErrorFormat", ex.Message)
                        : UiErrorMapper.Describe(ex, _localization)
                ),
                DescriptionStatusKind.Error
            );
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenExportedFile))]
    private void OpenFile()
    {
        var path = ExportedFilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus(_localization.Format("ExportOpenFailedFormat", ex.Message), DescriptionStatusKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenExportedFile))]
    private void ShowInFolder()
    {
        var path = ExportedFilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus(_localization.Format("ExportOpenFailedFormat", ex.Message), DescriptionStatusKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (IsExporting)
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnPaletteChanged()
    {
        OnPropertyChanged(nameof(WorkBackgroundSwatch));
        OnPropertyChanged(nameof(DayOffBackgroundSwatch));
        OnPropertyChanged(nameof(VacationBackgroundSwatch));
        OnPropertyChanged(nameof(SickLeaveBackgroundSwatch));
        OnPropertyChanged(nameof(EmptyBackgroundSwatch));
        OnPropertyChanged(nameof(EmptyWeekendBackgroundSwatch));
        OnPropertyChanged(nameof(ConflictSwatch));
    }

    private void UpdateImageReadabilityWarning()
    {
        if (SelectedFormat != ExportFormat.Png || SelectedPaperSize is null || SelectedLanguage is null)
        {
            HasImageReadabilityWarning = false;
            return;
        }

        try
        {
            var document = ScheduleExportDocumentFactory.Create(
                _context.View,
                _context.Appearance,
                _localization,
                SelectedLanguage.Code,
                _palette,
                ShowShiftTime,
                ShowShiftDuration
            );
            var layout = ScheduleImageRenderer.Estimate(document, SelectedPaperSize.Value);
            HasImageReadabilityWarning = layout.IsHardToRead;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            HasImageReadabilityWarning = false;
        }
    }

    private ExportSettings BuildSettings()
    {
        return new ExportSettings
        {
            Format = SelectedFormat,
            PaperSize = SelectedPaperSize.Value,
            IncludeLegend = IncludeLegend,
            IncludeTotals = IncludeTotals,
            IncludeConflicts = IncludeConflicts,
            ShowShiftTime = ShowShiftTime,
            ShowShiftDuration = ShowShiftDuration,
            Palette = ExportPalettePolicy.Normalize(_palette),
        };
    }

    private ScheduleExportText CreateUiText() => new(_localization, _localization.Culture.TwoLetterISOLanguageName);

    private static Brush PreviewBrush(string? hex)
    {
        return AppThemeService.TryParseColor(hex, out var color)
            ? AppThemeService.CreateBrush(color)
            : Brushes.Transparent;
    }

    private void SetStatus(string text, DescriptionStatusKind kind)
    {
        StatusKind = kind;
        StatusText = text;
    }

    private static string BuildTempPath(string targetPath)
    {
        var fullPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        var fileName = Path.GetFileNameWithoutExtension(fullPath);
        var extension = Path.GetExtension(fullPath);
        return Path.Combine(directory, "." + fileName + "." + Guid.NewGuid().ToString("N") + extension + ".tmp");
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception) { }
    }

    private bool CanExport() => !IsExporting;

    private bool CanCancel() => !IsExporting;

    private bool CanCustomizeColors() => !IsExporting;

    private bool CanOpenExportedFile() => !IsExporting && HasExportedFile;
}
