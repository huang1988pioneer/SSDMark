using System.Globalization;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SSDMark.Benchmark;
using SSDMark.Controls;
using IoPath = System.IO.Path;

namespace SSDMark;

public partial class MainWindow : Window
{
    private CancellationTokenSource? _cts;
    private BenchmarkResult? _lastResult;
    private readonly BenchmarkEngine _engine = new();
    private readonly List<TransferSample> _liveSamples = new();
    private double _yMax = 100;

    private CancellationTokenSource? _quickCts;
    private readonly QuickTestEngine _quickEngine = new();
    private List<QuickTestEngine.QuickTestResult>? _quickResults;
    private TestRowControl.DisplayUnit _currentUnit = TestRowControl.DisplayUnit.MBps;

    private DriveItem? _selectedDrive;
    private readonly List<DriveItem> _drives = new();
    private readonly Dictionary<Button, DriveItem> _driveButtons = new();
    private string _currentPage = "Overview";

    private static readonly IBrush DriveSelectedBg = new SolidColorBrush(Color.FromRgb(0x1E, 0x3A, 0x5F));
    private static readonly IBrush DriveNormalFg = new SolidColorBrush(Color.FromRgb(0x8B, 0x9B, 0xB4));
    private static readonly IBrush DriveSelectedFg = new SolidColorBrush(Color.FromRgb(0xE8, 0xEE, 0xF7));

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            ReadGauge.AccentBrush = (IBrush)this.FindResource("ReadColor")!;
            WriteGauge.AccentBrush = (IBrush)this.FindResource("WriteColor")!;
            RefreshDrives();
            DrawAllCharts();
            InitQuickRows();
            ShowPage("Overview");
        };

        ChartCanvas.SizeChanged += (_, _) => DrawAllCharts();
        ReadChartCanvas.SizeChanged += (_, _) => DrawAllCharts();
        WriteChartCanvas.SizeChanged += (_, _) => DrawAllCharts();

        _engine.ProgressChanged += OnProgress;
        _quickEngine.ProgressChanged += OnQuickProgress;
    }

    private void RefreshDrives()
    {
        string? prevRoot = _selectedDrive?.Root;
        DriveListPanel.Children.Clear();
        _drives.Clear();
        _driveButtons.Clear();

        List<DriveInfo> volumes;
        try
        {
            volumes = DriveInfoService.ListBenchmarkVolumes();
        }
        catch (Exception ex)
        {
            SidebarHint.Text = "磁碟列舉失敗: " + ex.Message;
            ClearDriveInfo();
            return;
        }

        foreach (var d in volumes)
        {
            try
            {
                // Canonical root for tests: prefer DriveInfo.Name as-is
                string root = d.Name;
                string label = "磁碟";
                string model = "";
                long total = 0;
                try
                {
                    var det = DriveInfoService.GetDetails(root);
                    root = string.IsNullOrWhiteSpace(det.Root) ? root : det.Root;
                    total = det.TotalSize;
                    label = !string.IsNullOrWhiteSpace(det.VolumeLabel)
                        ? det.VolumeLabel!
                        : FriendlyLabelFromRoot(root);
                    if (!string.IsNullOrWhiteSpace(det.Model) &&
                        !string.Equals(det.Model, label, StringComparison.OrdinalIgnoreCase))
                        model = det.Model!;
                }
                catch
                {
                    label = FriendlyLabelFromRoot(root);
                    try { total = d.TotalSize; } catch { /* ignore */ }
                }

                // Short label: volume name only (e.g. "adata") — easy to spot
                string sizeHint = total > 0 ? $" · {FormatBytes(total)}" : "";
                string shortLabel = label + sizeHint;
                string display = string.IsNullOrEmpty(model)
                    ? $"{label}  ({FormatRoot(root)})"
                    : $"{label}  ({FormatRoot(root)})  [{model}]";

                var item = new DriveItem
                {
                    Root = root,
                    Display = display,
                    ShortLabel = shortLabel,
                    Info = d
                };
                _drives.Add(item);

                var btn = new Button
                {
                    Classes = { "drive" },
                    Tag = item,
                    Content = BuildDriveContent(item, false)
                };
                ToolTip.SetTip(btn, display);
                btn.Click += DriveItem_Click;
                _driveButtons[btn] = item;
                DriveListPanel.Children.Add(btn);
            }
            catch
            {
                // one bad volume must not drop the rest
            }
        }

        SidebarHint.Text = _drives.Count == 0
            ? "未發現可測試磁碟區"
            : string.Join(" · ", _drives.Select(x =>
            {
                string n = DriveInfoService.NormalizeRootKey(x.Root);
                return n.StartsWith("/Volumes/", StringComparison.Ordinal)
                    ? n["/Volumes/".Length..]
                    : FriendlyLabelFromRoot(x.Root);
            }));

        DriveItem? pick = _drives.FirstOrDefault(d =>
                RootsEqual(d.Root, prevRoot))
            ?? PreferDefaultDrive(_drives)
            ?? _drives.FirstOrDefault();

        if (pick != null)
            SelectDrive(pick);
        else
            ClearDriveInfo();
    }

    private static string FriendlyLabelFromRoot(string root)
    {
        string key = DriveInfoService.NormalizeRootKey(root);
        if (key.StartsWith("/Volumes/", StringComparison.Ordinal))
            return key["/Volumes/".Length..];
        if (key == "/System/Volumes/Data") return "Macintosh HD - Data";
        if (key == "/") return "Macintosh HD";
        string leaf = IoPath.GetFileName(key);
        return string.IsNullOrEmpty(leaf) ? key : leaf;
    }

    private static bool RootsEqual(string? a, string? b)
    {
        if (a is null || b is null) return false;
        return string.Equals(
            DriveInfoService.NormalizeRootKey(a),
            DriveInfoService.NormalizeRootKey(b),
            StringComparison.OrdinalIgnoreCase);
    }

    private static DriveItem? PreferDefaultDrive(List<DriveItem> drives)
    {
        // Prefer real external volumes under /Volumes (skip tiny disk images when possible)
        return drives
                   .Where(d => DriveInfoService.NormalizeRootKey(d.Root)
                       .StartsWith("/Volumes/", StringComparison.Ordinal))
                   .OrderByDescending(d =>
                   {
                       try { return d.Info.TotalSize; }
                       catch { return 0L; }
                   })
                   .FirstOrDefault()
               ?? drives.FirstOrDefault(d =>
                   RootsEqual(d.Root, "/System/Volumes/Data"))
               ?? drives.FirstOrDefault(d =>
                   RootsEqual(d.Root, "/") || d.Root.StartsWith("/Users", StringComparison.Ordinal));
    }

    private static string FormatRoot(string name)
    {
        if (OperatingSystem.IsWindows())
            return name.TrimEnd('\\');
        if (name == "/" || name == IoPath.DirectorySeparatorChar.ToString())
            return "/";
        return name.TrimEnd('/');
    }

    private static StackPanel BuildDriveContent(DriveItem item, bool selected)
    {
        var fg = selected ? DriveSelectedFg : DriveNormalFg;
        // Show friendly name first (e.g. "adata · 477 GB"), never bury it under a long path
        string text = item.ShortLabel;
        if (text.Length > 32)
            text = text[..32] + "…";
        return new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children =
            {
                new TextBlock
                {
                    Text = "▣",
                    FontSize = 12,
                    Foreground = selected
                        ? new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6))
                        : DriveNormalFg,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = text,
                    FontSize = 12,
                    FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
                    Foreground = fg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
            }
        };
    }

    private void DriveItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DriveItem item)
            SelectDrive(item);
    }

    private void SelectDrive(DriveItem item)
    {
        _selectedDrive = item;

        foreach (var (btn, di) in _driveButtons)
        {
            bool sel = ReferenceEquals(di, item);
            btn.Classes.Set("selected", sel);
            btn.Background = sel ? DriveSelectedBg : Brushes.Transparent;
            btn.Content = BuildDriveContent(di, sel);
        }

        try
        {
            var det = DriveInfoService.GetDetails(item.Root);
            ApplyDriveInfo(det);
        }
        catch (Exception ex)
        {
            HeaderSub.Text = ex.Message;
        }
    }

    private void ApplyDriveInfo(DriveDetails d)
    {
        string letter = FormatRoot(d.Root);
        string label = string.IsNullOrWhiteSpace(d.VolumeLabel)
            ? FriendlyLabelFromRoot(d.Root)
            : d.VolumeLabel;
        string model = string.IsNullOrWhiteSpace(d.Model) ? "" : d.Model!;

        // Big title: volume name (adata), not a clipped path
        DriveLetterBig.Text = label.Length > 18 ? label[..18] + "…" : label;
        HeaderSub.Text = string.IsNullOrEmpty(model)
            ? letter
            : $"{letter} · {model}";

        InfoModel.Text = string.IsNullOrWhiteSpace(d.Model) ? "—" : d.Model!;
        InfoInterface.Text = string.IsNullOrWhiteSpace(d.InterfaceType) ? "—" : d.InterfaceType!;
        InfoSerial.Text = string.IsNullOrWhiteSpace(d.Serial) ? "—" : d.Serial!;
        InfoFs.Text = string.IsNullOrWhiteSpace(d.DriveFormat) ? "—" : d.DriveFormat;
        InfoMedia.Text = string.IsNullOrWhiteSpace(d.MediaType) ? d.DriveType : d.MediaType!;

        if (d.TotalSize > 0)
        {
            double freePct = (double)d.FreeSpace / d.TotalSize;
            InfoCapacity.Text =
                $"{FormatBytes(d.FreeSpace)} 可用 / {FormatBytes(d.TotalSize)}  （{freePct * 100:F0}%）";
            double trackW = CapacityTrack.Bounds.Width > 1 ? CapacityTrack.Bounds.Width : 200;
            CapacityBar.Width = Math.Max(4, freePct * trackW);
            CapacityBar.Background = freePct < 0.1
                ? (IBrush)this.FindResource("DangerColor")!
                : freePct < 0.25
                    ? (IBrush)this.FindResource("WarnColor")!
                    : (IBrush)this.FindResource("Accent")!;
        }
        else
        {
            InfoCapacity.Text = "—";
            CapacityBar.Width = 0;
        }
    }

    private void ClearDriveInfo()
    {
        DriveLetterBig.Text = "—";
        HeaderSub.Text = "無可用磁碟區";
        InfoModel.Text = InfoInterface.Text = InfoSerial.Text = InfoFs.Text = InfoMedia.Text = "—";
        InfoCapacity.Text = "—";
        CapacityBar.Width = 0;
    }

    private void RefreshButton_Click(object? sender, RoutedEventArgs e) => RefreshDrives();

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string page)
            ShowPage(page);
    }

    private void ShowPage(string page)
    {
        _currentPage = page;
        PageOverview.IsVisible = page == "Overview";
        PageBenchmark.IsVisible = page == "Benchmark";
        PageQuick.IsVisible = page == "Quick";
        PageSettings.IsVisible = page == "Settings";

        SetNavActive(NavOverview, page == "Overview");
        SetNavActive(NavBenchmark, page == "Benchmark");
        SetNavActive(NavQuick, page == "Quick");
        SetNavActive(NavSettings, page == "Settings");

        HeaderTitle.Text = page switch
        {
            "Benchmark" => "傳輸曲線測試",
            "Quick" => "Quick Test",
            "Settings" => "測試設定",
            _ => "效能總覽"
        };

        if (_selectedDrive != null)
        {
            try
            {
                var det = DriveInfoService.GetDetails(_selectedDrive.Root);
                ApplyDriveInfo(det);
            }
            catch { /* keep previous */ }
        }

        DrawAllCharts();
    }

    private static void SetNavActive(Button btn, bool active) => btn.Classes.Set("active", active);

    private async void StartButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedDrive is null)
        {
            await Dialogs.ShowInfoAsync(this, "SSDMark", "請先選擇要測試的磁碟區。");
            return;
        }

        long mb = TagLong(SizeCombo, 1024);
        int block = TagInt(BlockCombo, 65536);
        int samples = TagInt(SampleCombo, 200);

        var config = new BenchmarkConfig
        {
            DriveRoot = _selectedDrive.Root,
            TestSizeBytes = mb * 1024L * 1024L,
            BlockSize = block,
            SampleCount = samples,
            DirectIo = DirectIoCheck.IsChecked == true,
            MeasureWrite = WriteCheck.IsChecked == true,
            AccessTimeSamples = 100
        };

        if (IsSystemVolume(_selectedDrive.Root))
        {
            bool ok = await Dialogs.ShowYesNoAsync(this, "SSDMark",
                "即將測試系統碟。其他磁碟活動可能影響結果，是否繼續？");
            if (!ok) return;
        }

        _liveSamples.Clear();
        _lastResult = null;
        _yMax = 100;
        ClearStats();
        DrawAllCharts();
        ShowPage("Benchmark");

        SetRunning(true);
        _cts = new CancellationTokenSource();
        SetStatus("開始傳輸曲線測試…", true);
        ProgressBar.Value = 0;

        try
        {
            var result = await _engine.RunAsync(config, _cts.Token);
            _lastResult = result;

            if (result.Drive != null)
                ApplyDriveInfo(result.Drive);

            if (!string.IsNullOrEmpty(result.Error) && result.Error != "Cancelled")
            {
                SetStatus("錯誤: " + result.Error, false);
                await Dialogs.ShowErrorAsync(this, "SSDMark — 錯誤", result.Error);
            }
            else if (result.Error == "Cancelled")
            {
                SetStatus("已取消", false);
                ApplyResults(result);
            }
            else
            {
                ApplyResults(result);
                SetStatus(
                    $"完成 · {result.Elapsed.TotalSeconds:F1}s · avg {result.AvgReadMBps:F0} MB/s · access {result.AccessTimeMs:F2} ms",
                    false);
                ExportButton.IsEnabled = true;
                ShowPage("Overview");
            }
        }
        catch (Exception ex)
        {
            SetStatus("失敗", false);
            await Dialogs.ShowErrorAsync(this, "SSDMark — 錯誤", ex.Message);
        }
        finally
        {
            SetRunning(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static bool IsSystemVolume(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            string? sys = IoPath.GetPathRoot(Environment.SystemDirectory);
            return string.Equals(sys, root, StringComparison.OrdinalIgnoreCase);
        }
        // macOS system volume is typically /
        string n = root.TrimEnd('/');
        return n.Length == 0 || n == "/";
    }

    private void StopButton_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _quickCts?.Cancel();
        SetStatus("取消中…", true);
        StopButton.IsEnabled = false;
    }

    private async void ExportButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastResult is null && _quickResults is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "匯出報告",
            SuggestedFileName = $"SSDMark_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
            FileTypeChoices =
            [
                new FilePickerFileType("文字檔") { Patterns = ["*.txt"] },
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
            ]
        });
        if (file is null) return;

        string path = file.Path.LocalPath;
        bool csv = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        string content;
        if (_lastResult != null)
            content = csv ? ToCsv(_lastResult) : ToReport(_lastResult);
        else
            content = ToQuickReport(_quickResults!);

        await File.WriteAllTextAsync(path, content, Encoding.UTF8);
        SetStatus("已匯出: " + IoPath.GetFileName(path), false);
    }

    private void OnProgress(string stage, double percent, TransferSample? sample, double? accessMs, double? burst)
    {
        Dispatcher.UIThread.Post(() =>
        {
            SetStatus(stage, true);
            ProgressBar.Value = percent;

            if (sample != null)
            {
                var existing = _liveSamples.FirstOrDefault(s => Math.Abs(s.Position - sample.Position) < 1e-9);
                if (existing != null)
                {
                    if (sample.ReadMBps > 0) existing.ReadMBps = sample.ReadMBps;
                    if (sample.WriteMBps > 0) existing.WriteMBps = sample.WriteMBps;
                }
                else
                {
                    _liveSamples.Add(new TransferSample
                    {
                        Position = sample.Position,
                        ReadMBps = sample.ReadMBps,
                        WriteMBps = sample.WriteMBps
                    });
                }

                double localMax = _liveSamples.Max(s => Math.Max(s.ReadMBps, s.WriteMBps));
                _yMax = Math.Max(50, localMax * 1.15);
                DrawAllCharts();

                var reads = _liveSamples.Where(s => s.ReadMBps > 0).Select(s => s.ReadMBps).ToList();
                if (reads.Count > 0)
                {
                    MinText.Text = reads.Min().ToString("F1");
                    MaxText.Text = reads.Max().ToString("F1");
                    AvgText.Text = reads.Average().ToString("F1");
                    MinReadText.Text = reads.Min().ToString("F0");
                    AvgReadText.Text = reads.Average().ToString("F0");
                    UpdateGauges(reads.Max(),
                        _liveSamples.Where(s => s.WriteMBps > 0).Select(s => s.WriteMBps).DefaultIfEmpty(0).Max());
                }
            }

            if (burst is > 0)
            {
                BurstText.Text = burst.Value.ToString("F0");
                BurstTextBench.Text = burst.Value.ToString("F1");
            }
            if (accessMs is > 0)
            {
                AccessText.Text = accessMs.Value.ToString("F2");
                AccessTextBench.Text = accessMs.Value.ToString("F2");
            }
        });
    }

    private void ApplyResults(BenchmarkResult r)
    {
        _liveSamples.Clear();
        _liveSamples.AddRange(r.Samples);
        double max = r.Samples.Count == 0 ? 100 :
            r.Samples.Max(s => Math.Max(s.ReadMBps, s.WriteMBps));
        _yMax = Math.Max(50, max * 1.15);
        DrawAllCharts();

        if (r.Samples.Any(s => s.ReadMBps > 0))
        {
            MinText.Text = r.MinReadMBps.ToString("F1");
            MaxText.Text = r.MaxReadMBps.ToString("F1");
            AvgText.Text = r.AvgReadMBps.ToString("F1");
            MinReadText.Text = r.MinReadMBps.ToString("F0");
            AvgReadText.Text = r.AvgReadMBps.ToString("F0");
        }

        if (r.AccessTimeMs > 0)
        {
            AccessText.Text = r.AccessTimeMs.ToString("F2");
            AccessTextBench.Text = r.AccessTimeMs.ToString("F2");
        }
        if (r.BurstMBps > 0)
        {
            BurstText.Text = r.BurstMBps.ToString("F0");
            BurstTextBench.Text = r.BurstMBps.ToString("F1");
        }

        ElapsedText.Text = r.Elapsed.TotalSeconds.ToString("F1");

        double maxWrite = r.MeasuredWrite ? r.MaxWriteMBps
            : r.Samples.Where(s => s.WriteMBps > 0).Select(s => s.WriteMBps).DefaultIfEmpty(0).Max();
        UpdateGauges(r.MaxReadMBps, maxWrite);

        ReadAvgBadge.Text = $"平均：{r.AvgReadMBps:F0} MB/s";
        if (r.MeasuredWrite)
            WriteAvgBadge.Text = $"平均：{r.AvgWriteMBps:F0} MB/s";
    }

    private void UpdateGauges(double maxRead, double maxWrite)
    {
        double scale = NiceScale(Math.Max(maxRead, maxWrite));
        if (maxRead > 0) ReadGauge.SetValue(maxRead, scale);
        if (maxWrite > 0) WriteGauge.SetValue(maxWrite, scale);
        if (maxRead > 0 || maxWrite > 0)
            GaugeHint.Text = "來源：最近一次測試的峰值讀寫速度";
    }

    private static double NiceScale(double peak)
    {
        if (peak <= 0) return 8000;
        double[] steps = [500, 1000, 2000, 4000, 5000, 6000, 8000, 10000, 12000, 14000];
        double need = peak * 1.1;
        foreach (var s in steps)
            if (s >= need) return s;
        return Math.Ceiling(need / 1000) * 1000;
    }

    private void ClearStats()
    {
        MinText.Text = MaxText.Text = AvgText.Text = AccessTextBench.Text = BurstTextBench.Text = "—";
        MinReadText.Text = AvgReadText.Text = AccessText.Text = BurstText.Text = ElapsedText.Text = "—";
        ReadAvgBadge.Text = "平均：— MB/s";
        WriteAvgBadge.Text = "平均：— MB/s";
        ReadGauge.Clear();
        WriteGauge.Clear();
        GaugeHint.Text = "執行 Quick Test 或傳輸曲線測試後顯示峰值";
    }

    private void DrawAllCharts()
    {
        DrawCombinedChart(ChartCanvas);
        DrawSeriesOnly(ReadChartCanvas, s => s.ReadMBps,
            (IBrush)this.FindResource("ReadLine")!, (IBrush)this.FindResource("ReadFill")!, true);
        DrawSeriesOnly(WriteChartCanvas, s => s.WriteMBps,
            (IBrush)this.FindResource("WriteLine")!, (IBrush)this.FindResource("WriteFill")!, true);
    }

    private void DrawCombinedChart(Canvas canvas)
    {
        canvas.Children.Clear();
        double w = canvas.Bounds.Width;
        double h = canvas.Bounds.Height;
        if (w < 10 || h < 10) return;

        DrawGrid(canvas, w, h, _yMax);
        if (_liveSamples.Count == 0) return;
        var ordered = _liveSamples.OrderBy(s => s.Position).ToList();

        DrawPolyline(canvas, ordered, s => s.ReadMBps, w, h, _yMax,
            (IBrush)this.FindResource("ReadLine")!, (IBrush)this.FindResource("ReadFill")!, true);

        if (ordered.Any(s => s.WriteMBps > 0))
            DrawPolyline(canvas, ordered, s => s.WriteMBps, w, h, _yMax,
                (IBrush)this.FindResource("WriteLine")!, null, false);
    }

    private void DrawSeriesOnly(Canvas canvas, Func<TransferSample, double> getter,
        IBrush line, IBrush? fill, bool doFill)
    {
        canvas.Children.Clear();
        double w = canvas.Bounds.Width;
        double h = canvas.Bounds.Height;
        if (w < 10 || h < 10) return;

        double yMax = Math.Max(_yMax, 1);
        DrawGrid(canvas, w, h, yMax);
        if (_liveSamples.Count == 0) return;
        var ordered = _liveSamples.OrderBy(s => s.Position).ToList();
        DrawPolyline(canvas, ordered, getter, w, h, yMax, line, fill, doFill);
    }

    private void DrawGrid(Canvas canvas, double w, double h, double yMax)
    {
        var gridBrush = (IBrush)this.FindResource("GridLine")!;
        var labelBrush = (IBrush)this.FindResource("MutedDim")!;
        int gridLines = 4;
        for (int i = 0; i <= gridLines; i++)
        {
            double y = h * i / gridLines;
            canvas.Children.Add(new Line
            {
                StartPoint = new Point(0, y),
                EndPoint = new Point(w, y),
                Stroke = gridBrush,
                StrokeThickness = 1
            });
            double val = yMax * (1 - i / (double)gridLines);
            var tb = new TextBlock
            {
                Text = val.ToString("F0", CultureInfo.InvariantCulture),
                FontSize = 10,
                Foreground = labelBrush
            };
            Canvas.SetLeft(tb, -36);
            Canvas.SetTop(tb, y - 7);
            canvas.Children.Add(tb);
        }
    }

    private static void DrawPolyline(
        Canvas canvas,
        List<TransferSample> ordered,
        Func<TransferSample, double> getter,
        double w, double h, double yMax,
        IBrush lineBrush, IBrush? fillBrush, bool fill)
    {
        var pts = new List<Point>();
        foreach (var s in ordered)
        {
            double v = getter(s);
            if (v <= 0 && !fill) continue;
            double x = s.Position * w;
            double y = h - (v / yMax) * h;
            y = Math.Clamp(y, 0, h);
            pts.Add(new Point(x, y));
        }
        if (pts.Count < 2) return;

        if (fill && fillBrush != null)
        {
            var area = new List<Point>(pts)
            {
                new Point(pts[^1].X, h),
                new Point(pts[0].X, h)
            };
            canvas.Children.Add(new Polygon
            {
                Points = new Points(area),
                Fill = fillBrush,
                StrokeThickness = 0
            });
        }

        canvas.Children.Add(new Polyline
        {
            Points = new Points(pts),
            Stroke = lineBrush,
            StrokeThickness = 2,
            StrokeJoin = PenLineJoin.Round
        });
    }

    private void InitQuickRows()
    {
        var rows = new[]
        {
            (Row_Seq1M_Q8T1, "SEQ1M Q8T1", "Sequential 1M · Q8 · T1"),
            (Row_Seq1M_Q1T1, "SEQ1M Q1T1", "Sequential 1M · Q1 · T1"),
            (Row_Rnd4K_Q32T16, "RND4K Q32T16", "Random 4K · Q32 · T16"),
            (Row_Rnd4K_Q1T1, "RND4K Q1T1", "Random 4K · Q1 · T1"),
        };
        for (int i = 0; i < rows.Length; i++)
        {
            var (ctrl, name, hint) = rows[i];
            ctrl.TestName = name;
            ctrl.Hint = hint;
            ctrl.SetAlternate(i % 2 == 1);
            ctrl.Clear();
        }
    }

    private TestRowControl RowForIndex(int i) => i switch
    {
        0 => Row_Seq1M_Q8T1,
        1 => Row_Seq1M_Q1T1,
        2 => Row_Rnd4K_Q32T16,
        _ => Row_Rnd4K_Q1T1
    };

    private async void StartQuickButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedDrive is null)
        {
            await Dialogs.ShowInfoAsync(this, "SSDMark", "請先選擇要測試的磁碟區。");
            return;
        }

        for (int i = 0; i < 4; i++) RowForIndex(i).Clear();
        ShowPage("Quick");

        var config = new BenchmarkConfig
        {
            DriveRoot = _selectedDrive.Root,
            TestSizeBytes = 512L * 1024 * 1024,
            BlockSize = 65536,
            DirectIo = DirectIoCheck.IsChecked == true,
        };

        SetRunning(true);
        _quickCts = new CancellationTokenSource();
        SetStatus("Quick Test 開始…", true);
        ProgressBar.Value = 0;

        try
        {
            var results = await _quickEngine.RunAsync(config, _quickCts.Token);
            _quickResults = results;

            double maxMBps = results.Count > 0
                ? results.Max(r => Math.Max(r.ReadMBps, r.WriteMBps))
                : 100;

            for (int i = 0; i < results.Count; i++)
            {
                var r = results[i];
                var row = RowForIndex(i);
                row.SetValues(r.ReadMBps, r.WriteMBps,
                    r.ReadIops, r.WriteIops,
                    r.ReadLatencyUs, r.WriteLatencyUs,
                    maxMBps, _currentUnit);
            }

            var peak = results.FirstOrDefault(r => r.Name.StartsWith("SEQ1M Q8", StringComparison.OrdinalIgnoreCase))
                       ?? results.OrderByDescending(r => Math.Max(r.ReadMBps, r.WriteMBps)).FirstOrDefault();
            if (peak != null)
                UpdateGauges(peak.ReadMBps, peak.WriteMBps);

            ExportButton.IsEnabled = true;
            SetStatus("Quick Test 完成", false);
            ShowPage("Overview");
        }
        catch (OperationCanceledException)
        {
            SetStatus("已取消", false);
        }
        catch (Exception ex)
        {
            SetStatus("失敗", false);
            await Dialogs.ShowErrorAsync(this, "SSDMark — Quick Test 錯誤", ex.Message);
        }
        finally
        {
            SetRunning(false);
            _quickCts?.Dispose();
            _quickCts = null;
        }
    }

    private void OnQuickProgress(string stage, double percent, QuickTestEngine.QuickTestResult? r)
    {
        Dispatcher.UIThread.Post(() =>
        {
            SetStatus(stage, true);
            ProgressBar.Value = percent;

            if (r != null)
            {
                for (int i = 0; i < 4; i++)
                {
                    var row = RowForIndex(i);
                    if (row.TestName == r.Name)
                    {
                        double maxSoFar = Math.Max(r.ReadMBps, r.WriteMBps);
                        row.SetValues(r.ReadMBps, r.WriteMBps,
                            r.ReadIops, r.WriteIops,
                            r.ReadLatencyUs, r.WriteLatencyUs,
                            Math.Max(maxSoFar, 100), _currentUnit);

                        if (r.Name.StartsWith("SEQ1M Q8", StringComparison.OrdinalIgnoreCase))
                            UpdateGauges(r.ReadMBps, r.WriteMBps);
                        break;
                    }
                }
            }
        });
    }

    private void UnitRadio_Changed(object? sender, RoutedEventArgs e)
    {
        if (UnitGBps == null) return;
        _currentUnit = UnitGBps.IsChecked == true ? TestRowControl.DisplayUnit.GBps
                     : UnitIOPS.IsChecked == true ? TestRowControl.DisplayUnit.IOPS
                     : UnitUs.IsChecked == true ? TestRowControl.DisplayUnit.Us
                     : TestRowControl.DisplayUnit.MBps;

        if (_quickResults == null) return;
        double maxMBps = _quickResults.Count > 0
            ? _quickResults.Max(r => Math.Max(r.ReadMBps, r.WriteMBps))
            : 100;
        for (int i = 0; i < _quickResults.Count; i++)
            RowForIndex(i).ApplyUnit(_currentUnit, maxMBps);
    }

    private void SetRunning(bool running)
    {
        StartButton.IsEnabled = !running;
        StartQuickButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
        RefreshButton.IsEnabled = !running;
        SizeCombo.IsEnabled = !running;
        BlockCombo.IsEnabled = !running;
        SampleCombo.IsEnabled = !running;
        DirectIoCheck.IsEnabled = !running;
        WriteCheck.IsEnabled = !running;
        foreach (var btn in _driveButtons.Keys)
            btn.IsEnabled = !running;
        if (running) ExportButton.IsEnabled = false;
    }

    private void SetStatus(string text, bool active)
    {
        StatusText.Text = text;
        SidebarStatus.Text = active ? "測試中…" : (text.Length > 24 ? text[..24] + "…" : text);
        SidebarHint.Text = active ? "請稍候" : "選擇磁碟區開始測試";
        StatusDot.Fill = active
            ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
            : new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    }

    private static int TagInt(ComboBox box, int fallback)
    {
        if (box.SelectedItem is ComboBoxItem item && item.Tag is string s && int.TryParse(s, out int v))
            return v;
        return fallback;
    }

    private static long TagLong(ComboBox box, long fallback)
    {
        if (box.SelectedItem is ComboBoxItem item && item.Tag is string s && long.TryParse(s, out long v))
            return v;
        return fallback;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return $"{v:0.##} {units[u]}";
    }

    private static string ToReport(BenchmarkResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SSDMark — Benchmark Report");
        sb.AppendLine("=================================");
        if (r.Drive != null)
        {
            sb.AppendLine($"Drive:       {r.Drive.Root} {r.Drive.VolumeLabel}");
            sb.AppendLine($"Model:       {r.Drive.Model ?? "n/a"}");
            sb.AppendLine($"Capacity:    {FormatBytes(r.Drive.TotalSize)}");
            sb.AppendLine($"Interface:   {r.Drive.InterfaceType ?? "n/a"}");
        }
        sb.AppendLine($"Test size:   {r.TestSizeBytes / (1024 * 1024)} MB");
        sb.AppendLine($"Elapsed:     {r.Elapsed}");
        sb.AppendLine($"Date:        {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine($"Max Read:    {r.MaxReadMBps:F2} MB/s");
        sb.AppendLine($"Min Read:    {r.MinReadMBps:F2} MB/s");
        sb.AppendLine($"Avg Read:    {r.AvgReadMBps:F2} MB/s");
        sb.AppendLine($"Access time: {r.AccessTimeMs:F3} ms");
        sb.AppendLine($"Burst rate:  {r.BurstMBps:F2} MB/s");
        if (r.MeasuredWrite)
        {
            sb.AppendLine($"Max Write:   {r.MaxWriteMBps:F2} MB/s");
            sb.AppendLine($"Min Write:   {r.MinWriteMBps:F2} MB/s");
            sb.AppendLine($"Avg Write:   {r.AvgWriteMBps:F2} MB/s");
        }
        sb.AppendLine();
        sb.AppendLine("Position%,Read_MBps,Write_MBps");
        foreach (var s in r.Samples)
            sb.AppendLine($"{s.Position * 100:F2},{s.ReadMBps:F2},{s.WriteMBps:F2}");
        return sb.ToString();
    }

    private static string ToCsv(BenchmarkResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("PositionPct,Read_MBps,Write_MBps");
        foreach (var s in r.Samples)
            sb.AppendLine($"{s.Position * 100:F4},{s.ReadMBps:F2},{s.WriteMBps:F2}");
        sb.AppendLine();
        sb.AppendLine($"MinRead,{r.MinReadMBps:F2}");
        sb.AppendLine($"MaxRead,{r.MaxReadMBps:F2}");
        sb.AppendLine($"AvgRead,{r.AvgReadMBps:F2}");
        sb.AppendLine($"AccessTimeMs,{r.AccessTimeMs:F3}");
        sb.AppendLine($"BurstMBps,{r.BurstMBps:F2}");
        return sb.ToString();
    }

    private static string ToQuickReport(List<QuickTestEngine.QuickTestResult> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SSDMark — Quick Test Report");
        sb.AppendLine("=================================");
        sb.AppendLine($"Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine("Test,Read_MBps,Write_MBps,Read_IOPS,Write_IOPS");
        foreach (var r in results)
            sb.AppendLine($"{r.Name},{r.ReadMBps:F2},{r.WriteMBps:F2},{r.ReadIops:F0},{r.WriteIops:F0}");
        return sb.ToString();
    }

    private sealed class DriveItem
    {
        public string Root { get; init; } = "";
        public string Display { get; init; } = "";
        public string ShortLabel { get; init; } = "";
        public DriveInfo Info { get; init; } = null!;
        public override string ToString() => Display;
    }
}
