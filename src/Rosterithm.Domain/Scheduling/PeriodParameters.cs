namespace Rosterithm.Domain.Scheduling;

public sealed record PeriodParameters(int MaxShiftMinutes, int NightStartMinute, int NightEndMinute)
{
    public static PeriodParameters Default { get; } = new(ScheduleTimeRules.TechnicalMaxShiftMinutes, 22 * 60, 6 * 60);

    public static bool TryValidate(PeriodParameters? parameters, out PeriodParameters normalized)
    {
        normalized = Default;
        if (parameters is null)
        {
            return false;
        }

        if (
            !ScheduleTimeRules.IsValidDurationMinutes(parameters.MaxShiftMinutes)
            || !ScheduleTimeRules.IsValidStartMinute(parameters.NightStartMinute)
            || !ScheduleTimeRules.IsValidStartMinute(parameters.NightEndMinute)
            || parameters.NightStartMinute == parameters.NightEndMinute
        )
        {
            return false;
        }

        normalized = parameters;
        return true;
    }
}
