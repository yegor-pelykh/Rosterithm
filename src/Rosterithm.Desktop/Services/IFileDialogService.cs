namespace Rosterithm.Desktop.Services;

public interface IFileDialogService
{
    string? ShowOpenDocument();

    string? ShowSaveDocument(string suggestedFileName, bool saveAs);

    string? ShowOpenModelFile();

    string? ShowChooseFolder(string title, string? initialDirectory);
}
