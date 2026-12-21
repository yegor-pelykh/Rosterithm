using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public sealed partial class ScheduleExportColorsViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly IColorPickerService _colorPicker;

    public ScheduleExportColorsViewModel(
        ExportPalette palette,
        LocalizationService localization,
        IColorPickerService colorPicker
    )
    {
        _localization = localization;
        _colorPicker = colorPicker;
        ColorItems = ExportPaletteItems.Create(localization, palette);
        foreach (var item in ColorItems)
        {
            item.PropertyChanged += OnColorItemChanged;
        }

        ResetCommand.NotifyCanExecuteChanged();
        OkCommand.NotifyCanExecuteChanged();
    }

    public event EventHandler? CloseRequested;

    public ObservableCollection<ColorSettingItem> ColorItems { get; }

    public ExportPalette? Result { get; private set; }

    public bool HasInvalidColor => ColorItems.Any(item => !item.IsValidColor);

    [RelayCommand]
    private void PickColor(ColorSettingItem? item)
    {
        if (item is null)
        {
            return;
        }

        var picked = _colorPicker.PickColor(item.Value, _localization["SettingsColorDialogTitle"]);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            item.Value = picked;
        }
    }

    [RelayCommand]
    private void Reset()
    {
        ExportPaletteItems.Apply(ColorItems, ExportPalette.CreateLight());
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Ok()
    {
        if (!CanConfirm())
        {
            return;
        }

        Result = ExportPalettePolicy.Normalize(ExportPaletteItems.ToPalette(ColorItems));
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnColorItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ColorSettingItem.Value) or nameof(ColorSettingItem.IsValidColor))
        {
            OnPropertyChanged(nameof(HasInvalidColor));
            OkCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanConfirm() => ColorItems.All(item => item.IsValidColor);
}
