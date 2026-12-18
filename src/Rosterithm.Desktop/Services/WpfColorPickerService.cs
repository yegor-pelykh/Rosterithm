using System.Windows;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop.Services;

/// <summary>
/// Opens the themed application color picker dialog.
/// </summary>
public sealed class WpfColorPickerService : IColorPickerService
{
    public string? PickColor(string? initialHex, string title)
    {
        var window = new ColorPickerWindow(initialHex, title);
        if (GetActiveWindow() is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(window.SelectedHex)
            ? window.SelectedHex
            : null;
    }

    private static Window? GetActiveWindow()
    {
        var application = System.Windows.Application.Current;
        if (application is null)
        {
            return null;
        }

        foreach (Window window in application.Windows)
        {
            if (window.IsActive)
            {
                return window;
            }
        }

        return application.MainWindow;
    }
}
