using Rosterithm.Application.Settings;

namespace Rosterithm.AI.Hardware;

/// <summary>
/// Reports general device capabilities without loading model weights or native backends.
/// </summary>
public sealed class SystemCapabilitiesProbe : ISystemCapabilities
{
    public int LogicalProcessors => Math.Max(1, Environment.ProcessorCount);

    public long TotalPhysicalMemoryBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
}
