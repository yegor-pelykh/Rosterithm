using System.IO;

namespace Rosterithm.Infrastructure.Storage;

public sealed class AppDataPaths
{
    public const string AppFolderName = "Rosterithm";

    public AppDataPaths()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName))
    { }

    public AppDataPaths(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Root path is required.", nameof(rootPath));
        }

        RootPath = Path.GetFullPath(rootPath);
    }

    public string RootPath { get; }

    public string SettingsFilePath => Path.Combine(RootPath, "settings.json");

    public string RecentDocumentsFilePath => Path.Combine(RootPath, "recent-documents.json");

    public string WorkingDirectory => Path.Combine(RootPath, "Working");

    public string LocksDirectory => Path.Combine(RootPath, "Locks");
}
