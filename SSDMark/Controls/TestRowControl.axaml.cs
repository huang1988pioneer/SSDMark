using Avalonia.Controls;
using Avalonia.Media;
using QuickResult = SSDMark.Benchmark.QuickTestEngine.QuickTestResult;

namespace SSDMark.Controls;

public partial class TestRowControl : UserControl
{
    public enum DisplayUnit { MBps, GBps, IOPS, Us }

    public TestRowControl() => InitializeComponent();

    public void Configure(string name, string hint, bool alternate)
    {
        NameText.Text = name;
        HintText.Text = hint;
        RootBorder.Background = alternate ? new SolidColorBrush(Color.Parse("#191D22")) : Brushes.Transparent;
    }

    private static (double Read, double Write) Values(QuickResult r, DisplayUnit unit) => unit switch
    {
        DisplayUnit.GBps => (r.ReadMBps / 1024, r.WriteMBps / 1024),
        DisplayUnit.IOPS => (r.ReadIops, r.WriteIops),
        DisplayUnit.Us => (r.ReadLatencyUs, r.WriteLatencyUs),
        _ => (r.ReadMBps, r.WriteMBps)
    };

    public void Display(IReadOnlyList<QuickResult> results, DisplayUnit unit)
    {
        var result = results.FirstOrDefault(r => r.Name == NameText.Text);
        if (result == null)
        {
            ReadValue.Text = WriteValue.Text = "—";
            ReadBar.Value = WriteBar.Value = 0;
            return;
        }

        // Use one scale for all rows, including partial results during a test.
        double max = results.Max(r =>
        {
            var pair = Values(r, unit);
            return Math.Max(pair.Read, pair.Write);
        });
        var (read, write) = Values(result, unit);
        string format = unit switch
        {
            DisplayUnit.GBps => "F3",
            DisplayUnit.IOPS => "N0",
            DisplayUnit.Us => "F1",
            _ => "F2"
        };
        ReadValue.Text = read.ToString(format);
        WriteValue.Text = write.ToString(format);
        ReadBar.Value = max > 0 ? read / max : 0;
        WriteBar.Value = max > 0 ? write / max : 0;
    }
}
