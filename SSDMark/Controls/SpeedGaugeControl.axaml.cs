using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace SSDMark.Controls;

public partial class SpeedGaugeControl : UserControl
{
    private double _value;
    private double _max = 8000;
    private Color _accent = Color.FromRgb(0x58, 0xE1, 0xCA);

    public SpeedGaugeControl()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Redraw();
        GaugeCanvas.SizeChanged += (_, _) => Redraw();
        SizeChanged += (_, _) => Redraw();
    }

    public string Title
    {
        get => TitleText.Text ?? "";
        set => TitleText.Text = value;
    }

    public string Unit
    {
        get => UnitText.Text ?? "";
        set => UnitText.Text = value;
    }

    public double MaxScale
    {
        get => _max;
        set
        {
            if (_max == value) return;
            _max = Math.Max(value, 1);
            MaxLabel.Text = FormatScale(_max);
            Redraw();
        }
    }

    public IBrush AccentBrush
    {
        get => new SolidColorBrush(_accent);
        set
        {
            if (value is ISolidColorBrush scb)
            {
                _accent = scb.Color;
                TitleText.Foreground = value;
                Redraw();
            }
        }
    }

    public double Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = Math.Max(0, value);
            ValueText.Text = _value <= 0 ? "—" : _value.ToString("F0");
            Redraw();
        }
    }

    public void SetValue(double mbps, double? scaleMax = null)
    {
        if (scaleMax is > 0)
            MaxScale = scaleMax.Value;
        Value = mbps;
    }

    public void Clear()
    {
        SetValue(0, 8000);
    }

    private void Redraw()
    {
        GaugeCanvas.Children.Clear();
        double w = GaugeCanvas.Bounds.Width;
        double h = GaugeCanvas.Bounds.Height;
        if (w < 40 || h < 40)
        {
            w = Bounds.Width > 40 ? Bounds.Width : 160;
            h = Math.Max(GaugeHost.Bounds.Height, 100);
        }
        if (w < 40 || h < 40) return;

        double size = Math.Min(w, h * 1.88);
        double cx = w / 2;
        double cy = h * 0.92;
        double r = size * 0.42;
        ScaleLabels.Width = r * 2 + 28;
        ValueText.FontSize = Math.Min(36, r * 0.33);
        double thickness = Math.Clamp(r * 0.18, 8, 14);

        var trackBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x38, 0x40));
        for (int i = 0; i <= 40; i++)
        {
            double angle = 180 + i * 4.5;
            GaugeCanvas.Children.Add(new Line
            {
                StartPoint = Polar(cx, cy, r - thickness / 2, angle),
                EndPoint = Polar(cx, cy, r + thickness / 2, angle),
                Stroke = i % 5 == 0 ? new SolidColorBrush(_accent) : trackBrush,
                StrokeThickness = 3
            });
        }

        double ratio = Math.Clamp(_value / Math.Max(_max, 1), 0, 1);
        if (ratio > 0.002)
        {
            double endAngle = 180 + 180 * ratio;
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative)
            };
            brush.GradientStops.Add(new GradientStop(Darken(_accent, 0.35), 0));
            brush.GradientStops.Add(new GradientStop(_accent, 1));
            GaugeCanvas.Children.Add(MakeArc(cx, cy, r, 180, endAngle, thickness, brush));
        }
    }

    private static Avalonia.Controls.Shapes.Path MakeArc(double cx, double cy, double r, double startDeg, double endDeg,
        double thickness, IBrush stroke)
    {
        var start = Polar(cx, cy, r, startDeg);
        var end = Polar(cx, cy, r, endDeg);
        double sweep = endDeg - startDeg;
        bool large = sweep > 180.001;

        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments!.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = large,
            IsStroked = true
        });

        var geo = new PathGeometry();
        geo.Figures!.Add(fig);

        return new Avalonia.Controls.Shapes.Path
        {
            Data = geo,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            Fill = null
        };
    }

    private static Point Polar(double cx, double cy, double r, double deg)
    {
        double rad = deg * Math.PI / 180.0;
        return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    private static Color Darken(Color c, double amount)
        => Color.FromRgb(
            (byte)(c.R * (1 - amount)),
            (byte)(c.G * (1 - amount)),
            (byte)(c.B * (1 - amount)));

    private static string FormatScale(double v)
        => v >= 1000 ? ((int)Math.Round(v)).ToString() : v.ToString("F0");
}
