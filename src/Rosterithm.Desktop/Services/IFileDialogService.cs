namespace Rosterithm.Desktop.Services;

public interface IFileDialogService
{
    string? ShowOpenDocument();

    string? ShowSaveDocument(string suggestedFileName, bool saveAs);

    string? ShowOpenModelFile();

    string? ShowSaveExportFile(string title, string filter, string defaultExtension, string suggestedFileName);

    string? ShowOpenSettingsFile(string title, string filter);

    string? ShowSaveSettingsFile(string title, string filter, string defaultExtension, string suggestedFileName);

    string? ShowChooseFolder(string title, string? initialDirectory);
}
