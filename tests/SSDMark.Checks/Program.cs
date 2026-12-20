using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SSDMark;
using SSDMark.Benchmark;
using SSDMark.Controls;
using QuickResult = SSDMark.Benchmark.QuickTestEngine.QuickTestResult;

if (args.Contains("--check-files"))
{
    TempFileChecks.RunAsync().GetAwaiter().GetResult();
    return;
}

// Drive discovery and I/O are injected for UI checks and screenshots.
AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions
{
    UseHeadlessDrawing = false
}).UseSkia().WithInterFont().SetupWithoutStarting();

var drive = new DriveDetails
{
    VolumeLabel = "Studio SSD", Root = "/Volumes/Studio SSD", Model = "NVMe SSD",
    InterfaceType = "NVMe", MediaType = "SSD", DriveFormat = "APFS", Serial = "DEMO-001",
    TotalSize = 1L << 40, FreeSpace = 640L << 30
};
var other = new DriveDetails
{
    VolumeLabel = "Archive", Root = "/Volumes/Archive", Model = "USB SSD",
    InterfaceType = "USB", DriveFormat = "ExFAT", Serial = "DEMO-002", TotalSize = 512L << 30
};
List<DriveDetails> drives = [drive, other];
var quick = new List<QuickResult>
{
    Result("SEQ1M Q8T1", 5400, 3900, 1024),
    Result("SEQ1M Q1T1", 4900, 3950, 1024),
    Result("RND4K Q32T16", 420, 340, 4),
    Result("RND4K Q1T1", 65, 52, 4)
};
bool pause = false;
var window = new MainWindow(() => drives, (config, _) => Task.FromResult(Curve(config)),
    async (_, token) =>
    {
        if (pause) await Task.Delay(Timeout.Infinite, token);
        return quick;
    });
window.Show();
Until(() => window.StartButton.IsEnabled);
Check(!window.ExportButton.IsEnabled, "New drive has no export");
Capture("idle");
Click(window.NavSettings);
window.WriteCheck.IsChecked = true;
Capture("settings");
Click(window.StartButton);
Check(window.WriteGauge.Value > 0 && window.ExportButton.IsEnabled, "Curve result");
Capture("overview");
Check(window.PageOverview.Extent.Height <= window.PageOverview.Viewport.Height, "Default overview fits");
Click(window.DetailButton);
Check(window.PageBenchmark.IsVisible && window.ChartCanvas.Children.Count > 0, "Full chart");
var point = window.ChartCanvas.TranslatePoint(new Point(window.ChartCanvas.Bounds.Width * 0.45, 20), window);
window.MouseMove(point!.Value);
Dispatcher.UIThread.RunJobs();
Check(window.CursorLine.IsVisible && window.SampleLabel.Text!.Contains("寫入"), "Chart pointer reports speeds");
Capture("curve");
window.MouseMove(new Point(5, 5));
Dispatcher.UIThread.RunJobs();
Check(!window.CursorLine.IsVisible, "Chart pointer clears when leaving");
Click(window.StartQuickButton);
Check(window.ReadGauge.Value == 5400 && window.WriteGauge.Value == 3950, "Independent peaks");
Check(window.PageQuick.IsVisible && !window.CurveStats.IsVisible, "No stale curve statistics");
Check(window.ExportButton.Content?.ToString() == "匯出快速測試", "Export latest quick test");
var seq = window.Row_Seq1M_Q8T1;
var random = window.Row_Rnd4K_Q32T16;
Check(seq.ReadBar.Value == 1 && random.ReadBar.Value < .1, "Throughput scale");
window.UnitIOPS.IsChecked = true;
Check(random.ReadBar.Value == 1 && seq.ReadBar.Value < .1, "IOPS scale");
window.UnitUs.IsChecked = true;
Check(seq.ReadBar.Value > random.ReadBar.Value, "Latency scale");
window.UnitGBps.IsChecked = true;
Check(seq.ReadValue.Text == (5400 / 1024.0).ToString("F3"), "GB/s conversion");
window.UnitMBps.IsChecked = true;
Capture("quick");
Check(window.PageOverview.Extent.Height <= window.PageOverview.Viewport.Height, "Quick results fit");
Click(window.NavQuick);
Check(window.PageQuick.IsVisible && !window.OverviewTop.IsVisible, "Quick detail view");
Click(window.RefreshButton);
Until(() => window.RefreshButton.IsEnabled);
Check(window.ExportButton.IsEnabled && seq.ReadBar.Value == 1, "Refresh retains the same disk's report");
Click(window.NavBenchmark);
Check(window.ExportButton.Content?.ToString() == "匯出傳輸曲線", "Curve report available after quick test");
Click(window.NavOverview);
Click((Button)window.DriveListPanel.Children[1]);
Check(window.ReadGauge.Value == 0 && !window.ExportButton.IsEnabled && seq.ReadBar.Value == 0,
    "Switching drives clears visible results");
Click((Button)window.DriveListPanel.Children[0]);
Check(window.ReadGauge.Value == 5400 && seq.ReadBar.Value == 1, "Previous drive restored");
pause = true;
Click(window.StartQuickButton);
Check(!window.ExportButton.IsEnabled && window.StopButton.IsEnabled, "Running actions");
Click(window.StopButton);
Until(() => window.StartButton.IsEnabled);
Check(window.ExportButton.IsEnabled && seq.ReadBar.Value == 1, "Cancelled run restores report");
window.WriteCheck.IsChecked = false;
Click(window.StartButton);
Check(window.WriteGauge.Value == 0 && window.WriteEmpty.IsVisible, "Unmeasured write is not a zero curve");
Capture("read-only", 1100, 700);
Check(window.PageOverview.Extent.Height <= window.PageOverview.Viewport.Height, "Minimum window fits curve overview");
drives = [new DriveDetails { Root = drive.Root, Serial = "DEMO-NEW" }];
Click(window.RefreshButton);
Until(() => window.RefreshButton.IsEnabled);
Check(window.ReadGauge.Value == 0 && !window.ExportButton.IsEnabled, "Replaced disk at same path");
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
var csv = MainWindow.ToQuickReport(quick, true).TrimEnd().Split('\n');
Check(csv.Length == 5 && csv.All(line => line.Split(',').Length == 7) && csv[1].Contains("5400.00"),
    "CSV has a header and four rows even with a decimal comma locale");
var readOnlySample = MainWindow.ToCsv(Curve(new BenchmarkConfig())).Split('\n')[1].TrimEnd();
Check(readOnlySample.Split(',').Length == 3 && readOnlySample.EndsWith(','), "Curve CSV locale and missing writes");
drives = [];
Click(window.RefreshButton);
Until(() => window.DriveListPanel.Children.Count == 0);
Check(!window.StartButton.IsEnabled && !window.StartQuickButton.IsEnabled && !window.ExportButton.IsEnabled,
    "Disconnected devices cannot start or export");
drives = [drive];
Click(window.RefreshButton);
Until(() => window.StartButton.IsEnabled);
Click(window.StartQuickButton);
window.Close();
Until(() => !window.IsVisible);
Check(!window.IsVisible, "Close while running cancels and waits for the engine");

void Capture(string name, int width = 1280, int height = 860)
{
    var root = (Grid)window.Content!;
    root.Background = window.Background;
    window.Width = width;
    window.Height = height;
    Dispatcher.UIThread.RunJobs();
    window.UpdateLayout();
    if (args.Length == 0) return;
    Directory.CreateDirectory(args[0]);
    using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
    bitmap.Render(root);
    bitmap.Save(Path.Combine(args[0], name + ".png"));
}

static void Check(bool ok, string check)
{
    if (!ok) throw new InvalidOperationException(check);
    Console.WriteLine($"PASS {check}");
}

static void Until(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!condition())
    {
        timeout.Token.ThrowIfCancellationRequested();
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(1);
    }
}

static void Click(Button button)
{
    if (!button.IsEffectivelyEnabled) throw new InvalidOperationException($"Disabled {button.Name}");
    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
}

static QuickResult Result(string name, double read, double write, int kb)
    => new()
    {
        Name = name, ReadMBps = read, WriteMBps = write,
        ReadIops = read * 1024 / kb, WriteIops = write * 1024 / kb,
        ReadLatencyUs = 1e6 * kb / 1024 / read, WriteLatencyUs = 1e6 * kb / 1024 / write
    };

static BenchmarkResult Curve(BenchmarkConfig config)
{
    var result = new BenchmarkResult
    {
        TestSizeBytes = config.TestSizeBytes, MeasuredWrite = config.MeasureWrite,
        AccessTimeMs = .04, Elapsed = TimeSpan.FromSeconds(12.6)
    };
    var rng = new Random(42);
    for (int i = 0; i < config.SampleCount; i++)
    {
        result.Samples.Add(new TransferSample
        {
            Position = (i + .5) / config.SampleCount,
            ReadMBps = 5040 + 180 * Math.Sin(i * .18) + 290 * rng.NextDouble(),
            WriteMBps = config.MeasureWrite ? 3850 + 180 * Math.Sin(i * .12) + 350 * rng.NextDouble() - i * 3 : 0
        });
    }
    result.MinReadMBps = result.Samples.Min(s => s.ReadMBps);
    result.MaxReadMBps = result.Samples.Max(s => s.ReadMBps);
    result.AvgReadMBps = result.Samples.Average(s => s.ReadMBps);
    result.MaxWriteMBps = result.Samples.Max(s => s.WriteMBps);
    result.AvgWriteMBps = result.Samples.Average(s => s.WriteMBps);
    result.BurstMBps = result.Samples.Take(10).Max(s => s.ReadMBps);
    return result;
}
