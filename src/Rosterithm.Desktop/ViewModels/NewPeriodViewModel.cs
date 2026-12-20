using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.ViewModels;

public sealed record PeriodMonthOption(int Month, string DisplayName);

public sealed partial class NewPeriodViewModel : ObservableObject
{
    public NewPeriodViewModel(int defaultYear, int defaultMonth, LocalizationService localization)
    {
        Months = Enumerable
            .Range(1, 12)
            .Select(month =>
            {
                var name = new DateTime(2000, month, 1).ToString("MMMM", localization.Culture);
                if (name.Length > 0)
                {
                    name = char.ToUpper(name[0], localization.Culture) + name[1..];
                }

                return new PeriodMonthOption(month, name);
            })
            .ToArray();

        var firstYear = Math.Min(defaultYear, DateTime.Today.Year) - 2;
        var lastYear = Math.Max(firstYear + 9, defaultYear);
        Years = Enumerable.Range(firstYear, lastYear - firstYear + 1).ToArray();
        SelectedYear = defaultYear;
        SelectedMonth = Months[defaultMonth - 1];
    }

    public event EventHandler? CloseRequested;

    public IReadOnlyList<PeriodMonthOption> Months { get; }

    public IReadOnlyList<int> Years { get; }

    [ObservableProperty]
    private PeriodMonthOption _selectedMonth = null!;

    [ObservableProperty]
    private int _selectedYear;

    public NewPeriodRequest? Result { get; private set; }

    [RelayCommand]
    private void Save()
    {
        Result = new NewPeriodRequest(SelectedYear, SelectedMonth.Month);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
