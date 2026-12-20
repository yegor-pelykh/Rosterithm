using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Documents;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Domain.Employees;

namespace Rosterithm.Desktop.ViewModels;

public sealed class EmployeeRowViewModel
{
    public EmployeeRowViewModel(Employee employee, LocalizationService localization)
    {
        EmployeeId = employee.Id;
        LastName = employee.LastName;
        FirstName = employee.FirstName;
        Position = employee.Position;
        IsArchived = employee.IsArchived;
        DisplayName = employee.DisplayName;
        StatusText = employee.IsArchived ? localization["StatusArchived"] : localization["StatusActive"];
    }

    public Guid EmployeeId { get; }

    public string LastName { get; }

    public string FirstName { get; }

    public string Position { get; }

    public bool IsArchived { get; }

    public string DisplayName { get; }

    public string StatusText { get; }
}

public sealed partial class EmployeeManagementViewModel : ObservableObject
{
    private readonly DocumentWorkspace _workspace;
    private readonly IUserDialogService _dialogs;
    private readonly LocalizationService _localization;

    private Guid? _editingEmployeeId;
    private EmployeeRowViewModel? _selectionBeforeNewMode;
    private bool _isNewMode;
    private bool _suppressSelection;
    private bool _isBusy;

    [ObservableProperty]
    private EmployeeRowViewModel? _selectedEmployee;

    [ObservableProperty]
    private string _lastName = string.Empty;

    [ObservableProperty]
    private string _firstName = string.Empty;

    [ObservableProperty]
    private string _position = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isArchivedSelected;

    public EmployeeManagementViewModel(
        DocumentWorkspace workspace,
        IUserDialogService dialogs,
        LocalizationService localization
    )
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _localization = localization;
    }

    public event EventHandler? CloseRequested;

    public ObservableCollection<EmployeeRowViewModel> Employees { get; } = [];

    public bool IsNewMode => _isNewMode;

    public bool IsExistingEmployee => !_isNewMode && _editingEmployeeId is not null;

    public bool IsActiveExistingEmployee => IsExistingEmployee && !IsArchivedSelected;

    public bool IsArchivedExistingEmployee => IsExistingEmployee && IsArchivedSelected;

    public string FormTitle =>
        _isNewMode ? _localization["EmployeeFormNewTitle"] : _localization["EmployeeFormEditTitle"];

    public string FormHint
    {
        get
        {
            if (IsArchivedSelected)
            {
                return _localization["EmployeeFormArchivedHint"];
            }

            return _isNewMode ? _localization["EmployeeFormNewHint"] : _localization["EmployeeFormEditHint"];
        }
    }

    public string PrimaryActionText =>
        _isNewMode ? _localization["ButtonCreateEmployee"] : _localization["ButtonSaveEmployeeChanges"];

    public bool IsFormEnabled => !_isBusy && !IsArchivedSelected && (_isNewMode || _editingEmployeeId is not null);

    public bool IsNotBusy => !_isBusy;

    public async Task InitializeAsync()
    {
        await RunBusyAsync(() => LoadEmployeesAsync(null));
    }

    public async Task MoveEmployeeAsync(EmployeeRowViewModel source, EmployeeRowViewModel target)
    {
        if (_isBusy || ReferenceEquals(source, target) || source.IsArchived || target.IsArchived)
        {
            return;
        }

        var oldIndex = Employees.IndexOf(source);
        var newIndex = Employees.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
        {
            return;
        }

        _isBusy = true;
        var selectedBeforeMove = SelectedEmployee;
        RaiseFormState();
        try
        {
            MoveRow(oldIndex, newIndex, selectedBeforeMove);
            var orderedIds = Employees.Select(employee => employee.EmployeeId).ToArray();
            await _workspace.ReorderEmployeesAsync(orderedIds);
            StatusMessage = _localization["EmployeeOrderSavedStatus"];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var currentIndex = Employees.IndexOf(source);
            if (currentIndex >= 0 && currentIndex != oldIndex)
            {
                MoveRow(currentIndex, oldIndex, selectedBeforeMove);
            }

            _dialogs.ShowError(UiErrorMapper.Describe(ex, _localization));
        }
        finally
        {
            _isBusy = false;
            RaiseFormState();
        }
    }

    private void MoveRow(int oldIndex, int newIndex, EmployeeRowViewModel? selectedBeforeMove)
    {
        _suppressSelection = true;
        try
        {
            Employees.Move(oldIndex, newIndex);
            SelectedEmployee = selectedBeforeMove;
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    partial void OnSelectedEmployeeChanged(EmployeeRowViewModel? value)
    {
        if (_suppressSelection || value is null)
        {
            return;
        }

        LoadFormFrom(value);
    }

    partial void OnIsArchivedSelectedChanged(bool value)
    {
        RaiseFormState();
    }

    partial void OnLastNameChanged(string value)
    {
        SaveEmployeeCommand.NotifyCanExecuteChanged();
    }

    partial void OnFirstNameChanged(string value)
    {
        SaveEmployeeCommand.NotifyCanExecuteChanged();
    }

    partial void OnPositionChanged(string value)
    {
        SaveEmployeeCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanAddNew))]
    private void NewEmployee()
    {
        _selectionBeforeNewMode = SelectedEmployee;
        _suppressSelection = true;
        try
        {
            SelectedEmployee = null;
        }
        finally
        {
            _suppressSelection = false;
        }

        _isNewMode = true;
        _editingEmployeeId = null;
        LastName = string.Empty;
        FirstName = string.Empty;
        Position = string.Empty;
        IsArchivedSelected = false;
        StatusMessage = string.Empty;
        RaiseFormState();
    }

    [RelayCommand(CanExecute = nameof(CanCancelNewEmployee))]
    private void CancelNewEmployee()
    {
        if (!_isNewMode)
        {
            return;
        }

        var target =
            _selectionBeforeNewMode is not null && Employees.Contains(_selectionBeforeNewMode)
                ? _selectionBeforeNewMode
                : Employees.FirstOrDefault(employee => !employee.IsArchived) ?? Employees.FirstOrDefault();
        _selectionBeforeNewMode = null;
        if (target is null)
        {
            return;
        }

        _suppressSelection = true;
        try
        {
            SelectedEmployee = target;
        }
        finally
        {
            _suppressSelection = false;
        }

        StatusMessage = string.Empty;
        LoadFormFrom(target);
    }

    [RelayCommand(CanExecute = nameof(CanSaveEmployee))]
    private async Task SaveEmployeeAsync()
    {
        if (
            !EmployeeFieldPolicy.TryNormalize(LastName, out var lastName)
            || !EmployeeFieldPolicy.TryNormalize(FirstName, out var firstName)
            || !EmployeeFieldPolicy.TryNormalize(Position, out var position)
        )
        {
            _dialogs.ShowError(_localization["ErrorInvalidEmployeeData"]);
            return;
        }

        var editingId = _isNewMode ? (Guid?)null : _editingEmployeeId;
        await RunBusyAsync(async () =>
        {
            var saved = editingId is Guid id
                ? await _workspace.UpdateEmployeeAsync(id, lastName, firstName, position)
                : await _workspace.AddEmployeeAsync(lastName, firstName, position);
            await LoadEmployeesAsync(saved.Id);
            StatusMessage = _localization["EmployeeSavedStatus"];
        });
    }

    [RelayCommand(CanExecute = nameof(CanArchiveEmployee))]
    private async Task ArchiveEmployeeAsync()
    {
        if (IsNewMode || _editingEmployeeId is not Guid employeeId || IsArchivedSelected)
        {
            return;
        }

        var row = Employees.FirstOrDefault(employee => employee.EmployeeId == employeeId);
        if (row is null)
        {
            return;
        }

        var confirmed = _dialogs.Confirm(
            _localization["ArchiveConfirmTitle"],
            _localization.Format("ArchiveConfirmMessageFormat", row.DisplayName),
            _localization["ButtonArchive"],
            _localization["ButtonCancel"]
        );
        if (!confirmed)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _workspace.ArchiveEmployeeAsync(employeeId);
            await LoadEmployeesAsync(employeeId);
            StatusMessage = _localization["EmployeeArchivedStatus"];
        });
    }

    [RelayCommand(CanExecute = nameof(CanRestoreEmployee))]
    private async Task RestoreEmployeeAsync()
    {
        if (IsNewMode || _editingEmployeeId is not Guid employeeId || !IsArchivedSelected)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _workspace.RestoreEmployeeAsync(employeeId);
            await LoadEmployeesAsync(employeeId);
            StatusMessage = _localization["EmployeeRestoredStatus"];
        });
    }

    [RelayCommand]
    private void Close()
    {
        if (_isBusy)
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadEmployeesAsync(Guid? selectEmployeeId)
    {
        var employees = await _workspace.GetEmployeesAsync(includeArchived: true);
        var orderedEmployees = employees.OrderBy(employee => employee.IsArchived).ToArray();
        _suppressSelection = true;
        try
        {
            Employees.Clear();
            foreach (var employee in orderedEmployees)
            {
                Employees.Add(new EmployeeRowViewModel(employee, _localization));
            }

            var selected = selectEmployeeId is Guid id
                ? Employees.FirstOrDefault(employee => employee.EmployeeId == id)
                : Employees.FirstOrDefault(employee => !employee.IsArchived) ?? Employees.FirstOrDefault();
            SelectedEmployee = selected;
        }
        finally
        {
            _suppressSelection = false;
        }

        if (SelectedEmployee is not null)
        {
            LoadFormFrom(SelectedEmployee);
        }
        else
        {
            _isNewMode = true;
            _editingEmployeeId = null;
            LastName = string.Empty;
            FirstName = string.Empty;
            Position = string.Empty;
            IsArchivedSelected = false;
            RaiseFormState();
        }
    }

    private void LoadFormFrom(EmployeeRowViewModel row)
    {
        _isNewMode = false;
        _selectionBeforeNewMode = null;
        _editingEmployeeId = row.EmployeeId;
        LastName = row.LastName;
        FirstName = row.FirstName;
        Position = row.Position;
        IsArchivedSelected = row.IsArchived;
        StatusMessage = string.Empty;
        RaiseFormState();
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        RaiseFormState();
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _dialogs.ShowError(UiErrorMapper.Describe(ex, _localization));
        }
        finally
        {
            _isBusy = false;
            RaiseFormState();
        }
    }

    private void RaiseFormState()
    {
        OnPropertyChanged(nameof(IsNewMode));
        OnPropertyChanged(nameof(IsExistingEmployee));
        OnPropertyChanged(nameof(IsActiveExistingEmployee));
        OnPropertyChanged(nameof(IsArchivedExistingEmployee));
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(FormHint));
        OnPropertyChanged(nameof(PrimaryActionText));
        OnPropertyChanged(nameof(IsFormEnabled));
        OnPropertyChanged(nameof(IsNotBusy));
        NewEmployeeCommand.NotifyCanExecuteChanged();
        CancelNewEmployeeCommand.NotifyCanExecuteChanged();
        SaveEmployeeCommand.NotifyCanExecuteChanged();
        ArchiveEmployeeCommand.NotifyCanExecuteChanged();
        RestoreEmployeeCommand.NotifyCanExecuteChanged();
    }

    private bool HasNewEmployeeInput()
    {
        return !string.IsNullOrWhiteSpace(LastName)
            || !string.IsNullOrWhiteSpace(FirstName)
            || !string.IsNullOrWhiteSpace(Position);
    }

    private bool HasEmployeeChanges()
    {
        var row = SelectedEmployee;
        return row is not null
            && (
                !string.Equals(LastName, row.LastName, StringComparison.Ordinal)
                || !string.Equals(FirstName, row.FirstName, StringComparison.Ordinal)
                || !string.Equals(Position, row.Position, StringComparison.Ordinal)
            );
    }

    private bool CanAddNew() => !_isBusy && !_isNewMode;

    private bool CanCancelNewEmployee() => !_isBusy && _isNewMode && Employees.Count > 0;

    private bool CanSaveEmployee()
    {
        if (_isBusy || IsArchivedSelected)
        {
            return false;
        }

        return _isNewMode ? HasNewEmployeeInput() : HasEmployeeChanges();
    }

    private bool CanArchiveEmployee() => !_isBusy && IsActiveExistingEmployee;

    private bool CanRestoreEmployee() => !_isBusy && IsArchivedExistingEmployee;
}
