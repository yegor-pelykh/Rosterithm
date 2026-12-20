using Rosterithm.Application.Settings;

namespace Rosterithm.AI.Hardware;

public sealed class SystemCapabilitiesProbe : ISystemCapabilities
{
    public int LogicalProcessors => Math.Max(1, Environment.ProcessorCount);

    public long TotalPhysicalMemoryBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
}
