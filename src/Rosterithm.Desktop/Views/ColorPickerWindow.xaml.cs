using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.Views;

public partial class ColorPickerWindow : Window
{
    private bool _updating;
    private Color _color = Colors.White;
    private readonly Color _originalColor;

    public ColorPickerWindow(string? initialHex, string? title)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
        }

        if (!AppThemeService.TryParseColor(initialHex, out _color))
        {
            _color = Colors.White;
        }

        _originalColor = _color;
        OriginalPreviewBorder.Background = AppThemeService.CreateBrush(_originalColor);
        OriginalHexText.Text = LocalizationService.Instance.Format("ColorPickerOriginalFormat", ToHex(_originalColor));
        BuildPresets();
        ApplyColor(_color, updateHex: true);
    }

    public string SelectedHex { get; private set; } = string.Empty;

    private void BuildPresets()
    {
        for (var index = 0; index < 12; index++)
        {
            AddPreset(FromHsv(index * 30, 0.72, 0.95));
        }

        for (var index = 0; index < 8; index++)
        {
            var level = (byte)(index * 255 / 7);
            AddPreset(Color.FromRgb(level, level, level));
        }
    }

    private void AddPreset(Color color)
    {
        var hex = ToHex(color);
        var button = new Button
        {
            Background = AppThemeService.CreateBrush(color),
            Style = (Style)FindResource("ColorSwatchButtonStyle"),
            Width = (double)FindResource("SwatchSizeLarge"),
            Height = (double)FindResource("SwatchSizeLarge"),
            Margin = (Thickness)FindResource("SpacingBottom10"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = color,
            ToolTip = hex,
        };
        button.Click += PresetButton_Click;
        PresetGrid.Children.Add(button);
    }

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Color color })
        {
            ApplyColor(color, updateHex: true);
        }
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        if (AppThemeService.TryParseColor(HexBox.Text, out var color))
        {
            ApplyColor(color, updateHex: false);
        }
    }

    private void HexBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HexBox.SelectAll();
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating)
        {
            return;
        }

        ApplyColor(
            Color.FromRgb(
                (byte)Math.Round(RedSlider.Value),
                (byte)Math.Round(GreenSlider.Value),
                (byte)Math.Round(BlueSlider.Value)
            ),
            updateHex: true
        );
    }

    private void ApplyColor(Color color, bool updateHex)
    {
        _updating = true;
        _color = color;
        PreviewBorder.Background = AppThemeService.CreateBrush(color);
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        RedValue.Text = color.R.ToString(CultureInfo.InvariantCulture);
        GreenValue.Text = color.G.ToString(CultureInfo.InvariantCulture);
        BlueValue.Text = color.B.ToString(CultureInfo.InvariantCulture);
        UpdateChannelGradients(color);
        if (updateHex)
        {
            HexBox.Text = ToHex(color);
        }

        _updating = false;
    }

    private void UpdateChannelGradients(Color color)
    {
        RedSlider.Background = CreateGradient(Color.FromRgb(0, color.G, color.B), Color.FromRgb(255, color.G, color.B));
        GreenSlider.Background = CreateGradient(
            Color.FromRgb(color.R, 0, color.B),
            Color.FromRgb(color.R, 255, color.B)
        );
        BlueSlider.Background = CreateGradient(
            Color.FromRgb(color.R, color.G, 0),
            Color.FromRgb(color.R, color.G, 255)
        );
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedHex = ToHex(_color);
        DialogResult = true;
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static LinearGradientBrush CreateGradient(Color from, Color to)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        brush.GradientStops.Add(new GradientStop(from, 0));
        brush.GradientStops.Add(new GradientStop(to, 1));
        brush.Freeze();
        return brush;
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        var h = (hue % 360 + 360) % 360 / 60;
        var c = value * saturation;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var m = value - c;
        double r,
            g,
            b;
        if (h < 1)
        {
            (r, g, b) = (c, x, 0);
        }
        else if (h < 2)
        {
            (r, g, b) = (x, c, 0);
        }
        else if (h < 3)
        {
            (r, g, b) = (0, c, x);
        }
        else if (h < 4)
        {
            (r, g, b) = (0, x, c);
        }
        else if (h < 5)
        {
            (r, g, b) = (x, 0, c);
        }
        else
        {
            (r, g, b) = (c, 0, x);
        }

        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255)
        );
    }
}
