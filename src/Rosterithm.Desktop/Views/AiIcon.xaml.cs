using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rosterithm.Desktop.Views;

public enum AiIconGlyph
{
    CreateFromDescription,
    EditFromDescription,
    Interpret,
    ConfirmCalculate,
    ApplyChanges,
    RecalculateConditions,
    RecalculateArea,
    Diagnosis,
    ModelSettings,
    ComposeText,
}

public partial class AiIcon : UserControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph),
        typeof(AiIconGlyph),
        typeof(AiIcon),
        new PropertyMetadata(AiIconGlyph.Interpret, OnGlyphChanged)
    );

    public static readonly DependencyProperty SparkleBrushProperty = DependencyProperty.Register(
        nameof(SparkleBrush),
        typeof(Brush),
        typeof(AiIcon),
        new PropertyMetadata(null)
    );

    private static readonly IReadOnlyDictionary<AiIconGlyph, Geometry> GlyphGeometries = new Dictionary<
        AiIconGlyph,
        Geometry
    >
    {
        [AiIconGlyph.CreateFromDescription] = Geometry.Parse(
            "M 2,1.5 H 7 L 9.2,3.7 V 12.2 H 2 Z M 7,1.5 V 3.7 H 9.2 M 5.6,6.2 V 9.4 M 4,7.8 H 7.2"
        ),
        [AiIconGlyph.EditFromDescription] = Geometry.Parse(
            "M 8.6,1.6 L 10.9,3.9 L 4.2,10.6 L 1.5,11.5 L 2.4,8.8 Z M 7.6,2.6 L 9.9,4.9"
        ),
        [AiIconGlyph.Interpret] = Geometry.Parse(
            "M 5.5,1.8 C 7.5,1.8 9.2,3.5 9.2,5.5 C 9.2,7.5 7.5,9.2 5.5,9.2 C 3.5,9.2 1.8,7.5 1.8,5.5 C 1.8,3.5 3.5,1.8 5.5,1.8 Z M 8.2,8.2 L 10,10 M 3.8,5.6 L 5.1,6.9 L 7.4,4.4"
        ),
        [AiIconGlyph.ConfirmCalculate] = Geometry.Parse("M 1.8,8.6 L 5.8,12.4 L 12.6,3.8"),
        [AiIconGlyph.ApplyChanges] = Geometry.Parse(
            "M 1.8,3.4 L 2.9,4.5 L 4.7,2.5 M 6.2,3.5 H 10.3 M 1.8,7.2 L 2.9,8.3 L 4.7,6.3 M 6.2,7.3 H 9.3 M 1.8,11 L 2.9,12.1 L 4.7,10.1 M 6.2,11.1 H 8.6"
        ),
        [AiIconGlyph.RecalculateConditions] = Geometry.Parse(
            "M 10.2,6.8 C 10.0,4.4 8.1,2.5 5.8,2.5 C 4.3,2.5 3.0,3.1 2.2,4.2 M 2.2,4.2 V 1.9 M 2.2,4.2 H 4.5 M 1.5,6.6 C 1.7,9.0 3.6,10.7 6.0,10.7 C 7.4,10.7 8.7,10.1 9.5,9.0 M 9.5,9.0 V 11.3 M 9.5,9.0 H 7.2"
        ),
        [AiIconGlyph.RecalculateArea] = Geometry.Parse(
            "M 2.2,4.5 V 2.2 H 4.5 M 7.5,2.2 H 9.4 V 4.5 M 9.4,7.5 V 9.4 H 7.5 M 4.5,9.4 H 2.2 V 7.5 M 4.6,4.3 L 7.4,5.9 L 4.6,7.5 Z"
        ),
        [AiIconGlyph.Diagnosis] = Geometry.Parse(
            "M 4.4,9.4 C 3.5,8.6 3,7.4 3,6.1 C 3,4.2 4.5,2.6 6.4,2.6 C 8.3,2.6 9.8,4.2 9.8,6.1 C 9.8,7.4 9.3,8.6 8.4,9.4 L 7.7,10.8 H 5.1 Z M 5.3,13.2 H 7.5 M 5.8,15 H 7"
        ),
        [AiIconGlyph.ModelSettings] = Geometry.Parse(
            "M 1.8,3.2 H 10.2 M 4.2,1.6 V 4.8 M 1.8,7.4 H 8.8 M 7.2,5.8 V 9 M 1.8,11.6 H 6.6 M 4.6,10 V 13.2"
        ),
        [AiIconGlyph.ComposeText] = Geometry.Parse("M 2,2.8 H 10.2 M 2,6 H 11.2 M 2,9.2 H 8.4 M 2,12.4 H 6.4"),
    };

    public AiIcon()
    {
        InitializeComponent();
        SetResourceReference(SparkleBrushProperty, "AiBrush");
        ApplyGlyph();
    }

    public AiIconGlyph Glyph
    {
        get => (AiIconGlyph)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public Brush? SparkleBrush
    {
        get => (Brush?)GetValue(SparkleBrushProperty);
        set => SetValue(SparkleBrushProperty, value);
    }

    private static void OnGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((AiIcon)d).ApplyGlyph();
    }

    private void ApplyGlyph()
    {
        GlyphPath.Data = GlyphGeometries[Glyph];
    }
}
