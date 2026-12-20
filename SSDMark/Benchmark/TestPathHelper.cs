using System.IO;

namespace SSDMark.Benchmark;

/// <summary>
/// Resolves a writable test-file path on the selected volume.
/// </summary>
internal static class TestPathHelper
{
    public static string GetTestDirectory(string driveRoot)
    {
        string root = NormalizeRoot(driveRoot);

        if (!Directory.Exists(root))
            throw new IOException($"找不到所選磁碟區，請重新整理後再試：{root}");

        // Prefer a dedicated folder on the selected volume
        string appDir = Path.Combine(root, "SSDMark");
        if (TryEnsureWritable(appDir) && IsPathOnVolume(appDir, root))
            return appDir;

        // Volume root itself (some ExFAT mounts disallow certain folder patterns)
        if (TryEnsureWritable(root))
            return root;

        // A custom mount must never fall back to a folder on the system disk.
        if (!OperatingSystem.IsWindows() && root != "/")
            throw new IOException($"無法在選定磁碟區寫入測試檔：{root}");

        // Only fall back to temp/profile when they truly live on the same volume
        // (never use system temp for /Volumes/external — that was the adata bug)
        string temp = Path.GetTempPath();
        if (SameVolume(temp, root))
        {
            string tempDir = Path.Combine(temp, "SSDMark");
            if (TryEnsureWritable(tempDir))
                return tempDir;
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && SameVolume(profile, root))
        {
            string profileDir = Path.Combine(profile, "SSDMark");
            if (TryEnsureWritable(profileDir))
                return profileDir;
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local) && SameVolume(local, root))
        {
            string localDir = Path.Combine(local, "SSDMark");
            if (TryEnsureWritable(localDir))
                return localDir;
        }

        throw new IOException(
            $"無法在選定磁碟區寫入測試檔：{root}\n" +
            "請確認磁碟已掛載、可寫入，且有足夠空間。");
    }

    public static string ReserveTestFile(string driveRoot)
    {
        string path = Path.Combine(GetTestDirectory(driveRoot), $"SSDMark_{Guid.NewGuid():N}_Test.tmp");
        string root = NormalizeRoot(driveRoot);
        if (!IsPathOnVolume(path, root))
        {
            throw new IOException(
                $"測試路徑不在選定磁碟上。\n" +
                $"選定：{root}\n實際：{path}\n" +
                "（若出現此錯誤，表示路徑解析有誤，請回報。）");
        }
        // Only the caller that successfully reserved a fresh path may clean it up.
        using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        return path;
    }

    /// <summary>
    /// Normalize a drive/volume root. On Unix, Path.GetPathRoot always returns "/"
    /// so we must preserve /Volumes/Name and /System/Volumes/Data explicitly.
    /// </summary>
    public static string NormalizeRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            driveRoot = OperatingSystem.IsWindows()
                ? (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\")
                : "/";
        }

        driveRoot = driveRoot.Trim();

        if (OperatingSystem.IsWindows())
        {
            string winRoot = Path.GetPathRoot(driveRoot) ?? driveRoot;
            if (!winRoot.EndsWith('\\') && !winRoot.EndsWith('/'))
                winRoot += Path.DirectorySeparatorChar;
            return winRoot;
        }

        // ── Unix / macOS ──────────────────────────────────────────────────
        string path = driveRoot.Replace('\\', '/');
        if (!path.StartsWith('/'))
            path = "/" + path;

        // /Volumes/adata[/…] → /Volumes/adata
        if (path.StartsWith("/Volumes/", StringComparison.Ordinal))
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return "/Volumes/" + parts[1];
            return path.TrimEnd('/');
        }

        // /System/Volumes/Data[/…] → /System/Volumes/Data
        if (path.StartsWith("/System/Volumes/", StringComparison.Ordinal))
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3)
                return "/" + parts[0] + "/" + parts[1] + "/" + parts[2];
            return path.TrimEnd('/');
        }

        // Everything else under the system data volume maps to "/"
        // (users typically select "/" or "/System/Volumes/Data")
        if (path == "/" || path.Length == 0)
            return "/";

        // Keep other absolute mount points as-is (e.g. custom mounts)
        // but collapse to first two segments if deep
        return path.TrimEnd('/');
    }

    /// <summary>True if <paramref name="path"/> resides on the volume identified by <paramref name="volumeRoot"/>.</summary>
    public static bool IsPathOnVolume(string path, string volumeRoot)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(volumeRoot))
            return false;

        return string.Equals(
            VolumeKey(path),
            VolumeKey(volumeRoot),
            StringComparison.OrdinalIgnoreCase);
    }

    public static bool SameVolume(string pathA, string pathB)
        => IsPathOnVolume(pathA, pathB);

    /// <summary>
    /// Stable key for the volume a path lives on.
    /// /Volumes/adata/foo → /Volumes/adata
    /// /System/Volumes/Data/Users/x → /System/Volumes/Data  (or / for APFS system)
    /// /Users/x → /   (macOS firmlink to Data, but for test placement treat as system)
    /// </summary>
    public static string VolumeKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";

        path = path.Replace('\\', '/');

        // Resolve relative
        try
        {
            if (!Path.IsPathRooted(path))
                path = Path.GetFullPath(path).Replace('\\', '/');
        }
        catch { /* keep as-is */ }

        if (OperatingSystem.IsWindows())
        {
            string? r = Path.GetPathRoot(path);
            return string.IsNullOrEmpty(r) ? path : r.TrimEnd('\\') + "\\";
        }

        if (path.StartsWith("/Volumes/", StringComparison.Ordinal))
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return "/Volumes/" + parts[1];
        }

        if (path.StartsWith("/System/Volumes/Data", StringComparison.Ordinal))
            return "/System/Volumes/Data";

        // System root and anything else on the boot container
        return "/";
    }

    private static bool TryEnsureWritable(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            if (Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget != null)
                return false;
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".ssdmark_write_{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, [0x53]);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
