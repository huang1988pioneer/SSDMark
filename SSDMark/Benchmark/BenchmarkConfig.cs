namespace SSDMark.Benchmark;

public sealed class BenchmarkConfig
{
    public long TestSizeBytes { get; set; } = 1L * 1024 * 1024 * 1024;
    public int BlockSize { get; set; } = 64 * 1024;
    public int SampleCount { get; set; } = 200;
    public int AccessTimeSamples { get; set; } = 100;
    public bool DirectIo { get; set; } = true;
    public bool MeasureWrite { get; set; } = false;
    public string DriveRoot { get; set; } = OperatingSystem.IsWindows() ? @"C:\" : "/";

    public string TestFilePath =>
        TestPathHelper.GetTestFilePath(DriveRoot, "SSDMark_HDTune_Test.tmp");
}
