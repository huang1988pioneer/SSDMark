using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SSDMark.Controls;

public partial class SpeedGaugeControl : UserControl
{
    private double _value;
    private double _max = 8000;
    private Color _accent = Color.FromRgb(0x3B, 0x82, 0xF6);

    public SpeedGaugeControl()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
    }

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public string Unit
    {
        get => UnitText.Text;
        set => UnitText.Text = value;
    }

    public double MaxScale
    {
        get => _max;
        set
        {
            _max = Math.Max(value, 1);
            MaxLabel.Text = FormatScale(_max);
            Redraw();
        }
    }

    public Brush AccentBrush
    {
        get => new SolidColorBrush(_accent);
        set
        {
            if (value is SolidColorBrush scb)
            {
                _accent = scb.Color;
                Redraw();
            }
        }
    }

    public double Value
    {
        get => _value;
        set
        {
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
        _value = 0;
        ValueText.Text = "—";
        Redraw();
    }

    private void GaugeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        GaugeCanvas.Children.Clear();
        double w = GaugeCanvas.ActualWidth;
        double h = GaugeCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        double size = Math.Min(w, h * 1.65);
        double cx = w / 2;
        double cy = h * 0.92;
        double r = size * 0.42;
        double thickness = Math.Clamp(r * 0.18, 8, 14);

        // Track arc (180°)
        var trackBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x2D, 0x45));
        GaugeCanvas.Children.Add(MakeArc(cx, cy, r, 180, 360, thickness, trackBrush));

        // Value arc
        double ratio = Math.Clamp(_value / Math.Max(_max, 1), 0, 1);
        if (ratio > 0.002)
        {
            double endAngle = 180 + 180 * ratio;
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5)
            };
            var c0 = Darken(_accent, 0.35);
            brush.GradientStops.Add(new GradientStop(c0, 0));
            brush.GradientStops.Add(new GradientStop(_accent, 1));
            GaugeCanvas.Children.Add(MakeArc(cx, cy, r, 180, endAngle, thickness, brush));
        }
    }

    private static Path MakeArc(double cx, double cy, double r, double startDeg, double endDeg,
        double thickness, Brush stroke)
    {
        // Convert: 180° = left, 360° = right (standard math: 0° right, CCW)
        // Our angles: 180 = left flat, 270 = top, 360 = right flat
        var start = Polar(cx, cy, r, startDeg);
        var end = Polar(cx, cy, r, endDeg);
        double sweep = endDeg - startDeg;
        bool large = sweep > 180.001;

        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = large,
            IsStroked = true
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);

        return new Path
        {
            Data = geo,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Fill = null
        };
    }

    private static Point Polar(double cx, double cy, double r, double deg)
    {
        // Screen coords: 0° right, clockwise for our gauge drawing
        // We want 180° left, increasing clockwise to 360° right
        double rad = deg * Math.PI / 180.0;
        return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    private static Color Darken(Color c, double amount)
    {
        return Color.FromRgb(
            (byte)(c.R * (1 - amount)),
            (byte)(c.G * (1 - amount)),
            (byte)(c.B * (1 - amount)));
    }

    private static string FormatScale(double v)
    {
        if (v >= 1000) return ((int)Math.Round(v)).ToString();
        return v.ToString("F0");
    }
}
