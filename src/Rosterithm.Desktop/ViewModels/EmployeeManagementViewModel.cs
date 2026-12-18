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

    public string FormTitle =>
        _editingEmployeeId is null ? _localization["EmployeeFormNewTitle"] : _localization["EmployeeFormEditTitle"];

    public bool IsFormEnabled => !_isBusy && !IsArchivedSelected;

    public bool IsNotBusy => !_isBusy;

    public string FormHint => IsArchivedSelected ? _localization["EmployeeFormArchivedHint"] : string.Empty;

    public async Task InitializeAsync()
    {
        await RunBusyAsync(() => LoadEmployeesAsync(null));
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

    [RelayCommand(CanExecute = nameof(CanAddNew))]
    private void NewEmployee()
    {
        _suppressSelection = true;
        SelectedEmployee = null;
        _suppressSelection = false;
        _editingEmployeeId = null;
        LastName = string.Empty;
        FirstName = string.Empty;
        Position = string.Empty;
        IsArchivedSelected = false;
        StatusMessage = string.Empty;
        RaiseFormState();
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

        var editingId = _editingEmployeeId;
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
        if (_editingEmployeeId is not Guid employeeId || IsArchivedSelected)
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

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadEmployeesAsync(Guid? selectEmployeeId)
    {
        var employees = await _workspace.GetEmployeesAsync(includeArchived: true);
        _suppressSelection = true;
        try
        {
            Employees.Clear();
            foreach (var employee in employees)
            {
                Employees.Add(new EmployeeRowViewModel(employee, _localization));
            }

            var selected = selectEmployeeId is Guid id
                ? Employees.FirstOrDefault(employee => employee.EmployeeId == id)
                : null;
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
            _editingEmployeeId = null;
            LastName = string.Empty;
            FirstName = string.Empty;
            Position = string.Empty;
            IsArchivedSelected = false;
        }

        RaiseFormState();
    }

    private void LoadFormFrom(EmployeeRowViewModel row)
    {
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
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(IsFormEnabled));
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(FormHint));
        NewEmployeeCommand.NotifyCanExecuteChanged();
        SaveEmployeeCommand.NotifyCanExecuteChanged();
        ArchiveEmployeeCommand.NotifyCanExecuteChanged();
    }

    private bool CanAddNew() => !_isBusy;

    private bool CanSaveEmployee() => !_isBusy && !IsArchivedSelected;

    private bool CanArchiveEmployee() => !_isBusy && _editingEmployeeId is not null && !IsArchivedSelected;
}
