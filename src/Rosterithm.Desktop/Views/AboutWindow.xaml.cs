using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Rosterithm.AI.Models;
using Rosterithm.Desktop.Localization;
using Rosterithm.Infrastructure.Storage;

namespace Rosterithm.Desktop.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var version = ResolveVersion();
        VersionSubtitleText.Text = LocalizationService.Instance.Format("AboutVersionFormat", version);
        VersionTextBlock.Text = version;
        RuntimeTextBlock.Text = RuntimeInformation.FrameworkDescription;
        OsTextBlock.Text = RuntimeInformation.OSDescription;
        ArchitectureTextBlock.Text = RuntimeInformation.ProcessArchitecture.ToString();
        ModelTextBlock.Text = ModelCatalog.FileName;
        DataFolderTextBlock.Text = new AppDataPaths().RootPath;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static string ResolveVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AboutWindow).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        var version = assembly.GetName().Version;
        return version is null ? "?" : version.ToString(3);
    }
}
