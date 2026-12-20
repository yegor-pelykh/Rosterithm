using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Rosterithm.Desktop.Localization;

namespace Rosterithm.Desktop.Views;

public partial class DocumentInfoWindow : Window
{
    public DocumentInfoWindow(
        string filePath,
        string collectiveName,
        string schemaVersionText,
        string createdText,
        string updatedText,
        string savedStateText
    )
    {
        InitializeComponent();
        FilePathBox.Text = filePath;
        OrganizationTextBlock.Text = string.IsNullOrWhiteSpace(collectiveName)
            ? LocalizationService.Instance["DocumentInfoUnavailable"]
            : collectiveName.Trim();
        SchemaVersionTextBlock.Text = schemaVersionText;
        FileSizeTextBlock.Text = FormatFileSize(filePath);
        CreatedTextBlock.Text = createdText;
        UpdatedTextBlock.Text = updatedText;
        StateTextBlock.Text = savedStateText;
    }

    private void CopyPathButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(FilePathBox.Text);
            SetCopyStatus(LocalizationService.Instance["DocumentInfoPathCopied"], "SavedBrush");
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or ThreadStateException)
        {
            SetCopyStatus(
                LocalizationService.Instance.Format("DocumentInfoCopyFailedFormat", ex.Message),
                "ErrorBrush"
            );
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SetCopyStatus(string text, string brushKey)
    {
        CopyStatusText.Text = text;
        CopyStatusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        CopyStatusText.Visibility = Visibility.Visible;
    }

    private static string FormatFileSize(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return LocalizationService.Instance["DocumentInfoUnavailable"];
            }

            var localization = LocalizationService.Instance;
            var bytes = info.Length;
            if (bytes >= 1024 * 1024)
            {
                return localization.Format(
                    "DocumentInfoSizeMegabytesFormat",
                    (bytes / (1024d * 1024d)).ToString("0.##", localization.Culture)
                );
            }

            if (bytes >= 1024)
            {
                return localization.Format(
                    "DocumentInfoSizeKilobytesFormat",
                    (bytes / 1024d).ToString("0.##", localization.Culture)
                );
            }

            return localization.Format("DocumentInfoSizeBytesFormat", bytes);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return LocalizationService.Instance["DocumentInfoUnavailable"];
        }
    }
}
