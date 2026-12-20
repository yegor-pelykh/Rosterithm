using System.Windows;

namespace Rosterithm.Desktop.Views;

public partial class AiGenerationWindow : Window
{
    public AiGenerationWindow()
    {
        InitializeComponent();
    }

    private void AiGenerationWindow_Loaded(object sender, RoutedEventArgs e)
    {
        SourceTextBox.Focus();
    }
}
