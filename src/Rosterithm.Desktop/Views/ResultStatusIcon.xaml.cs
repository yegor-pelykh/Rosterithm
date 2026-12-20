using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Rosterithm.Application.Scheduling;

namespace Rosterithm.Desktop.Views;

public partial class ResultStatusIcon : UserControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
        nameof(Status),
        typeof(OptimizationStatus?),
        typeof(ResultStatusIcon),
        new PropertyMetadata(null, OnStatusChanged)
    );

    private static readonly Geometry CheckGeometry = Geometry.Parse("M 2.5,8.5 L 6.5,12.5 L 13.5,4");
    private static readonly Geometry ClockGeometry = Geometry.Parse(
        "M 8,2 C 11.3,2 14,4.7 14,8 C 14,11.3 11.3,14 8,14 C 4.7,14 2,11.3 2,8 C 2,4.7 4.7,2 8,2 Z M 8,5 V 8.5 L 10.5,10"
    );
    private static readonly Geometry HourglassGeometry = Geometry.Parse(
        "M 4,2 H 12 M 4,14 H 12 M 5,2 C 5,5.5 6.5,7 8,8 C 6.5,9 5,10.5 5,14 M 11,2 C 11,5.5 9.5,7 8,8 C 9.5,9 11,10.5 11,14"
    );
    private static readonly Geometry CrossGeometry = Geometry.Parse("M 4,4 L 12,12 M 12,4 L 4,12");
    private static readonly Geometry StopGeometry = Geometry.Parse("M 4.5,4.5 H 11.5 V 11.5 H 4.5 Z");
    private static readonly Geometry WarningGeometry = Geometry.Parse(
        "M 8,2.5 L 14,13.5 H 2 Z M 8,6.5 V 10 M 8,11.8 V 12"
    );

    public ResultStatusIcon()
    {
        InitializeComponent();
        ApplyStatus();
    }

    public OptimizationStatus? Status
    {
        get => (OptimizationStatus?)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    private static void OnStatusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((ResultStatusIcon)d).ApplyStatus();
    }

    private void ApplyStatus()
    {
        var status = Status;
        if (status is null)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        Visibility = Visibility.Visible;
        var (brushKey, geometry) = status.Value switch
        {
            OptimizationStatus.Optimal => ("SavedBrush", CheckGeometry),
            OptimizationStatus.Feasible => ("UnsavedBrush", ClockGeometry),
            OptimizationStatus.Unknown => ("UnsavedBrush", HourglassGeometry),
            OptimizationStatus.Infeasible => ("ErrorBrush", CrossGeometry),
            OptimizationStatus.Cancelled => ("SecondaryTextBrush", StopGeometry),
            _ => ("ErrorBrush", WarningGeometry),
        };

        Badge.SetResourceReference(Shape.FillProperty, brushKey);
        Glyph.SetResourceReference(Shape.StrokeProperty, brushKey);
        Glyph.Data = geometry;
    }
}
