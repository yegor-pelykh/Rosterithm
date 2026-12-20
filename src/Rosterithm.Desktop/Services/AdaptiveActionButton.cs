using System.Windows;

namespace Rosterithm.Desktop.Services;

public static class AdaptiveActionButton
{
    public static readonly DependencyProperty IsPrimaryProperty = DependencyProperty.RegisterAttached(
        "IsPrimary",
        typeof(bool),
        typeof(AdaptiveActionButton),
        new PropertyMetadata(false)
    );

    public static bool GetIsPrimary(DependencyObject obj)
    {
        return (bool)obj.GetValue(IsPrimaryProperty);
    }

    public static void SetIsPrimary(DependencyObject obj, bool value)
    {
        obj.SetValue(IsPrimaryProperty, value);
    }
}
