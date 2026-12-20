using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Collectives;

namespace Rosterithm.Desktop.ViewModels;

public sealed class RecentDocumentItemViewModel
{
    public RecentDocumentItemViewModel(RecentDocumentInfo document, bool isAvailable, LocalizationService localization)
    {
        FilePath = document.FilePath;
        DisplayName = document.DisplayName;
        IsAvailable = isAvailable;
        LastOpenedText = localization.Format(
            "RecentDocumentLastOpenedFormat",
            document.LastOpenedAtUtc.ToLocalTime().ToString("g", localization.Culture)
        );
    }

    public string FilePath { get; }

    public string DisplayName { get; }

    public string LastOpenedText { get; }

    public bool IsAvailable { get; }

    public bool IsMissing => !IsAvailable;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DocumentWorkspace _workspace;
    private readonly IFileDialogService _fileDialogs;
    private readonly IUserDialogService _dialogs;
    private readonly ISettingsDialogService _settingsDialog;
    private readonly RecentDocumentsService _recentDocumentsService;
    private readonly LocalizationService _localization;

    private DocumentSnapshot? _snapshot;
    private IReadOnlyList<RecentDocumentInfo> _recentDocumentInfos = [];
    private bool _isBusy;
    private string? _statusKey;
    private object?[] _statusArgs = [];
    private string? _loadingTitleKey;
    private string? _loadingDocumentPath;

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
        RecentDocumentsService recentDocumentsService,
        LocalizationService localization,
        AppThemeService themeService
    )
    {
        _workspace = workspace;
        _fileDialogs = fileDialogs;
        _dialogs = dialogs;
        _settingsDialog = settingsDialog;
        _recentDocumentsService = recentDocumentsService;
        _localization = localization;
        _localization.PropertyChanged += OnLocalizationPropertyChanged;
        RefreshRecentDocuments(_recentDocumentsService.Documents);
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
        Schedule.PropertyChanged += OnSchedulePropertyChanged;
    }

    public SchedulePanelViewModel Schedule { get; }

    public ObservableCollection<RecentDocumentItemViewModel> RecentDocuments { get; } = [];

    public bool HasRecentDocuments => RecentDocuments.Count > 0;

    public bool HasNoRecentDocuments => RecentDocuments.Count == 0;

    public bool HasDocument => _snapshot is not null;

    public bool HasNoDocument => _snapshot is null;

    public bool IsLoadingDocument => _loadingTitleKey is not null;

    public string LoadingDocumentTitle => _loadingTitleKey is null ? string.Empty : _localization[_loadingTitleKey];

    public string LoadingDocumentSubtitle =>
        IsLoadingDocument ? _localization["LoadingDocumentSubtitle"] : string.Empty;

    public string LoadingDocumentName =>
        string.IsNullOrWhiteSpace(_loadingDocumentPath) ? string.Empty : Path.GetFileName(_loadingDocumentPath);

    public string LoadingDocumentPath => _loadingDocumentPath ?? string.Empty;

    public bool HasLoadingDocumentName => !string.IsNullOrWhiteSpace(_loadingDocumentPath);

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

        if (Schedule.IsBusy)
        {
            Schedule.CancelCurrentOperation();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Schedule.IsBusy && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            if (Schedule.IsBusy)
            {
                return false;
            }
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
        Schedule.PropertyChanged -= OnSchedulePropertyChanged;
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

        DocumentSnapshot? snapshot = null;
        var loadingStartedAt = Environment.TickCount64;
        BeginDocumentLoading("LoadingCreateDocumentTitle", path);
        try
        {
            snapshot = await _workspace.CreateAsync(path, DeriveCollectiveName(path));
            ApplySnapshot(snapshot);
            await Schedule.LoadForDocumentAsync();
            SetStatus("StatusDocumentCreated", snapshot.FileName);
        }
        finally
        {
            await FinishDocumentLoadingAsync(loadingStartedAt);
        }

        if (snapshot is not null)
        {
            await RecordRecentDocumentAsync(snapshot.FilePath, snapshot.Collective.Name);
        }
    }

    private async Task OpenCoreAsync()
    {
        var path = _fileDialogs.ShowOpenDocument();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await OpenFromPathAsync(path);
    }

    [RelayCommand(CanExecute = nameof(CanOpenRecent))]
    private Task OpenRecentAsync(RecentDocumentItemViewModel? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        return RunOperationAsync(async () =>
        {
            if (!File.Exists(item.FilePath))
            {
                RefreshRecentDocuments(_recentDocumentInfos);
                throw new DocumentOperationException(DocumentErrorCode.NotFound, item.FilePath);
            }

            await OpenFromPathAsync(item.FilePath);
        });
    }

    public void RefreshRecentDocumentsAvailability()
    {
        if (HasDocument || _recentDocumentInfos.Count == 0)
        {
            return;
        }

        for (var index = 0; index < _recentDocumentInfos.Count; index++)
        {
            var available = File.Exists(_recentDocumentInfos[index].FilePath);
            if (index >= RecentDocuments.Count || RecentDocuments[index].IsAvailable != available)
            {
                RefreshRecentDocuments(_recentDocumentInfos);
                return;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveRecent))]
    private Task RemoveRecentAsync(RecentDocumentItemViewModel? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        return RunOperationAsync(async () =>
        {
            var updated = await _recentDocumentsService.RemoveAsync(item.FilePath);
            RefreshRecentDocuments(updated);
            SetStatus("StatusRecentDocumentRemovedFormat", item.DisplayName);
        });
    }

    private async Task OpenFromPathAsync(string path)
    {
        if (!await ResolveUnsavedChangesAsync())
        {
            return;
        }

        DocumentSnapshot? snapshot = null;
        var loadingStartedAt = Environment.TickCount64;
        BeginDocumentLoading("LoadingOpenDocumentTitle", path);
        try
        {
            snapshot = await _workspace.OpenAsync(path);
            ApplySnapshot(snapshot);
            await Schedule.LoadForDocumentAsync();
            SetStatus("StatusDocumentOpened", snapshot.FileName);
        }
        finally
        {
            await FinishDocumentLoadingAsync(loadingStartedAt);
        }

        if (snapshot is not null)
        {
            await RecordRecentDocumentAsync(snapshot.FilePath, snapshot.Collective.Name);
        }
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
            await RecordRecentDocumentAsync(snapshot.FilePath, snapshot.Collective.Name);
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
        await RecordRecentDocumentAsync(snapshot.FilePath, snapshot.Collective.Name);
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
        OnPropertyChanged(nameof(LoadingDocumentTitle));
        OnPropertyChanged(nameof(LoadingDocumentSubtitle));
        RefreshRecentDocuments(_recentDocumentInfos);
    }

    private void BeginDocumentLoading(string titleKey, string? filePath)
    {
        _loadingTitleKey = titleKey;
        _loadingDocumentPath = filePath;
        RaiseDocumentLoadingChanged();
    }

    private async Task FinishDocumentLoadingAsync(long startedAtTickCount)
    {
        const long minimumVisibleMilliseconds = 300;
        var elapsed = Environment.TickCount64 - startedAtTickCount;
        if (elapsed < minimumVisibleMilliseconds)
        {
            await Task.Delay((int)(minimumVisibleMilliseconds - elapsed));
        }

        EndDocumentLoading();
    }

    private void EndDocumentLoading()
    {
        _loadingTitleKey = null;
        _loadingDocumentPath = null;
        RaiseDocumentLoadingChanged();
    }

    private void RaiseDocumentLoadingChanged()
    {
        OnPropertyChanged(nameof(IsLoadingDocument));
        OnPropertyChanged(nameof(LoadingDocumentTitle));
        OnPropertyChanged(nameof(LoadingDocumentSubtitle));
        OnPropertyChanged(nameof(LoadingDocumentName));
        OnPropertyChanged(nameof(LoadingDocumentPath));
        OnPropertyChanged(nameof(HasLoadingDocumentName));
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
        OpenRecentCommand.NotifyCanExecuteChanged();
        RemoveRecentCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
    }

    private bool CanCreate() => !_isBusy && !Schedule.IsBusy;

    private bool CanOpen() => !_isBusy && !Schedule.IsBusy;

    private bool CanOpenRecent(RecentDocumentItemViewModel? item) =>
        !_isBusy && !Schedule.IsBusy && item is { IsAvailable: true };

    private bool CanRemoveRecent(RecentDocumentItemViewModel? item) => !_isBusy && !Schedule.IsBusy && item is not null;

    private async Task RecordRecentDocumentAsync(string filePath, string displayName)
    {
        try
        {
            var updated = await _recentDocumentsService.RecordAsync(filePath, displayName, DateTimeOffset.UtcNow);
            RefreshRecentDocuments(updated);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private void RefreshRecentDocuments(IReadOnlyList<RecentDocumentInfo> documents)
    {
        _recentDocumentInfos = documents;
        RecentDocuments.Clear();
        foreach (var document in documents)
        {
            RecentDocuments.Add(
                new RecentDocumentItemViewModel(document, File.Exists(document.FilePath), _localization)
            );
        }

        OnPropertyChanged(nameof(HasRecentDocuments));
        OnPropertyChanged(nameof(HasNoRecentDocuments));
        RemoveRecentCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave() => !_isBusy && !Schedule.IsBusy && HasDocument && HasUnsavedChanges;

    private bool CanSaveAs() => !_isBusy && !Schedule.IsBusy && HasDocument;

    private bool CanOpenSettings() => !_isBusy && !Schedule.IsBusy;

    private void OnSchedulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SchedulePanelViewModel.IsBusy) or nameof(SchedulePanelViewModel.IsCalculating))
        {
            NotifyCommands();
        }
    }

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
