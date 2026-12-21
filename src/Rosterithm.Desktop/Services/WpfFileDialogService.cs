using System.IO;
using System.Windows;
using Microsoft.Win32;
using Rosterithm.Desktop.Localization;

namespace Rosterithm.Desktop.Services;

public sealed class WpfFileDialogService : IFileDialogService
{
    private readonly LocalizationService _localization;
    private readonly AppThemeService _themeService;
    private string? _lastDocumentDirectory;
    private string? _lastModelDirectory;
    private string? _lastExportDirectory;
    private string? _lastSettingsDirectory;

    public WpfFileDialogService(LocalizationService localization, AppThemeService themeService)
    {
        _localization = localization;
        _themeService = themeService;
    }

    public string? ShowOpenDocument()
    {
        var dialog = new OpenFileDialog
        {
            Title = _localization["OpenFileDialogTitle"],
            Filter = _localization["FileDialogFilter"],
            CheckFileExists = true,
            Multiselect = false,
        };
        ApplyInitialDirectory(dialog, _lastDocumentDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastDocumentDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowSaveDocument(string suggestedFileName, bool saveAs)
    {
        var dialog = new SaveFileDialog
        {
            Title = _localization[saveAs ? "SaveAsFileDialogTitle" : "NewFileDialogTitle"],
            Filter = _localization["FileDialogFilter"],
            AddExtension = true,
            DefaultExt = ".rosterithm",
            OverwritePrompt = true,
            CreatePrompt = false,
            ValidateNames = true,
            FileName = suggestedFileName,
        };
        ApplyInitialDirectory(dialog, _lastDocumentDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastDocumentDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowOpenModelFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = _localization["ModelFileDialogTitle"],
            Filter = _localization["ModelFileDialogFilter"],
            CheckFileExists = true,
            Multiselect = false,
        };
        ApplyInitialDirectory(dialog, _lastModelDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastModelDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowSaveExportFile(string title, string filter, string defaultExtension, string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            AddExtension = true,
            DefaultExt = defaultExtension,
            OverwritePrompt = true,
            CreatePrompt = false,
            ValidateNames = true,
            FileName = suggestedFileName,
        };
        ApplyInitialDirectory(dialog, _lastExportDirectory ?? _lastDocumentDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastExportDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowOpenSettingsFile(string title, string filter)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false,
            DefaultExt = ".json",
        };
        ApplyInitialDirectory(dialog, _lastSettingsDirectory ?? _lastExportDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastSettingsDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowSaveSettingsFile(string title, string filter, string defaultExtension, string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            AddExtension = true,
            DefaultExt = defaultExtension,
            OverwritePrompt = true,
            CreatePrompt = false,
            ValidateNames = true,
            FileName = suggestedFileName,
        };
        ApplyInitialDirectory(dialog, _lastSettingsDirectory ?? _lastExportDirectory);

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        if (accepted != true)
        {
            return null;
        }

        _lastSettingsDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    public string? ShowChooseFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        bool? accepted;
        using (WindowsThemeInterop.BeginDialogTheme(_themeService.IsDark))
        {
            accepted = dialog.ShowDialog(GetOwner());
        }

        return accepted == true ? dialog.FolderName : null;
    }

    private static void ApplyInitialDirectory(FileDialog dialog, string? directory)
    {
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }
    }

    private static Window? GetOwner()
    {
        var application = System.Windows.Application.Current;
        var active = application
            ?.Windows.OfType<Window>()
            .FirstOrDefault(window => window.IsActive && window.IsVisible);
        if (active is not null)
        {
            return active;
        }

        var mainWindow = application?.MainWindow;
        return mainWindow is { IsVisible: true } ? mainWindow : null;
    }
}
