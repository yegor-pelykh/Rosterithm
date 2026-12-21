using System.Windows;
using Rosterithm.Desktop.ViewModels;

namespace Rosterithm.Desktop.Views;

public partial class CalculationResultWindow : Window
{
    public CalculationResultWindow()
    {
        InitializeComponent();
    }

    private void AiFailureHelpButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CalculationResultViewModel viewModel)
        {
            return;
        }

        if (viewModel.Diagnosis.CanRunAnalysis)
        {
            viewModel.Diagnosis.RunAnalysisCommand.Execute(null);
        }

        AiHelpPanel.BringIntoView();
    }
}
