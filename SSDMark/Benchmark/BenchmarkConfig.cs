using System.IO;

namespace SSDMark.Benchmark;

public sealed class BenchmarkConfig
{
    /// <summary>
    /// Size of the benchmark file / scanned range (HD Tune often scans whole disk;
    /// we use a file-based zone scan for safety and no raw-disk admin rights).
    /// </summary>
    public long TestSizeBytes { get; set; } = 1L * 1024 * 1024 * 1024;

    /// <summary>Block size for sequential transfer-rate samples.</summary>
    public int BlockSize { get; set; } = 64 * 1024;

    /// <summary>How many speed samples along the range (chart points).</summary>
    public int SampleCount { get; set; } = 200;

    /// <summary>Random samples for access-time measurement.</summary>
    public int AccessTimeSamples { get; set; } = 100;

    /// <summary>Use Direct I/O (no OS cache).</summary>
    public bool DirectIo { get; set; } = true;

    /// <summary>Also measure sequential write curve (HD Tune Pro feature).</summary>
    public bool MeasureWrite { get; set; } = false;

    public string DriveRoot { get; set; } = "C:\\";

    /// <summary>
    /// Writable path on the selected volume (never forces C:\ root — needs admin).
    /// </summary>
    public string TestFilePath =>
        TestPathHelper.GetTestFilePath(DriveRoot, "SSDMark_HDTune_Test.tmp");
}
