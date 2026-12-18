using System.Windows;
using System.Windows.Controls;

namespace Rosterithm.Desktop.Views;

public sealed record MessageDialogButton(
    string Label,
    string Result,
    bool IsPrimary,
    bool IsDefault = false,
    bool IsCancel = false
);

public partial class MessageDialog : Window
{
    public MessageDialog(string title, string message, IReadOnlyList<MessageDialogButton> buttons)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;

        foreach (var definition in buttons)
        {
            var button = new Button
            {
                Content = definition.Label,
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = definition.IsDefault,
                IsCancel = definition.IsCancel,
                Style = (Style)FindResource(definition.IsPrimary ? "PrimaryButtonStyle" : "SecondaryButtonStyle"),
            };
            button.Click += (_, _) =>
            {
                Result = definition.Result;
                DialogResult = true;
            };
            ButtonsPanel.Children.Add(button);
        }
    }

    public string? Result { get; private set; }
}
