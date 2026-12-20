using SSDMark.Benchmark;

internal static class TempFileChecks
{
    public static async Task RunAsync()
    {
        // Windows normalizes paths to a volume root, which would leave the sandbox.
        if (OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("SSDMark-check-");
        try
        {
            var config = new BenchmarkConfig
            {
                DriveRoot = temp.FullName, TestSizeBytes = 2 * 1024 * 1024,
                MeasureWrite = true, DirectIo = false, BlockSize = 4096,
                SampleCount = 20, AccessTimeSamples = 4
            };
            if (TestPathHelper.NormalizeRoot(config.DriveRoot) != temp.FullName)
                throw new InvalidOperationException("Temporary directory must be isolated.");
            string folder = temp.CreateSubdirectory("SSDMark").FullName;
            string[] markers = ["SSDMark_Quick_Test.tmp", "SSDMark_HDTune_Test.tmp"];
            foreach (var marker in markers)
                File.WriteAllText(Path.Combine(folder, marker), "preserve");

            var result = await new BenchmarkEngine().RunAsync(config);
            if (result.Error != null || result.Samples.Count != 20 ||
                result.Samples.Any(s => s.ReadMBps <= 0 || s.WriteMBps <= 0))
                throw new InvalidOperationException(result.Error ?? "Missing samples");
            Console.WriteLine("PASS Read and write a 2 MiB transfer curve in a temporary directory");

            using var stop = new CancellationTokenSource();
            var quick = new QuickTestEngine();
            quick.ProgressChanged += (_, percent, _) =>
            {
                if (percent >= 7) stop.Cancel(); // After preparation, before timed I/O.
            };
            try
            {
                await quick.RunAsync(config, stop.Token);
                throw new InvalidOperationException("Quick test ignored cancellation");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

            if (Directory.GetFiles(folder).Length != markers.Length ||
                markers.Any(m => File.ReadAllText(Path.Combine(folder, m)) != "preserve"))
                throw new InvalidOperationException("Test file ownership or cleanup failure");
            Console.WriteLine("PASS Preserve existing files and clean up completed and cancelled tests");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
