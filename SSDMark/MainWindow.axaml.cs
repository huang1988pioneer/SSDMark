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
using QuickResult = SSDMark.Benchmark.QuickTestEngine.QuickTestResult;
using IoPath = System.IO.Path;

namespace SSDMark;

public partial class MainWindow : Window
{
    private CancellationTokenSource? _cts;
    private readonly Func<List<DriveDetails>> _loadDrives;
    private readonly Func<BenchmarkConfig, CancellationToken, Task<BenchmarkResult>> _runCurve;
    private readonly Func<BenchmarkConfig, CancellationToken, Task<List<QuickResult>>> _runQuick;
    private readonly List<TransferSample> _liveSamples = new();
    private readonly List<QuickResult> _liveQuick = new();
    private double _yMax = 100;
    private TestRowControl.DisplayUnit _unit;
    private bool _loading;
    private bool _runningQuick;
    private bool _closingAfterTest;
    private bool QuickOverview => _cts != null ? _runningQuick : _selectedDrive?.QuickLatest == true;
    private DriveItem? _selectedDrive;
    private readonly Dictionary<Button, DriveItem> _driveButtons = new();
    private string _currentPage = "Overview";

    public MainWindow() : this(LoadDrives, new BenchmarkEngine(), new QuickTestEngine()) { }

    private MainWindow(Func<List<DriveDetails>> loadDrives, BenchmarkEngine engine, QuickTestEngine quick)
        : this(loadDrives, engine.RunAsync, quick.RunAsync)
    {
        engine.ProgressChanged += OnProgress;
        quick.ProgressChanged += OnQuickProgress;
    }

    internal MainWindow(Func<List<DriveDetails>> loadDrives,
        Func<BenchmarkConfig, CancellationToken, Task<BenchmarkResult>> runCurve,
        Func<BenchmarkConfig, CancellationToken, Task<List<QuickResult>>> runQuick)
    {
        InitializeComponent();
        _loadDrives = loadDrives;
        _runCurve = runCurve;
        _runQuick = runQuick;
        VersionLabel.Text = $"DISK BENCHMARK   /   {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Closing += (_, e) =>
        {
            if (_cts == null) return;
            // Keep the dispatcher alive until the engine has removed its temporary file.
            e.Cancel = true;
            _closingAfterTest = true;
            StopTest();
        };
        Opened += async (_, _) =>
        {
            ReadGauge.AccentBrush = (IBrush)this.FindResource("ReadColor")!;
            WriteGauge.AccentBrush = (IBrush)this.FindResource("WriteColor")!;
            InitQuickRows();
            await RefreshDrivesAsync();
        };
        SizeChanged += (_, _) => SizeOverview();
        ChartCanvas.SizeChanged += (_, _) =>
        {
            ResetCursor();
            DrawAllCharts();
        };
        ReadChartCanvas.SizeChanged += (_, _) => DrawAllCharts();
        WriteChartCanvas.SizeChanged += (_, _) => DrawAllCharts();
    }

    private static List<DriveDetails> LoadDrives()
    {
        var volumes = new List<DriveDetails>();
        foreach (var drive in DriveInfoService.ListBenchmarkVolumes())
        {
            try { volumes.Add(DriveInfoService.GetDetails(drive.Name)); }
            catch (IOException) { /* A volume may disappear during enumeration. */ }
            catch (UnauthorizedAccessException) { }
        }
        return volumes;
    }

    private async Task RefreshDrivesAsync()
    {
        if (_loading || _cts != null) return;
        _loading = true;
        UpdateActions();
        SetStatus("正在搜尋磁碟區…", false);
        var previous = _driveButtons.Values.ToList();
        var prevRoot = _selectedDrive?.Root;
        List<DriveDetails> volumes;
        try
        {
            volumes = await Task.Run(_loadDrives);
        }
        catch (Exception ex)
        {
            _loading = false;
            UpdateActions();
            SetStatus($"無法重新整理磁碟區 · {ex.Message}", false);
            return;
        }
        _loading = false;

        DriveListPanel.Children.Clear();
        _driveButtons.Clear();
        foreach (var d in volumes)
        {
            // A different disk can reuse the same mount point after reconnecting.
            var item = previous.FirstOrDefault(p => p.Matches(d)) ?? new DriveItem(d);
            item.Details = d;
            var btn = new Button { Classes = { "drive" }, Tag = item };
            ToolTip.SetTip(btn, $"{item.Label}  ·  {FormatRoot(d.Root)}");
            btn.Click += DriveItem_Click;
            _driveButtons[btn] = item;
            DriveListPanel.Children.Add(btn);
        }
        var drives = _driveButtons.Values.ToList();
        var pick = drives.FirstOrDefault(d => RootsEqual(d.Root, prevRoot))
                   ?? PreferDefaultDrive(drives) ?? drives.FirstOrDefault();
        SelectDrive(pick);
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
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static DriveItem? PreferDefaultDrive(List<DriveItem> drives)
    {
        // Prefer real external volumes under /Volumes (skip tiny disk images when possible)
        return drives
                   .Where(d => DriveInfoService.NormalizeRootKey(d.Root)
                       .StartsWith("/Volumes/", StringComparison.Ordinal))
                   .OrderByDescending(d => d.Details.TotalSize)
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

    private Control BuildDriveContent(DriveItem item, bool selected)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*") };
        grid.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M1 9L4 2H16L19 9V15H1Z M1 9H19 M4 12H6 M8 12H10"),
            Width = 20, Height = 18, StrokeThickness = 1.5,
            Stroke = (IBrush)this.FindResource(selected ? "Accent" : "Muted")!,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
        });
        var details = new StackPanel { Spacing = 4 };
        details.Children.Add(new TextBlock
        {
            Text = item.Label, FontSize = 13, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var d = item.Details;
        details.Children.Add(new TextBlock
        {
            Text = $"{FormatBytes(d.TotalSize)}  ·  {d.DriveFormat}",
            FontSize = 11, Foreground = (IBrush)this.FindResource("Muted")!,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(details, 1);
        grid.Children.Add(details);
        return grid;
    }

    private void DriveItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DriveItem item } && item != _selectedDrive)
            SelectDrive(item);
    }

    private void SelectDrive(DriveItem? item)
    {
        _selectedDrive = item;
        foreach (var (btn, drive) in _driveButtons)
        {
            btn.Classes.Set("selected", drive == item);
            btn.Content = BuildDriveContent(drive, drive == item);
        }
        if (item != null)
            ApplyDriveInfo(item.Details);
        else
            ClearDriveInfo();

        RestoreResults();
        SetStatus(item == null ? "找不到可測試的磁碟區，請連接磁碟後重新整理" :
            item.HasResults ? "已載入此磁碟區的測試結果" : "選擇下方測試，開始測量讀寫效能", false);
        ProgressBar.Value = item?.HasResults == true ? 100 : 0;
    }

    private void ApplyDriveInfo(DriveDetails d)
    {
        string letter = FormatRoot(d.Root);
        string label = string.IsNullOrWhiteSpace(d.VolumeLabel)
            ? FriendlyLabelFromRoot(d.Root)
            : d.VolumeLabel;
        string model = string.IsNullOrWhiteSpace(d.Model) ? "" : d.Model!;

        DriveLetterBig.Text = label;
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
            CapacityBar.Value = freePct;
            CapacityBar.Foreground = freePct < 0.1
                ? (IBrush)this.FindResource("DangerColor")!
                : freePct < 0.25
                    ? (IBrush)this.FindResource("WarnColor")!
                    : (IBrush)this.FindResource("Accent")!;
        }
        else
        {
            InfoCapacity.Text = "—";
            CapacityBar.Value = 0;
        }
    }

    private void ClearDriveInfo()
    {
        DriveLetterBig.Text = "—";
        HeaderSub.Text = "無可用磁碟區";
        InfoModel.Text = InfoInterface.Text = InfoSerial.Text = InfoFs.Text = InfoMedia.Text = "—";
        InfoCapacity.Text = "—";
        CapacityBar.Value = 0;
    }

    private async void RefreshButton_Click(object? sender, RoutedEventArgs e) => await RefreshDrivesAsync();

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string page)
            ShowPage(page);
    }

    private void SizeOverview()
    {
        double extra = Math.Max(0, Bounds.Height - 700);
        ReadGauge.Height = WriteGauge.Height = Math.Min(QuickOverview ? 168 : 216, 138 + extra * .3);
        ReadPlotFrame.Height = WritePlotFrame.Height = Math.Clamp(100 + extra * .55, 100, 360);
    }

    private void ShowPage(string page)
    {
        _currentPage = page;
        SizeOverview();
        PageOverview.IsVisible = page is "Overview" or "Quick";
        OverviewTop.IsVisible = page == "Overview";
        PageBenchmark.IsVisible = page == "Benchmark";
        PageQuick.IsVisible = page == "Quick" || (page == "Overview" && QuickOverview);
        ReadPlot.IsVisible = WritePlot.IsVisible = CurveStats.IsVisible = !QuickOverview;
        PageOverview.Offset = default;
        bool hasCurve = !QuickOverview && _liveSamples.Count > 0;
        DetailButton.Tag = hasCurve ? "Benchmark" : "Settings";
        DetailButton.Content = hasCurve ? "查看完整曲線  →" : "測試設定  →";
        ResetCursor();
        PageSettings.IsVisible = page == "Settings";

        SetNavActive(NavOverview, page == "Overview");
        SetNavActive(NavBenchmark, page == "Benchmark");
        SetNavActive(NavQuick, page == "Quick");
        SetNavActive(NavSettings, page == "Settings");

        HeaderTitle.Text = page switch
        {
            "Benchmark" => "傳輸曲線測試",
            "Quick" => "快速測試",
            "Settings" => "測試設定",
            _ => "效能總覽"
        };

        UpdateActions();
        DrawAllCharts();
    }

    private static void SetNavActive(Button btn, bool active) => btn.Classes.Set("active", active);

    private async void StartButton_Click(object? sender, RoutedEventArgs e) => await RunTestAsync(false);

    private async void StartQuickButton_Click(object? sender, RoutedEventArgs e) => await RunTestAsync(true);

    private async Task RunTestAsync(bool quick)
    {
        var drive = _selectedDrive;
        if (drive == null || _loading || _cts != null) return;
        var config = new BenchmarkConfig
        {
            DriveRoot = drive.Root,
            TestSizeBytes = (quick ? 512 : TagLong(SizeCombo, 1024)) * 1024L * 1024L,
            BlockSize = quick ? 65536 : TagInt(BlockCombo, 65536),
            SampleCount = TagInt(SampleCombo, 200),
            DirectIo = DirectIoCheck.IsChecked == true,
            MeasureWrite = !quick && WriteCheck.IsChecked == true,
            AccessTimeSamples = 100
        };
        if (IsSystemVolume(drive.Root) && !await Dialogs.ShowYesNoAsync(this, "SSDMark",
                $"將在系統磁碟區「{drive.Label}」建立 {FormatBytes(config.TestSizeBytes)} 的暫存檔。測試會讀寫磁碟，是否繼續？"))
            return;

        using var cts = new CancellationTokenSource();
        _cts = cts;
        _runningQuick = quick;
        ProgressBar.Value = 0;
        if (quick)
        {
            _liveQuick.Clear();
            DisplayQuickRows();
            ReadGauge.Clear();
            WriteGauge.Clear();
        }
        else
        {
            _liveSamples.Clear();
            _yMax = 100;
            ClearStats();
        }
        GaugeHint.Text = quick ? "快速測試進行中" : "傳輸曲線測試進行中";
        ShowPage(quick ? "Quick" : "Benchmark");
        SetStatus("準備測試檔…", true);

        try
        {
            if (quick)
            {
                var results = await _runQuick(config, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                drive.Quick = results;
            }
            else
            {
                var result = await _runCurve(config, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (result.Error == "Cancelled") throw new OperationCanceledException();
                if (!string.IsNullOrEmpty(result.Error)) throw new IOException(result.Error);
                drive.Curve = result;
            }
            drive.QuickLatest = quick;
            ProgressBar.Value = 100;
            SetStatus(quick ? "快速測試完成" : $"傳輸曲線測試完成 · {drive.Curve!.Samples.Count} 個取樣點", false);
            _currentPage = "Overview";
        }
        catch (OperationCanceledException)
        {
            ProgressBar.Value = 0;
            SetStatus("測試已取消", false);
        }
        catch (Exception ex)
        {
            ProgressBar.Value = 0;
            SetStatus("測試失敗", false);
            await Dialogs.ShowErrorAsync(this, "SSDMark — 測試失敗", ex.Message);
        }
        finally
        {
            _cts = null;
            if (_closingAfterTest) Dispatcher.UIThread.Post(Close);
            else RestoreResults();
        }
    }

    private void RestoreResults()
    {
        // Only completed runs are kept. Restore both tabs after cancellation or a drive change.
        _liveSamples.Clear();
        _liveQuick.Clear();
        _yMax = 100;
        ClearStats();
        if (_selectedDrive?.Curve is { } curve)
            ApplyResults(curve);
        if (_selectedDrive?.Quick is { } quick)
        {
            _liveQuick.AddRange(quick);
            if (QuickOverview)
            {
                UpdateGauges(quick.Max(r => r.ReadMBps), quick.Max(r => r.WriteMBps));
                GaugeHint.Text = "快速測試  ·  四個項目的最高讀取與寫入速度";
            }
        }
        DisplayQuickRows();
        ShowPage(_currentPage);
    }

    private static bool IsSystemVolume(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            string? sys = IoPath.GetPathRoot(Environment.SystemDirectory);
            return string.Equals(sys, root, StringComparison.OrdinalIgnoreCase);
        }
        string n = root.TrimEnd('/');
        return n.Length == 0 || n == "/System/Volumes/Data";
    }

    private void StopButton_Click(object? sender, RoutedEventArgs e) => StopTest();

    private void StopTest()
    {
        _cts?.Cancel();
        SetStatus("取消中…", true);
        StopButton.IsEnabled = false;
    }

    private bool ExportQuick => _currentPage == "Quick" || (_currentPage == "Overview" && QuickOverview);

    private async void ExportButton_Click(object? sender, RoutedEventArgs e)
    {
        var drive = _selectedDrive;
        if (drive == null || !ExportButton.IsEnabled) return;
        bool quick = ExportQuick;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = quick ? "匯出快速測試" : "匯出傳輸曲線",
                SuggestedFileName = $"SSDMark_{(quick ? "Quick" : "Curve")}_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
                FileTypeChoices =
                [
                    new FilePickerFileType("文字檔") { Patterns = ["*.txt"] },
                    new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                ]
            });
            if (file is null) return;
            bool csv = file.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var content = quick ? ToQuickReport(drive.Quick!, csv)
                : csv ? ToCsv(drive.Curve!) : ToReport(drive.Curve!);
            await File.WriteAllTextAsync(file.Path.LocalPath, content, Encoding.UTF8);
            SetStatus("已匯出 " + file.Name, false);
        }
        catch (Exception ex)
        {
            await Dialogs.ShowErrorAsync(this, "SSDMark — 匯出失敗", ex.Message);
        }
    }

    private void OnProgress(string stage, double percent, TransferSample? sample, double? accessMs, double? burst)
    {
        var run = _cts;
        Dispatcher.UIThread.Post(() =>
        {
            if (run == null || run != _cts || run.IsCancellationRequested) return;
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
                _yMax = NiceScale(localMax);
                DrawAllCharts();

                var reads = _liveSamples.Where(s => s.ReadMBps > 0).Select(s => s.ReadMBps).ToList();
                if (reads.Count > 0)
                {
                    MinText.Text = reads.Min().ToString("F1");
                    MaxText.Text = reads.Max().ToString("F1");
                    AvgText.Text = reads.Average().ToString("F1");
                    MinReadText.Text = reads.Min().ToString("F0");
                    AvgReadText.Text = reads.Average().ToString("F0");
                    var writes = _liveSamples.Where(s => s.WriteMBps > 0).Select(s => s.WriteMBps).ToList();
                    UpdateGauges(reads.Max(), writes.Count > 0 ? writes.Max() : 0);
                    ReadAvgBadge.Text = $"平均：{reads.Average():F0} MB/s";
                    if (writes.Count > 0) WriteAvgBadge.Text = $"平均：{writes.Average():F0} MB/s";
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
        _yMax = NiceScale(max);
        GaugeHint.Text = $"傳輸曲線  ·  {FormatBytes(r.TestSizeBytes)}  ·  {r.Samples.Count} 個取樣點";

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
        ReadGauge.SetValue(maxRead, scale);
        WriteGauge.SetValue(maxWrite, scale);
    }

    private static double NiceScale(double peak)
    {
        if (peak <= 0) return 8000;
        double[] steps = [20, 50, 100, 200, 500, 1000, 2000, 4000, 5000, 6000, 8000, 10000, 12000, 14000];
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
        GaugeHint.Text = "讀寫效能";
    }

    private void DrawAllCharts()
    {
        if (PageBenchmark.IsVisible)
        {
            CurveEmpty.IsVisible = _liveSamples.Count == 0;
            DrawChart(ChartCanvas, read: true, write: true);
        }
        if (_currentPage != "Overview" || QuickOverview) return;

        ReadEmpty.IsVisible = _liveSamples.Count == 0;
        ReadEmpty.Text = "執行傳輸曲線測試後，這裡會顯示讀取速度。";
        WriteEmpty.IsVisible = !_liveSamples.Any(s => s.WriteMBps > 0);
        WriteEmpty.Text = _cts == null && _selectedDrive?.Curve is { MeasuredWrite: false }
            ? "本次未測量寫入速度。下次可在設定勾選「包含寫入曲線」。"
            : WriteCheck.IsChecked == true ? "等待寫入取樣" : "在測試設定勾選「包含寫入曲線」即可測量。";
        DrawChart(ReadChartCanvas, read: true, write: false);
        DrawChart(WriteChartCanvas, read: false, write: true);
    }

    private void DrawChart(Canvas canvas, bool read, bool write)
    {
        canvas.Children.Clear();
        double w = canvas.Bounds.Width, h = canvas.Bounds.Height;
        if (w < 10 || h < 10 || _liveSamples.Count == 0) return;
        bool hasWrite = write && _liveSamples.Any(s => s.WriteMBps > 0);
        if (!read && !hasWrite) return;

        DrawGrid(canvas, w, h, _yMax);
        if (read)
            DrawPolyline(canvas, _liveSamples, s => s.ReadMBps, w, h, _yMax,
                (IBrush)this.FindResource("ReadLine")!, (IBrush)this.FindResource("ReadFill")!);
        if (hasWrite)
            DrawPolyline(canvas, _liveSamples, s => s.WriteMBps, w, h, _yMax,
                (IBrush)this.FindResource("WriteLine")!, read ? null : (IBrush)this.FindResource("WriteFill")!);
    }

    private void ResetCursor()
    {
        CursorLine.IsVisible = false;
        SampleLabel.Text = _liveSamples.Count == 0 ? "測試範圍位置" : "移動游標查看取樣點";
    }

    private void ChartPointerExited(object? sender, Avalonia.Input.PointerEventArgs e) => ResetCursor();

    private void ChartPointerMoved(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        if (_liveSamples.Count == 0 || ChartCanvas.Bounds.Width <= 0) return;
        double width = ChartCanvas.Bounds.Width;
        double position = e.GetPosition(ChartCanvas).X / width;
        var sample = _liveSamples.MinBy(s => Math.Abs(s.Position - position))!;
        CursorLine.Margin = new Thickness(width * sample.Position, 0, 0, 0);
        CursorLine.IsVisible = true;
        SampleLabel.Text = $"位置 {sample.Position * 100:F1}%    讀取 {sample.ReadMBps:N1} MB/s" +
            (sample.WriteMBps > 0 ? $"    寫入 {sample.WriteMBps:N1} MB/s" : "");
    }

    private void DrawGrid(Canvas canvas, double w, double h, double yMax)
    {
        var gridBrush = (IBrush)this.FindResource("GridLine")!;
        var labelBrush = (IBrush)this.FindResource("MutedDim")!;
        if (canvas != ChartCanvas)
        {
            for (int i = 0; i <= 4; i++)
            {
                var label = new TextBlock
                {
                    Text = $"{25 * i}%", Foreground = labelBrush, FontSize = 10,
                    Width = 36, TextAlignment = TextAlignment.Center
                };
                Canvas.SetLeft(label, w * i / 4 - 18);
                Canvas.SetTop(label, h + 6);
                canvas.Children.Add(label);
            }
        }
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
        IBrush lineBrush, IBrush? fillBrush)
    {
        var pts = new List<Point>();
        foreach (var s in ordered)
        {
            double v = getter(s);
            if (v <= 0) continue;
            double x = s.Position * w;
            double y = h - (v / yMax) * h;
            y = Math.Clamp(y, 0, h);
            pts.Add(new Point(x, y));
        }
        if (pts.Count < 2) return;

        if (fillBrush != null)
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
        int index = 0;
        foreach (var row in QuickTestRows.Children.OfType<TestRowControl>())
        {
            var profile = QuickTestEngine.Profiles[index];
            row.Configure(profile.Name, profile.Hint, index % 2 == 1);
            index++;
        }
    }

    private void OnQuickProgress(string stage, double percent, QuickResult? result)
    {
        var run = _cts;
        Dispatcher.UIThread.Post(() =>
        {
            if (run == null || run != _cts || run.IsCancellationRequested) return;
            SetStatus(stage, true);
            ProgressBar.Value = percent;
            if (result == null) return;
            _liveQuick.Add(result);
            DisplayQuickRows();
            UpdateGauges(_liveQuick.Max(r => r.ReadMBps), _liveQuick.Max(r => r.WriteMBps));
        });
    }

    private void UnitRadio_Changed(object? sender, RoutedEventArgs e)
    {
        // Checked fires before the previously selected option is cleared.
        _unit = sender == UnitGBps ? TestRowControl.DisplayUnit.GBps
              : sender == UnitIOPS ? TestRowControl.DisplayUnit.IOPS
              : sender == UnitUs ? TestRowControl.DisplayUnit.Us
              : TestRowControl.DisplayUnit.MBps;
        if (UnitHint != null) DisplayQuickRows();
    }

    private void DisplayQuickRows()
    {
        UnitHint.Text = _unit == TestRowControl.DisplayUnit.Us ? "延遲越低越好" : "數值越高越好";
        foreach (var row in QuickTestRows.Children.OfType<TestRowControl>())
            row.Display(_liveQuick, _unit);
    }

    private void UpdateActions()
    {
        bool running = _cts != null;
        bool idle = !running && !_loading;
        StartButton.IsEnabled = StartQuickButton.IsEnabled = idle && _selectedDrive != null;
        StopButton.IsVisible = running;
        StopButton.IsEnabled = _cts?.IsCancellationRequested == false;
        RefreshButton.IsEnabled = DriveListPanel.IsEnabled = idle;
        PageSettings.IsEnabled = !running;
        ExportButton.IsEnabled = idle && _currentPage != "Settings" &&
            (ExportQuick ? _selectedDrive?.Quick != null : _selectedDrive?.Curve != null);
        ExportButton.Content = ExportButton.IsEnabled
            ? ExportQuick ? "匯出快速測試" : "匯出傳輸曲線"
            : "匯出報告";
    }

    private void SetStatus(string text, bool active)
    {
        StatusText.Text = text;
        ToolTip.SetTip(StatusText, text);
        SidebarStatus.Text = active ? "測試中" : _loading ? "搜尋中" : _selectedDrive == null ? "未連接" : "就緒";
        SidebarHint.Text = _selectedDrive?.Label ?? "請連接磁碟";
        StatusDot.Fill = (IBrush)this.FindResource(active || _loading ? "WarnColor" :
            _selectedDrive == null ? "Muted" : "Accent")!;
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
        {
            double? write = r.MeasuredWrite ? s.WriteMBps : null;
            sb.AppendLine(CultureInfo.InvariantCulture, $"{s.Position * 100:F2},{s.ReadMBps:F2},{write:F2}");
        }
        return sb.ToString();
    }

    internal static string ToCsv(BenchmarkResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("PositionPct,Read_MBps,Write_MBps");
        foreach (var s in r.Samples)
        {
            double? write = r.MeasuredWrite ? s.WriteMBps : null;
            sb.AppendLine(CultureInfo.InvariantCulture, $"{s.Position * 100:F4},{s.ReadMBps:F2},{write:F2}");
        }
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"MinRead,{r.MinReadMBps:F2}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"MaxRead,{r.MaxReadMBps:F2}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"AvgRead,{r.AvgReadMBps:F2}");
        if (r.MeasuredWrite)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"MinWrite,{r.MinWriteMBps:F2}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"MaxWrite,{r.MaxWriteMBps:F2}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"AvgWrite,{r.AvgWriteMBps:F2}");
        }
        sb.AppendLine(CultureInfo.InvariantCulture, $"AccessTimeMs,{r.AccessTimeMs:F3}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"BurstMBps,{r.BurstMBps:F2}");
        return sb.ToString();
    }

    internal static string ToQuickReport(List<QuickResult> results, bool csv)
    {
        var sb = new StringBuilder();
        if (!csv)
        {
            sb.AppendLine("SSDMark — Quick Test Report");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine();
        }
        sb.AppendLine("Test,Read_MBps,Write_MBps,Read_IOPS,Write_IOPS,Read_us,Write_us");
        foreach (var r in results)
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"{r.Name},{r.ReadMBps:F2},{r.WriteMBps:F2},{r.ReadIops:F0},{r.WriteIops:F0},{r.ReadLatencyUs:F2},{r.WriteLatencyUs:F2}");
        return sb.ToString();
    }

    private sealed class DriveItem(DriveDetails details)
    {
        public DriveDetails Details { get; set; } = details;
        public string Root => Details.Root;
        public string Label => string.IsNullOrWhiteSpace(Details.VolumeLabel) ? FriendlyLabelFromRoot(Root) : Details.VolumeLabel;
        public BenchmarkResult? Curve { get; set; }
        public List<QuickResult>? Quick { get; set; }
        public bool QuickLatest { get; set; }
        public bool HasResults => Curve != null || Quick != null;

        public bool Matches(DriveDetails other) =>
            RootsEqual(Root, other.Root) && Details.TotalSize == other.TotalSize &&
            Details.Serial == other.Serial && Details.Model == other.Model &&
            Details.VolumeLabel == other.VolumeLabel && Details.DriveFormat == other.DriveFormat;
    }
}
