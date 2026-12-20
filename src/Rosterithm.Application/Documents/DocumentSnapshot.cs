using System.IO;

namespace Rosterithm.Application.Documents;

public sealed record DocumentSnapshot(string FilePath, int SchemaVersion, bool IsDirty, CollectiveInfo Collective)
{
    public string FileName => Path.GetFileName(FilePath);
}
