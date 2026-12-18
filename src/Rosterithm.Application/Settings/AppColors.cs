namespace Rosterithm.Application.Settings;

/// <summary>
/// Single source of truth for every theme colour in the application.
/// XAML never declares literal colours; dynamic resources are built from these constants.
/// </summary>
public static class AppColors
{
    // Shared
    public const string OnAccentText = "#FFFFFF";

    // Light schedule grid
    public const string LightWorkBackground = "#E6EFFE";
    public const string LightWorkForeground = "#1C3E9C";
    public const string LightDayOffBackground = "#EEF1F5";
    public const string LightDayOffForeground = "#4B5668";
    public const string LightVacationBackground = "#E4F4E9";
    public const string LightVacationForeground = "#1C6B3D";
    public const string LightSickLeaveBackground = "#FCEAEA";
    public const string LightSickLeaveForeground = "#A12B2B";
    public const string LightEmptyBackground = "#FFFFFF";
    public const string LightEmptyWeekendBackground = "#F5F7FB";
    public const string LightEmptyForeground = "#5C687C";
    public const string LightConflict = "#D97706";

    // Dark schedule grid
    public const string DarkWorkBackground = "#1E3A6E";
    public const string DarkWorkForeground = "#D6E4FF";
    public const string DarkDayOffBackground = "#2A3141";
    public const string DarkDayOffForeground = "#C5CEE0";
    public const string DarkVacationBackground = "#1D3B2C";
    public const string DarkVacationForeground = "#BFE8CD";
    public const string DarkSickLeaveBackground = "#442128";
    public const string DarkSickLeaveForeground = "#FFC9CF";
    public const string DarkEmptyBackground = "#1B2130";
    public const string DarkEmptyWeekendBackground = "#222A3B";
    public const string DarkEmptyForeground = "#9BA8BD";
    public const string DarkConflict = "#FFB020";

    // Light application chrome
    public const string LightWindowBackground = "#F3F5F9";
    public const string LightSurface = "#FFFFFF";
    public const string LightBorder = "#D8E0EC";
    public const string LightPrimaryText = "#172033";
    public const string LightSecondaryText = "#5C687C";
    public const string LightAccent = "#2E5AEA";
    public const string LightAccentHover = "#2549C7";
    public const string LightAccentPressed = "#1D3AA3";
    public const string LightSecondaryHover = "#EEF2F9";
    public const string LightSecondaryPressed = "#E1E8F3";
    public const string LightSaved = "#1D8A55";
    public const string LightUnsaved = "#C77700";
    public const string LightStatusBackground = "#E8EEF8";
    public const string LightError = "#B42318";
    public const string LightPanel = "#F2F6FB";
    public const string LightConflictPanelBackground = "#FFF8EC";
    public const string LightConflictPanelBorder = "#F0D9B5";
    public const string LightConflictTitle = "#8A4B08";
    public const string LightConflictText = "#7A3E00";
    public const string LightScrollTrack = "#EEF2F9";
    public const string LightScrollThumb = "#B9C4D6";
    public const string LightScrollThumbHover = "#94A3BD";
    public const string LightScrollThumbPressed = "#7688A6";
    public const string LightGridHeader = "#F5F8FC";
    public const string LightGridWeekendHeader = "#E8EFF9";

    // Dark application chrome
    public const string DarkWindowBackground = "#111622";
    public const string DarkSurface = "#181F2D";
    public const string DarkBorder = "#2C3649";
    public const string DarkPrimaryText = "#E8EEF8";
    public const string DarkSecondaryText = "#9BA8BD";
    public const string DarkAccent = "#5B8CFF";
    public const string DarkAccentHover = "#76A0FF";
    public const string DarkAccentPressed = "#4A79E6";
    public const string DarkSecondaryHover = "#222C3F";
    public const string DarkSecondaryPressed = "#2B374D";
    public const string DarkSaved = "#3DD68C";
    public const string DarkUnsaved = "#F0A742";
    public const string DarkStatusBackground = "#182235";
    public const string DarkError = "#FF8A8A";
    public const string DarkPanel = "#1E2636";
    public const string DarkConflictPanelBackground = "#332A18";
    public const string DarkConflictPanelBorder = "#5A4925";
    public const string DarkConflictTitle = "#FFD08A";
    public const string DarkConflictText = "#F0D9AE";
    public const string DarkScrollTrack = "#141B29";
    public const string DarkScrollThumb = "#3A475E";
    public const string DarkScrollThumbHover = "#52627F";
    public const string DarkScrollThumbPressed = "#6B7FA3";
    public const string DarkGridHeader = "#1D2535";
    public const string DarkGridWeekendHeader = "#263149";
}
