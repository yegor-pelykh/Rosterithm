using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Domain.Planning;

public sealed record NightWindow(int StartMinute, int EndMinute)
{
    public static NightWindow Default { get; } = new(22 * 60, 6 * 60);

    public static bool TryValidate(NightWindow? window, out NightWindow normalized)
    {
        normalized = Default;
        if (window is null)
        {
            return false;
        }

        if (
            !ScheduleTimeRules.IsValidStartMinute(window.StartMinute)
            || !ScheduleTimeRules.IsValidStartMinute(window.EndMinute)
            || window.StartMinute == window.EndMinute
        )
        {
            return false;
        }

        normalized = window;
        return true;
    }
}
