using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SSDMark.Native;

namespace SSDMark.Benchmark;

/// <summary>
/// CrystalDiskMark–style quick test (SEQ / RND, Read + Write).
/// </summary>
public sealed class QuickTestEngine
{
    public sealed class QuickTestResult
    {
        public string Name { get; set; } = "";
        public string Hint { get; set; } = "";
        public double ReadMBps { get; set; }
        public double WriteMBps { get; set; }
        public double ReadIops { get; set; }
        public double WriteIops { get; set; }
        public double ReadLatencyUs { get; set; }
        public double WriteLatencyUs { get; set; }
    }

    public event Action<string, double, QuickTestResult?>? ProgressChanged;

    private CancellationToken _ct;

    public async Task<List<QuickTestResult>> RunAsync(
        BenchmarkConfig config,
        CancellationToken cancellationToken = default)
    {
        _ct = cancellationToken;
        var results = new List<QuickTestResult>();

        string volumeRoot = TestPathHelper.NormalizeRoot(config.DriveRoot);
        config.DriveRoot = volumeRoot;
        string path = TestPathHelper.GetTestFilePath(volumeRoot, "SSDMark_Quick_Test.tmp");
        long fileSize = Math.Min(512L * 1024 * 1024, config.TestSizeBytes);
        bool winDirect = config.DirectIo && NativeIO.SupportsWin32Unbuffered;

        int sector = 512;
        try
        {
            sector = (int)NativeIO.GetBytesPerSector(volumeRoot);
            if (sector <= 0) sector = 512;
        }
        catch { sector = 512; }
        int align = Math.Max(sector, 4096);
        if (fileSize % align != 0)
            fileSize = NativeIO.AlignUp(fileSize, align);

        try
        {
            if (!TestPathHelper.IsPathOnVolume(path, volumeRoot))
                throw new IOException(
                    $"測試檔不在選定磁碟上。\n選定：{volumeRoot}\n檔案：{path}");

            var di = new DriveInfo(volumeRoot);
            if (!di.IsReady)
                throw new IOException($"磁碟區 {volumeRoot} 尚未就緒。");
            if (di.AvailableFreeSpace < fileSize + 64L * 1024 * 1024)
                throw new IOException(
                    $"磁碟空間不足，需約 {fileSize / (1024 * 1024) + 64} MB。");

            Report($"Quick Test — 測試位置：{path}", 1, null);
            Report("Quick Test — 準備測試檔…", 2, null);
            await Task.Run(() => CreateFile(path, fileSize, 1024 * 1024, align, winDirect, config.DirectIo), _ct);

            var tests = new[]
            {
                ("SEQ1M Q8T1",   "Sequential 1M · Q8 · T1", 1024 * 1024, 8,  false),
                ("SEQ1M Q1T1",   "Sequential 1M · Q1 · T1", 1024 * 1024, 1,  false),
                ("RND4K Q32T16", "Random 4K · Q32 · T16",   4096,        32, true),
                ("RND4K Q1T1",   "Random 4K · Q1 · T1",     4096,        1,  true),
            };

            for (int t = 0; t < tests.Length; t++)
            {
                var (name, hint, blockSize, queueDepth, isRandom) = tests[t];
                double baseProgress = 5 + t * 23.0;

                Report($"{name} Read…", baseProgress + 2, null);
                var (readMB, readIOPS, readLatUs) = await Task.Run(
                    () => MeasureOne(path, fileSize, blockSize, align, queueDepth, isRandom,
                        write: false, winDirect, config.DirectIo), _ct);

                Report($"{name} Write…", baseProgress + 13, null);
                var (writeMB, writeIOPS, writeLatUs) = await Task.Run(
                    () => MeasureOne(path, fileSize, blockSize, align, queueDepth, isRandom,
                        write: true, winDirect, config.DirectIo), _ct);

                var r = new QuickTestResult
                {
                    Name = name,
                    Hint = hint,
                    ReadMBps = readMB,
                    WriteMBps = writeMB,
                    ReadIops = readIOPS,
                    WriteIops = writeIOPS,
                    ReadLatencyUs = readLatUs,
                    WriteLatencyUs = writeLatUs,
                };
                results.Add(r);
                Report($"{name} 完成", baseProgress + 22, r);
            }

            Report("Quick Test 完成", 100, null);
        }
        catch (OperationCanceledException) { throw; }
        finally
        {
            TryDelete(path);
        }

        return results;
    }

    private (double mbps, double iops, double latUs) MeasureOne(
        string path, long fileSize, int blockSize, int align,
        int queueDepth, bool random, bool write, bool winDirect, bool disableCache)
    {
        _ct.ThrowIfCancellationRequested();

        long blockCount = Math.Max(1, fileSize / blockSize);
        double targetSec = 2.0;
        int warmBlocks = Math.Min(queueDepth * 4, (int)Math.Min(blockCount, 64));

        long totalBytes = 0;
        long totalOps = 0;
        double totalMs = 0;
        var rng = new Random(42);

        if (winDirect)
        {
            uint access = write ? NativeIO.GenericReadWrite : NativeIO.GenericRead;
            uint flags = random ? NativeIO.FileFlagRandomAccess : NativeIO.FileFlagSequentialScan;
            int ioBlock = NativeIO.AlignUp(blockSize, align);
            if (ioBlock <= 0) ioBlock = align;
            long ioBlockCount = Math.Max(1, fileSize / ioBlock);

            using var handle = OpenWin(path, access, flags);
            using var buf = new AlignedBuffer(ioBlock, align);
            if (write) buf.FillRandom(rng);

            for (int i = 0; i < warmBlocks; i++)
            {
                long off = random
                    ? rng.NextInt64(0, ioBlockCount) * ioBlock
                    : (long)i * ioBlock;
                off = AlignOffset(off, ioBlock, fileSize);
                NativeIO.Seek(handle, off);
                IoOrThrow(handle, buf, ioBlock, write);
            }
            if (write) NativeIO.FlushFileBuffers(handle);

            var sw = Stopwatch.StartNew();
            long seqOff = 0;
            while (sw.Elapsed.TotalSeconds < targetSec)
            {
                _ct.ThrowIfCancellationRequested();
                var opSw = Stopwatch.StartNew();
                for (int q = 0; q < queueDepth && sw.Elapsed.TotalSeconds < targetSec + 0.5; q++)
                {
                    long off;
                    if (random)
                        off = rng.NextInt64(0, ioBlockCount) * ioBlock;
                    else
                    {
                        off = seqOff;
                        seqOff += ioBlock;
                        if (seqOff + ioBlock > fileSize) seqOff = 0;
                    }
                    off = AlignOffset(off, ioBlock, fileSize);
                    NativeIO.Seek(handle, off);
                    uint done = IoOrThrow(handle, buf, ioBlock, write);
                    totalBytes += done;
                    totalOps++;
                }
                opSw.Stop();
                totalMs += opSw.Elapsed.TotalMilliseconds;
                if (write && totalOps % Math.Max(1, queueDepth * 8) == 0)
                    NativeIO.FlushFileBuffers(handle);
            }
            if (write) NativeIO.FlushFileBuffers(handle);
        }
        else
        {
            using var fs = NativeIO.OpenBuffered(
                path, FileMode.Open,
                write ? FileAccess.ReadWrite : FileAccess.Read,
                FileShare.Read, blockSize,
                sequential: !random, writeThrough: write, disableCache: disableCache);
            byte[] buf = new byte[blockSize];
            if (write) rng.NextBytes(buf);

            for (int i = 0; i < warmBlocks; i++)
            {
                long off = random ? rng.NextInt64(0, blockCount) * blockSize : (long)i * blockSize;
                off = Math.Min(off, fileSize - blockSize);
                fs.Seek(off, SeekOrigin.Begin);
                if (write) fs.Write(buf, 0, blockSize);
                else fs.Read(buf, 0, blockSize);
            }
            if (write) fs.Flush(true);

            var sw = Stopwatch.StartNew();
            long seqOff = 0;
            while (sw.Elapsed.TotalSeconds < targetSec)
            {
                _ct.ThrowIfCancellationRequested();
                var opSw = Stopwatch.StartNew();
                for (int q = 0; q < queueDepth && sw.Elapsed.TotalSeconds < targetSec + 0.5; q++)
                {
                    long off;
                    if (random)
                        off = rng.NextInt64(0, blockCount) * blockSize;
                    else
                    {
                        off = seqOff;
                        seqOff += blockSize;
                        if (seqOff + blockSize > fileSize) seqOff = 0;
                    }
                    off = Math.Clamp(off, 0, fileSize - blockSize);
                    fs.Seek(off, SeekOrigin.Begin);
                    int done;
                    if (write) { fs.Write(buf, 0, blockSize); done = blockSize; }
                    else { done = fs.Read(buf, 0, blockSize); }
                    totalBytes += done;
                    totalOps++;
                }
                opSw.Stop();
                totalMs += opSw.Elapsed.TotalMilliseconds;
                if (write) fs.Flush(true);
            }
        }

        double elapsedSec = totalMs / 1000.0;
        if (elapsedSec < 1e-6) elapsedSec = 1e-6;

        double mbps = totalBytes / (1024.0 * 1024.0) / elapsedSec;
        double iops = totalOps / elapsedSec;
        double latUs = totalOps > 0 ? totalMs * 1000.0 / totalOps : 0;
        return (mbps, iops, latUs);
    }

    private void Report(string stage, double pct, QuickTestResult? r)
        => ProgressChanged?.Invoke(stage, pct, r);

    private static SafeFileHandle OpenWin(string path, uint access, uint extra)
    {
        var h = NativeIO.CreateFile(
            path, access,
            NativeIO.FileShareRead | NativeIO.FileShareWrite,
            IntPtr.Zero, NativeIO.OpenExisting,
            NativeIO.FileAttributeNormal | NativeIO.UnbufferedFlags | extra,
            IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException(FormatWin32("開啟測試檔", path, err), err);
        }
        return h;
    }

    private static long AlignOffset(long off, int block, long fileSize)
    {
        if (off < 0) off = 0;
        long max = Math.Max(0, fileSize - block);
        if (off > max) off = max;
        off = off / block * block;
        return off;
    }

    private static uint IoOrThrow(SafeFileHandle handle, AlignedBuffer buf, int blockSize, bool write)
    {
        bool ok = write
            ? NativeIO.WriteFile(handle, buf.Pointer, (uint)blockSize, out uint w, IntPtr.Zero)
            : NativeIO.ReadFile(handle, buf.Pointer, (uint)blockSize, out w, IntPtr.Zero);
        if (!ok || w == 0)
        {
            int err = Marshal.GetLastWin32Error();
            string op = write ? "寫入" : "讀取";
            throw new IOException($"{op}測試失敗 (Win32 {err})。若為系統碟，請確認有寫入權限。", err);
        }
        return w;
    }

    private static void CreateFile(string path, long size, int blockSize, int align, bool winDirect, bool disableCache)
    {
        TryDelete(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        int ioBlock = NativeIO.AlignUp(Math.Max(blockSize, align), align);
        size = NativeIO.AlignUp(size, align);

        if (winDirect)
        {
            try
            {
                using var handle = NativeIO.OpenUnbuffered(
                    path, NativeIO.GenericReadWrite, NativeIO.CreateAlways, NativeIO.FileFlagSequentialScan);
                NativeIO.Seek(handle, size);
                if (!NativeIO.SetEndOfFile(handle))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new IOException(FormatWin32("設定測試檔大小", path, err), err);
                }
                NativeIO.Seek(handle, 0);
                using var buf = new AlignedBuffer(ioBlock, align);
                buf.FillRandom(new Random(7));
                long rem = size;
                while (rem > 0)
                {
                    int n = (int)Math.Min(ioBlock, rem);
                    if (n % align != 0) n = n / align * align;
                    if (n == 0) break;
                    if (!NativeIO.WriteFile(handle, buf.Pointer, (uint)n, out uint w, IntPtr.Zero) || w == 0)
                    {
                        int err = Marshal.GetLastWin32Error();
                        throw new IOException(FormatWin32("寫入測試檔", path, err), err);
                    }
                    rem -= w;
                }
                NativeIO.FlushFileBuffers(handle);
            }
            catch (IOException)
            {
                TryDelete(path);
                throw;
            }
        }
        else
        {
            using var fs = NativeIO.OpenBuffered(
                path, FileMode.Create, FileAccess.Write, FileShare.None,
                ioBlock, sequential: true, writeThrough: true, disableCache: disableCache);
            fs.SetLength(size);
            byte[] buf = new byte[ioBlock];
            Random.Shared.NextBytes(buf);
            long rem = size;
            while (rem > 0)
            {
                int n = (int)Math.Min(ioBlock, rem);
                fs.Write(buf, 0, n);
                rem -= n;
            }
            fs.Flush(true);
        }
    }

    private static string FormatWin32(string action, string path, int err) => err switch
    {
        5 => $"{action}被拒絕（存取遭拒）。無法寫入「{path}」。請改選其他磁碟區，或以系統管理員執行。",
        32 => $"{action}失敗：檔案正被其他程式使用（{path}）。",
        112 => $"{action}失敗：磁碟空間不足（{path}）。",
        87 => $"{action}失敗：參數無效（可能是磁區對齊問題）。路徑：{path}",
        _ => $"{action}失敗（Win32 {err}）：{path}"
    };

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
