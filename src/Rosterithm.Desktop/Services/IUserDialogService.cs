namespace Rosterithm.Desktop.Services;

public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel,
}

public interface IUserDialogService
{
    UnsavedChangesChoice ConfirmUnsavedChanges(string documentDisplayName);

    bool Confirm(string title, string message, string confirmLabel, string cancelLabel);

    void ShowInformation(string title, string message);

    void ShowError(string message);
}
