using System.Windows;
using System.Windows.Controls;
using Rosterithm.Application.Scheduling;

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
    public MessageDialog(
        string title,
        string message,
        IReadOnlyList<MessageDialogButton> buttons,
        string? details = null,
        OptimizationStatus? status = null
    )
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        StatusIcon.Status = status;
        if (!string.IsNullOrWhiteSpace(details))
        {
            DetailsText.Text = details;
            DetailsExpander.Visibility = Visibility.Visible;
        }

        foreach (var definition in buttons)
        {
            var button = new Button
            {
                Content = definition.Label,
                MinWidth = (double)FindResource("DialogButtonMinWidth"),
                Margin = (Thickness)FindResource("ButtonGap"),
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
