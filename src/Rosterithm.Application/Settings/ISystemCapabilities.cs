namespace Rosterithm.Application.Settings;

public interface ISystemCapabilities
{
    int LogicalProcessors { get; }

    long TotalPhysicalMemoryBytes { get; }
}
