using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Collectives;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DocumentWorkspace _workspace;
    private readonly IFileDialogService _fileDialogs;
    private readonly IUserDialogService _dialogs;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly LocalizationService _localization;

    private DocumentSnapshot? _snapshot;
    private bool _isBusy;
    private string? _statusKey;
    private object?[] _statusArgs = [];

    [ObservableProperty]
    private string _collectiveName = string.Empty;

    public MainViewModel(
        DocumentWorkspace workspace,
        IFileDialogService fileDialogs,
        IUserDialogService dialogs,
        ISettingsDialogService settingsDialog,
        IScheduleDialogService scheduleDialogs,
        IEmployeeDialogService employeeDialogs,
        ScheduleCalculationService calculationService,
        LocalizationService localization,
        AppThemeService themeService
    )
    {
        _workspace = workspace;
        _fileDialogs = fileDialogs;
        _dialogs = dialogs;
        _settingsDialog = settingsDialog;
        _localization = localization;
        _localization.PropertyChanged += OnLocalizationPropertyChanged;
        Schedule = new SchedulePanelViewModel(
            workspace,
            calculationService,
            scheduleDialogs,
            employeeDialogs,
            dialogs,
            localization,
            themeService,
            OnScheduleWorkspaceChanged,
            SetStatus
        );
    }

    public SchedulePanelViewModel Schedule { get; }

    public bool HasDocument => _snapshot is not null;

    public bool HasNoDocument => _snapshot is null;

    public bool HasPendingRename =>
        _snapshot is not null
        && !string.Equals((CollectiveName ?? string.Empty).Trim(), _snapshot.Collective.Name, StringComparison.Ordinal);

    public bool HasUnsavedChanges => _snapshot is not null && (_snapshot.IsDirty || HasPendingRename);

    public bool IsDirty => HasDocument && HasUnsavedChanges;

    public bool IsClean => HasDocument && !HasUnsavedChanges;

    public string WindowTitle
    {
        get
        {
            if (_snapshot is null)
            {
                return _localization["AppTitle"];
            }

            var displayName = string.IsNullOrWhiteSpace(CollectiveName)
                ? _snapshot.Collective.Name
                : CollectiveName.Trim();
            return _localization.Format(
                HasUnsavedChanges ? "WindowTitleDirtyFormat" : "WindowTitleFormat",
                displayName
            );
        }
    }

    public string SavedStateText =>
        _snapshot is null
            ? string.Empty
            : _localization[HasUnsavedChanges ? "DocumentUnsavedState" : "DocumentSavedState"];

    public string FilePath => _snapshot?.FilePath ?? string.Empty;

    public string SchemaVersionText =>
        _snapshot is null ? string.Empty : _localization.Format("SchemaVersionFormat", _snapshot.SchemaVersion);

    public string CreatedText =>
        _snapshot is null
            ? string.Empty
            : _snapshot.Collective.CreatedAtUtc.ToLocalTime().ToString("g", _localization.Culture);

    public string UpdatedText =>
        _snapshot is null
            ? string.Empty
            : _snapshot.Collective.UpdatedAtUtc.ToLocalTime().ToString("g", _localization.Culture);

    public string StatusMessage =>
        _statusKey is null ? _localization["StatusReady"] : _localization.Format(_statusKey, _statusArgs);

    partial void OnCollectiveNameChanged(string value)
    {
        RefreshDocumentDependentState();
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private Task CreateAsync()
    {
        return RunOperationAsync(CreateCoreAsync);
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync()
    {
        return RunOperationAsync(OpenCoreAsync);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync()
    {
        return RunOperationAsync(async () =>
        {
            await SaveCurrentAsync();
        });
    }

    [RelayCommand(CanExecute = nameof(CanSaveAs))]
    private Task SaveAsAsync()
    {
        return RunOperationAsync(SaveAsCoreAsync);
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private void OpenSettings()
    {
        if (_isBusy)
        {
            return;
        }

        if (_settingsDialog.ShowSettings())
        {
            SetStatus("StatusSettingsSaved");
        }

        RefreshLocalizedState();
        RefreshDocumentDependentState();
    }

    public async Task<bool> PrepareForShutdownAsync()
    {
        if (_isBusy)
        {
            return false;
        }

        if (!await ResolveUnsavedChangesAsync())
        {
            return false;
        }

        if (_workspace.HasDocument)
        {
            try
            {
                await _workspace.CloseAsync(discardChanges: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _dialogs.ShowError(_localization.Format("ErrorCloseFailed", UiErrorMapper.Describe(ex, _localization)));
                return false;
            }
        }

        _snapshot = null;
        CollectiveName = string.Empty;
        Schedule.Clear();
        RefreshDocumentDependentState();
        return true;
    }

    public void Dispose()
    {
        _localization.PropertyChanged -= OnLocalizationPropertyChanged;
        Schedule.Dispose();
    }

    private async Task CreateCoreAsync()
    {
        var path = _fileDialogs.ShowSaveDocument(_localization["DefaultCollectiveName"], saveAs: false);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!await ResolveUnsavedChangesAsync())
        {
            return;
        }

        var snapshot = await _workspace.CreateAsync(path, DeriveCollectiveName(path));
        ApplySnapshot(snapshot);
        await Schedule.LoadForDocumentAsync();
        SetStatus("StatusDocumentCreated", snapshot.FileName);
    }

    private async Task OpenCoreAsync()
    {
        var path = _fileDialogs.ShowOpenDocument();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!await ResolveUnsavedChangesAsync())
        {
            return;
        }

        var snapshot = await _workspace.OpenAsync(path);
        ApplySnapshot(snapshot);
        await Schedule.LoadForDocumentAsync();
        SetStatus("StatusDocumentOpened", snapshot.FileName);
    }

    private async Task<bool> SaveCurrentAsync()
    {
        if (_snapshot is null)
        {
            return false;
        }

        if (!CollectiveNamePolicy.TryNormalize(CollectiveName, out var normalizedName))
        {
            ShowError(new DocumentOperationException(DocumentErrorCode.InvalidCollectiveName));
            return false;
        }

        try
        {
            var snapshot = _snapshot;
            if (!string.Equals(normalizedName, snapshot.Collective.Name, StringComparison.Ordinal))
            {
                snapshot = await _workspace.RenameCollectiveAsync(normalizedName);
                ApplySnapshot(snapshot);
            }

            snapshot = await _workspace.SaveAsync();
            ApplySnapshot(snapshot);
            SetStatus("StatusDocumentSaved", snapshot.FileName);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(ex);
            return false;
        }
    }

    private async Task SaveAsCoreAsync()
    {
        if (_snapshot is null)
        {
            return;
        }

        var suggestedFileName = _snapshot.FileName;
        var path = _fileDialogs.ShowSaveDocument(suggestedFileName, saveAs: true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!CollectiveNamePolicy.TryNormalize(CollectiveName, out var normalizedName))
        {
            ShowError(new DocumentOperationException(DocumentErrorCode.InvalidCollectiveName));
            return;
        }

        var snapshot = _snapshot;
        if (!string.Equals(normalizedName, snapshot.Collective.Name, StringComparison.Ordinal))
        {
            snapshot = await _workspace.RenameCollectiveAsync(normalizedName);
            ApplySnapshot(snapshot);
        }

        snapshot = await _workspace.SaveAsAsync(path);
        ApplySnapshot(snapshot);
        SetStatus("StatusDocumentSavedAs", snapshot.FileName);
    }

    private async Task<bool> ResolveUnsavedChangesAsync()
    {
        if (!HasUnsavedChanges)
        {
            return true;
        }

        var choice = _dialogs.ConfirmUnsavedChanges(GetDocumentDisplayName());
        switch (choice)
        {
            case UnsavedChangesChoice.Cancel:
                return false;
            case UnsavedChangesChoice.Save:
                return await SaveCurrentAsync();
            case UnsavedChangesChoice.Discard:
                try
                {
                    await _workspace.CloseAsync(discardChanges: true);
                    _snapshot = null;
                    CollectiveName = string.Empty;
                    Schedule.Clear();
                    RefreshDocumentDependentState();
                    SetStatus("StatusDiscarded");
                    return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ShowError(ex);
                    return false;
                }
            default:
                return false;
        }
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        NotifyCommands();
        try
        {
            await operation();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(ex);
        }
        finally
        {
            _isBusy = false;
            NotifyCommands();
        }
    }

    private void ApplySnapshot(DocumentSnapshot snapshot)
    {
        _snapshot = snapshot;
        CollectiveName = snapshot.Collective.Name;
        RefreshDocumentDependentState();
    }

    private void RefreshDocumentDependentState()
    {
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(HasNoDocument));
        OnPropertyChanged(nameof(HasPendingRename));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsClean));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(SavedStateText));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(SchemaVersionText));
        OnPropertyChanged(nameof(CreatedText));
        OnPropertyChanged(nameof(UpdatedText));
        NotifyCommands();
    }

    private void OnLocalizationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "Item[]" or nameof(LocalizationService.Culture) or "" or null)
        {
            RefreshLocalizedState();
        }
    }

    private void RefreshLocalizedState()
    {
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(SavedStateText));
        OnPropertyChanged(nameof(SchemaVersionText));
        OnPropertyChanged(nameof(CreatedText));
        OnPropertyChanged(nameof(UpdatedText));
        OnPropertyChanged(nameof(StatusMessage));
    }

    private void OnScheduleWorkspaceChanged()
    {
        _snapshot = _workspace.Current;
        RefreshDocumentDependentState();
    }

    private void SetStatus(string key, params object?[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        OnPropertyChanged(nameof(StatusMessage));
    }

    private void NotifyCommands()
    {
        CreateCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
    }

    private bool CanCreate() => !_isBusy;

    private bool CanOpen() => !_isBusy;

    private bool CanSave() => !_isBusy && HasDocument && HasUnsavedChanges;

    private bool CanSaveAs() => !_isBusy && HasDocument;

    private bool CanOpenSettings() => !_isBusy;

    private string GetDocumentDisplayName()
    {
        if (_snapshot is null)
        {
            return string.Empty;
        }

        return string.IsNullOrWhiteSpace(CollectiveName) ? _snapshot.Collective.Name : CollectiveName.Trim();
    }

    private string DeriveCollectiveName(string path)
    {
        var candidate = Path.GetFileNameWithoutExtension(path);
        if (CollectiveNamePolicy.TryNormalize(candidate, out var normalized))
        {
            return normalized;
        }

        return _localization["DefaultCollectiveName"];
    }

    private void ShowError(Exception exception)
    {
        _dialogs.ShowError(UiErrorMapper.Describe(exception, _localization));
    }
}
