using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SSDMark.Controls;

public partial class TestRowControl : UserControl
{
    private double _readMBps;
    private double _writeMBps;
    private double _scaleMax = 1;
    private DisplayUnit _unit = DisplayUnit.MBps;

    private static readonly Brush AltBg = new SolidColorBrush(Color.FromRgb(0x10, 0x18, 0x28));
    private static readonly Brush ClearBg = Brushes.Transparent;

    public enum DisplayUnit { MBps, GBps, IOPS, Us }

    public string TestName
    {
        get => NameText.Text;
        set => NameText.Text = value;
    }

    public string Hint
    {
        get => HintText.Text;
        set => HintText.Text = value;
    }

    public double ReadIops { get; private set; }
    public double WriteIops { get; private set; }
    public double ReadLatencyUs { get; private set; }
    public double WriteLatencyUs { get; private set; }
    public double ReadMBps => _readMBps;
    public double WriteMBps => _writeMBps;

    public TestRowControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateBars();
    }

    public void SetAlternate(bool alt)
    {
        RootBorder.Background = alt ? AltBg : ClearBg;
    }

    public void Clear()
    {
        _readMBps = _writeMBps = 0;
        ReadIops = WriteIops = 0;
        ReadLatencyUs = WriteLatencyUs = 0;
        ReadValue.Text = "—";
        WriteValue.Text = "—";
        ReadBar.Width = 0;
        WriteBar.Width = 0;
    }

    public void SetRunning()
    {
        ReadValue.Text = "…";
        WriteValue.Text = "…";
    }

    public void SetValues(double readMBps, double writeMBps,
        double readIops, double writeIops,
        double readLatUs, double writeLatUs,
        double scaleMax, DisplayUnit unit)
    {
        _readMBps = readMBps;
        _writeMBps = writeMBps;
        ReadIops = readIops;
        WriteIops = writeIops;
        ReadLatencyUs = readLatUs;
        WriteLatencyUs = writeLatUs;
        _scaleMax = Math.Max(scaleMax, 1);
        _unit = unit;
        RefreshText();
        UpdateBars();
    }

    public void UpdateLive(double? readMBps, double? writeMBps, double scaleMax, DisplayUnit unit)
    {
        if (readMBps.HasValue) _readMBps = readMBps.Value;
        if (writeMBps.HasValue) _writeMBps = writeMBps.Value;
        _scaleMax = Math.Max(scaleMax, Math.Max(_readMBps, _writeMBps));
        _scaleMax = Math.Max(_scaleMax, 1);
        _unit = unit;
        RefreshText();
        UpdateBars();
    }

    public void ApplyUnit(DisplayUnit unit, double scaleMax)
    {
        _unit = unit;
        _scaleMax = Math.Max(scaleMax, 1);
        RefreshText();
        UpdateBars();
    }

    private void RefreshText()
    {
        ReadValue.Text = Format(_readMBps, ReadIops, ReadLatencyUs);
        WriteValue.Text = Format(_writeMBps, WriteIops, WriteLatencyUs);
    }

    private string Format(double mbps, double iops, double latUs)
    {
        if (mbps <= 0 && iops <= 0) return "—";
        return _unit switch
        {
            DisplayUnit.GBps => (mbps / 1024.0).ToString("F3"),
            DisplayUnit.IOPS => iops.ToString("N0"),
            DisplayUnit.Us => latUs.ToString("F1"),
            _ => mbps.ToString("F2")
        };
    }

    private void UpdateBars()
    {
        double max = Math.Max(_scaleMax, 1);
        double trackW = ReadBar.Parent is FrameworkElement fe ? fe.ActualWidth : 0;
        if (trackW <= 0) trackW = 200;

        ReadBar.Width = Math.Max(0, Math.Min(trackW, trackW * (_readMBps / max)));
        WriteBar.Width = Math.Max(0, Math.Min(trackW, trackW * (_writeMBps / max)));
    }
}
