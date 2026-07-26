namespace SSDMark.Benchmark;

/// <summary>One point on the transfer-rate graph (position → MB/s).</summary>
public sealed class TransferSample
{
    /// <summary>0.0 – 1.0 position along the scanned range.</summary>
    public double Position { get; set; }

    public double ReadMBps { get; set; }
    public double WriteMBps { get; set; }
}

public sealed class DriveDetails
{
    public string Root { get; set; } = "";
    public string VolumeLabel { get; set; } = "";
    public string DriveFormat { get; set; } = "";
    public string DriveType { get; set; } = "";
    public long TotalSize { get; set; }
    public long FreeSpace { get; set; }
    public string? Model { get; set; }
    public string? InterfaceType { get; set; }
    public string? MediaType { get; set; }
    public string? Serial { get; set; }
    public uint? BytesPerSector { get; set; }
}

public sealed class BenchmarkResult
{
    public List<TransferSample> Samples { get; } = new();

    public double MinReadMBps { get; set; }
    public double MaxReadMBps { get; set; }
    public double AvgReadMBps { get; set; }

    public double MinWriteMBps { get; set; }
    public double MaxWriteMBps { get; set; }
    public double AvgWriteMBps { get; set; }

    /// <summary>Average random access time (ms) — HD Tune classic metric.</summary>
    public double AccessTimeMs { get; set; }

    /// <summary>Burst rate (MB/s) — peak of early sequential samples.</summary>
    public double BurstMBps { get; set; }

    public DriveDetails? Drive { get; set; }

    public string? Error { get; set; }
    public TimeSpan Elapsed { get; set; }
    public long TestSizeBytes { get; set; }
    public bool MeasuredWrite { get; set; }
}
