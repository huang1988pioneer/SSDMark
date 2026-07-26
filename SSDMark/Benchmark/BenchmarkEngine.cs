using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SSDMark.Native;

namespace SSDMark.Benchmark;

/// <summary>
/// HD Tune–style engine: zone transfer-rate curve, access time, burst rate.
/// </summary>
public sealed class BenchmarkEngine
{
    /// <summary>
    /// stage, percent, latest sample (or null), accessTimeMs so far, burst so far
    /// </summary>
    public event Action<string, double, TransferSample?, double?, double?>? ProgressChanged;

    private CancellationToken _ct;

    public async Task<BenchmarkResult> RunAsync(
        BenchmarkConfig config,
        CancellationToken cancellationToken = default)
    {
        _ct = cancellationToken;
        var result = new BenchmarkResult
        {
            TestSizeBytes = config.TestSizeBytes,
            MeasuredWrite = config.MeasureWrite
        };

        var swTotal = Stopwatch.StartNew();
        string path = config.TestFilePath;

        try
        {
            result.Drive = DriveInfoService.GetDetails(config.DriveRoot);
            EnsureFreeSpace(config);

            int sector = (int)(result.Drive.BytesPerSector ?? 512);
            if (sector <= 0) sector = 512;
            int align = Math.Max(sector, 4096);
            int block = config.BlockSize;
            if (config.DirectIo)
                block = Math.Max(NativeIO.AlignUp(block, align), align);

            long testSize = config.TestSizeBytes;
            if (config.DirectIo)
                testSize = NativeIO.AlignUp(testSize, align);

            int samples = Math.Clamp(config.SampleCount, 20, 2000);
            // Each zone should be large enough for a stable speed sample
            long zoneBytes = Math.Max(block * 8L, testSize / samples);
            zoneBytes = NativeIO.AlignUp(zoneBytes, block);
            if (zoneBytes * samples > testSize)
            {
                samples = Math.Max(20, (int)(testSize / zoneBytes));
                if (samples < 10)
                {
                    zoneBytes = NativeIO.AlignUp(testSize / 50, block);
                    samples = Math.Max(10, (int)(testSize / zoneBytes));
                }
            }

            Report("準備測試檔…", 2, null, null, null);
            await Task.Run(() => CreateTestFile(path, testSize, block, align, config.DirectIo), _ct)
                .ConfigureAwait(false);

            // --- Sequential READ curve (HD Tune classic) ---
            Report("Transfer Rate (Read)…", 5, null, null, null);
            var readSamples = await Task.Run(
                () => MeasureTransferCurve(path, testSize, block, zoneBytes, samples, write: false, config.DirectIo, align,
                    (i, n, sample) =>
                    {
                        double p = 5 + 55.0 * (i + 1) / n;
                        var liveSample = new TransferSample
                        {
                            Position = sample.Position,
                            ReadMBps = sample.MBps
                        };
                        Report($"Read @ {sample.Position * 100:F1}%", p, liveSample, null, null);
                    }), _ct).ConfigureAwait(false);

            for (int i = 0; i < readSamples.Count; i++)
            {
                result.Samples.Add(new TransferSample
                {
                    Position = readSamples[i].Position,
                    ReadMBps = readSamples[i].MBps
                });
            }

            if (readSamples.Count > 0)
            {
                result.MinReadMBps = readSamples.Min(s => s.MBps);
                result.MaxReadMBps = readSamples.Max(s => s.MBps);
                result.AvgReadMBps = readSamples.Average(s => s.MBps);
                // Burst: peak of first ~5% of samples (outer / start of file)
                int burstN = Math.Max(1, readSamples.Count / 20);
                result.BurstMBps = readSamples.Take(burstN).Max(s => s.MBps);
            }

            // --- Optional WRITE curve ---
            if (config.MeasureWrite)
            {
                Report("Transfer Rate (Write)…", 60, null, null, result.BurstMBps);
                var writeSamples = await Task.Run(
                    () => MeasureTransferCurve(path, testSize, block, zoneBytes, samples, write: true, config.DirectIo, align,
                        (i, n, sample) =>
                        {
                            double p = 60 + 20.0 * (i + 1) / n;
                            var live = new TransferSample
                            {
                                Position = sample.Position,
                                WriteMBps = sample.MBps,
                                ReadMBps = i < result.Samples.Count ? result.Samples[i].ReadMBps : 0
                            };
                            Report($"Write @ {sample.Position * 100:F1}%", p, live, null, result.BurstMBps);
                        }), _ct).ConfigureAwait(false);

                for (int i = 0; i < writeSamples.Count && i < result.Samples.Count; i++)
                    result.Samples[i].WriteMBps = writeSamples[i].MBps;

                if (writeSamples.Count > 0)
                {
                    result.MinWriteMBps = writeSamples.Min(s => s.MBps);
                    result.MaxWriteMBps = writeSamples.Max(s => s.MBps);
                    result.AvgWriteMBps = writeSamples.Average(s => s.MBps);
                }
            }

            // --- Access time ---
            Report("Access Time…", 88, null, null, result.BurstMBps);
            result.AccessTimeMs = await Task.Run(
                () => MeasureAccessTime(path, testSize, block, align, config.AccessTimeSamples, config.DirectIo), _ct)
                .ConfigureAwait(false);

            Report("完成", 100, null, result.AccessTimeMs, result.BurstMBps);
        }
        catch (OperationCanceledException)
        {
            result.Error = "Cancelled";
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        finally
        {
            TryDelete(path);
            swTotal.Stop();
            result.Elapsed = swTotal.Elapsed;
        }

        return result;
    }

    private void Report(string stage, double percent, TransferSample? sample, double? accessMs, double? burst)
        => ProgressChanged?.Invoke(stage, percent, sample, accessMs, burst);

    private sealed class ZoneSpeed
    {
        public double Position { get; set; }
        public double MBps { get; set; }
    }

    private List<ZoneSpeed> MeasureTransferCurve(
        string path,
        long testSize,
        int blockSize,
        long zoneBytes,
        int sampleCount,
        bool write,
        bool directIo,
        int align,
        Action<int, int, ZoneSpeed> onSample)
    {
        var list = new List<ZoneSpeed>(sampleCount);

        if (directIo)
            MeasureCurveDirect(path, testSize, blockSize, zoneBytes, sampleCount, write, align, list, onSample);
        else
            MeasureCurveBuffered(path, testSize, blockSize, zoneBytes, sampleCount, write, list, onSample);

        return list;
    }

    private void MeasureCurveDirect(
        string path, long testSize, int blockSize, long zoneBytes, int sampleCount,
        bool write, int align, List<ZoneSpeed> list, Action<int, int, ZoneSpeed> onSample)
    {
        uint access = write ? NativeIO.GenericReadWrite : NativeIO.GenericRead;
        using var handle = Open(path, access, NativeIO.FileFlagSequentialScan);
        using var buf = new AlignedBuffer(blockSize, align);
        if (write) buf.FillRandom(new Random(11));

        for (int i = 0; i < sampleCount; i++)
        {
            _ct.ThrowIfCancellationRequested();
            long start = (long)(testSize * (i / (double)sampleCount));
            start = start / blockSize * blockSize;
            long end = Math.Min(start + zoneBytes, testSize);
            end = end / blockSize * blockSize;
            if (end <= start)
            {
                if (start + blockSize <= testSize) end = start + blockSize;
                else break;
            }

            // Warm one block
            NativeIO.Seek(handle, start);
            if (write)
                NativeIO.WriteFile(handle, buf.Pointer, (uint)blockSize, out _, IntPtr.Zero);
            else
                NativeIO.ReadFile(handle, buf.Pointer, (uint)blockSize, out _, IntPtr.Zero);

            NativeIO.Seek(handle, start);
            long bytes = 0;
            var sw = Stopwatch.StartNew();
            for (long off = start; off + blockSize <= end; off += blockSize)
            {
                if (_ct.IsCancellationRequested) break;
                NativeIO.Seek(handle, off);
                if (write)
                {
                    if (!NativeIO.WriteFile(handle, buf.Pointer, (uint)blockSize, out uint w, IntPtr.Zero))
                        throw new IOException($"Write failed (Win32 {Marshal.GetLastWin32Error()}).");
                    bytes += w;
                }
                else
                {
                    if (!NativeIO.ReadFile(handle, buf.Pointer, (uint)blockSize, out uint r, IntPtr.Zero))
                        throw new IOException($"Read failed (Win32 {Marshal.GetLastWin32Error()}).");
                    bytes += r;
                }
            }
            if (write) NativeIO.FlushFileBuffers(handle);
            sw.Stop();

            double mbps = bytes / (1024.0 * 1024.0) / Math.Max(sw.Elapsed.TotalSeconds, 1e-6);
            var z = new ZoneSpeed { Position = (i + 0.5) / sampleCount, MBps = mbps };
            list.Add(z);
            onSample(i, sampleCount, z);
        }
    }

    private void MeasureCurveBuffered(
        string path, long testSize, int blockSize, long zoneBytes, int sampleCount,
        bool write, List<ZoneSpeed> list, Action<int, int, ZoneSpeed> onSample)
    {
        var options = FileOptions.SequentialScan | (write ? FileOptions.WriteThrough : FileOptions.None);
        using var fs = new FileStream(path, FileMode.Open,
            write ? FileAccess.ReadWrite : FileAccess.Read,
            FileShare.Read, blockSize, options);
        byte[] buf = new byte[blockSize];
        if (write) Random.Shared.NextBytes(buf);

        for (int i = 0; i < sampleCount; i++)
        {
            _ct.ThrowIfCancellationRequested();
            long start = (long)(testSize * (i / (double)sampleCount));
            long end = Math.Min(start + zoneBytes, testSize);
            if (end <= start) break;

            fs.Seek(start, SeekOrigin.Begin);
            long bytes = 0;
            var sw = Stopwatch.StartNew();
            long remaining = end - start;
            while (remaining > 0)
            {
                if (_ct.IsCancellationRequested) break;
                int n = (int)Math.Min(blockSize, remaining);
                if (write)
                {
                    fs.Write(buf, 0, n);
                    bytes += n;
                }
                else
                {
                    int r = fs.Read(buf, 0, n);
                    if (r <= 0) break;
                    bytes += r;
                    n = r;
                }
                remaining -= n;
            }
            if (write) fs.Flush(true);
            sw.Stop();

            double mbps = bytes / (1024.0 * 1024.0) / Math.Max(sw.Elapsed.TotalSeconds, 1e-6);
            var z = new ZoneSpeed { Position = (i + 0.5) / sampleCount, MBps = mbps };
            list.Add(z);
            onSample(i, sampleCount, z);
        }
    }

    private double MeasureAccessTime(string path, long testSize, int blockSize, int align, int samples, bool directIo)
    {
        samples = Math.Clamp(samples, 20, 2000);
        long blocks = Math.Max(1, (testSize - blockSize) / blockSize);
        var rng = new Random(99);
        double totalMs = 0;

        if (directIo)
        {
            using var handle = Open(path, NativeIO.GenericRead, NativeIO.FileFlagRandomAccess);
            using var buf = new AlignedBuffer(blockSize, align);
            for (int i = 0; i < samples; i++)
            {
                _ct.ThrowIfCancellationRequested();
                long off = rng.NextInt64(0, blocks) * blockSize;
                NativeIO.Seek(handle, off);
                var sw = Stopwatch.StartNew();
                NativeIO.ReadFile(handle, buf.Pointer, (uint)blockSize, out _, IntPtr.Zero);
                sw.Stop();
                totalMs += sw.Elapsed.TotalMilliseconds;
            }
        }
        else
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                blockSize, FileOptions.RandomAccess);
            byte[] buf = new byte[blockSize];
            for (int i = 0; i < samples; i++)
            {
                _ct.ThrowIfCancellationRequested();
                long off = rng.NextInt64(0, blocks) * blockSize;
                var sw = Stopwatch.StartNew();
                fs.Seek(off, SeekOrigin.Begin);
                fs.Read(buf, 0, blockSize);
                sw.Stop();
                totalMs += sw.Elapsed.TotalMilliseconds;
            }
        }

        return totalMs / samples;
    }

    private static SafeFileHandle Open(string path, uint access, uint extra)
    {
        var h = NativeIO.CreateFile(
            path, access,
            NativeIO.FileShareRead | NativeIO.FileShareWrite,
            IntPtr.Zero, NativeIO.OpenExisting,
            NativeIO.FileAttributeNormal | NativeIO.UnbufferedFlags | extra,
            IntPtr.Zero);
        if (h.IsInvalid)
            throw new IOException($"CreateFile failed (Win32 {Marshal.GetLastWin32Error()}).");
        return h;
    }

    private void CreateTestFile(string path, long testSize, int blockSize, int align, bool directIo)
    {
        _ct.ThrowIfCancellationRequested();
        TryDelete(path);

        if (directIo)
        {
            using var handle = NativeIO.OpenUnbuffered(
                path, NativeIO.GenericReadWrite, NativeIO.CreateAlways, NativeIO.FileFlagSequentialScan);
            NativeIO.Seek(handle, testSize);
            if (!NativeIO.SetEndOfFile(handle))
                throw new IOException($"SetEndOfFile failed (Win32 {Marshal.GetLastWin32Error()}).");

            NativeIO.Seek(handle, 0);
            using var buf = new AlignedBuffer(blockSize, align);
            buf.FillRandom(new Random(3));
            long remaining = testSize;
            while (remaining > 0)
            {
                _ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(blockSize, remaining);
                if (n < blockSize) n = (int)(remaining / Math.Max(1, align / 512) * align); // keep aligned
                n = (int)Math.Min(blockSize, remaining);
                // ensure sector multiple
                int sector = align >= 4096 ? 4096 : align;
                if (n % sector != 0) n = n / sector * sector;
                if (n == 0) break;
                if (!NativeIO.WriteFile(handle, buf.Pointer, (uint)n, out uint w, IntPtr.Zero))
                    throw new IOException($"Prepare write failed (Win32 {Marshal.GetLastWin32Error()}).");
                remaining -= w;
            }
            NativeIO.FlushFileBuffers(handle);
        }
        else
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
                blockSize, FileOptions.SequentialScan | FileOptions.WriteThrough);
            fs.SetLength(testSize);
            byte[] buf = new byte[blockSize];
            Random.Shared.NextBytes(buf);
            long remaining = testSize;
            while (remaining > 0)
            {
                _ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(blockSize, remaining);
                fs.Write(buf, 0, n);
                remaining -= n;
            }
            fs.Flush(true);
        }
    }

    private static void EnsureFreeSpace(BenchmarkConfig config)
    {
        var di = new DriveInfo(config.DriveRoot);
        long need = config.TestSizeBytes + 64L * 1024 * 1024;
        if (di.AvailableFreeSpace < need)
        {
            throw new IOException(
                $"磁碟 {config.DriveRoot} 空間不足。" +
                $"需要約 {need / (1024 * 1024)} MB，目前可用 {di.AvailableFreeSpace / (1024 * 1024)} MB。");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch { /* ignore */ }
        }
    }
}
