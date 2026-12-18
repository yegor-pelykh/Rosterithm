namespace Rosterithm.Desktop.Services;

public interface IColorPickerService
{
    string? PickColor(string? initialHex, string title);
}
