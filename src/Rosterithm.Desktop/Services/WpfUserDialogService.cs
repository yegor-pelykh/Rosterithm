using System.Windows;
using Rosterithm.Application.Scheduling;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop.Services;

public sealed class WpfUserDialogService : IUserDialogService
{
    private readonly LocalizationService _localization;

    public WpfUserDialogService(LocalizationService localization)
    {
        _localization = localization;
    }

    public UnsavedChangesChoice ConfirmUnsavedChanges(string documentDisplayName)
    {
        var dialog = new MessageDialog(
            _localization["DialogUnsavedChangesTitle"],
            _localization.Format("UnsavedChangesMessageFormat", documentDisplayName),
            new[]
            {
                new MessageDialogButton(_localization["ButtonCancel"], "cancel", false, IsCancel: true),
                new MessageDialogButton(_localization["ButtonDontSave"], "discard", false),
                new MessageDialogButton(_localization["ButtonSave"], "save", true, IsDefault: true),
            }
        );

        ShowDialog(dialog);
        return dialog.Result switch
        {
            "save" => UnsavedChangesChoice.Save,
            "discard" => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel,
        };
    }

    public bool Confirm(string title, string message, string confirmLabel, string cancelLabel)
    {
        var dialog = new MessageDialog(
            title,
            message,
            new[]
            {
                new MessageDialogButton(cancelLabel, "cancel", false, IsCancel: true),
                new MessageDialogButton(confirmLabel, "confirm", true, IsDefault: true),
            }
        );
        ShowDialog(dialog);
        return dialog.Result == "confirm";
    }

    public void ShowInformation(string title, string message, string? details = null, OptimizationStatus? status = null)
    {
        var dialog = new MessageDialog(
            title,
            message,
            new[] { new MessageDialogButton(_localization["ButtonOk"], "ok", true, IsDefault: true, IsCancel: true) },
            details,
            status
        );
        ShowDialog(dialog);
    }

    public void ShowError(string message)
    {
        var dialog = new MessageDialog(
            _localization["DialogErrorTitle"],
            message,
            new[] { new MessageDialogButton(_localization["ButtonOk"], "ok", true, IsDefault: true, IsCancel: true) }
        );
        ShowDialog(dialog);
    }

    private static void ShowDialog(MessageDialog dialog)
    {
        var owner = FindOwner();
        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        dialog.ShowDialog();
    }

    private static Window? FindOwner()
    {
        var active = System
            .Windows.Application.Current?.Windows.OfType<Window>()
            .FirstOrDefault(window => window.IsActive && window is not MessageDialog);
        return active ?? System.Windows.Application.Current?.MainWindow;
    }
}
