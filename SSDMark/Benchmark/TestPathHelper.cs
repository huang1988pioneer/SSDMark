using System.IO;

namespace SSDMark.Benchmark;

/// <summary>
/// Resolves a writable test-file path on the selected volume.
/// Writing to drive root (e.g. C:\) is denied for non-admin users on modern Windows.
/// </summary>
internal static class TestPathHelper
{
    public static string GetTestDirectory(string driveRoot)
    {
        string root = NormalizeRoot(driveRoot);

        // 1) Prefer {drive}\SSDMark\ (works on C: without admin on typical setups)
        string appDir = Path.Combine(root, "SSDMark");
        if (TryEnsureWritable(appDir))
            return appDir;

        // 2) %TEMP% when it lives on the same volume (common for system drive)
        string temp = Path.GetTempPath();
        if (SameRoot(temp, root))
        {
            string tempDir = Path.Combine(temp, "SSDMark");
            if (TryEnsureWritable(tempDir))
                return tempDir;
        }

        // 3) User profile on same volume
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (SameRoot(profile, root))
        {
            string profileDir = Path.Combine(profile, "SSDMark");
            if (TryEnsureWritable(profileDir))
                return profileDir;
        }

        // 4) LocalAppData on same volume
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (SameRoot(local, root))
        {
            string localDir = Path.Combine(local, "SSDMark");
            if (TryEnsureWritable(localDir))
                return localDir;
        }

        // 5) Last resort: drive root (may require elevation)
        return root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string GetTestFilePath(string driveRoot, string fileName)
        => Path.Combine(GetTestDirectory(driveRoot), fileName);

    public static string NormalizeRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
            driveRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

        string root = Path.GetPathRoot(driveRoot.Trim()) ?? driveRoot;
        if (!root.EndsWith('\\') && !root.EndsWith('/'))
            root += "\\";
        return root;
    }

    private static bool SameRoot(string path, string root)
    {
        string? a = Path.GetPathRoot(path);
        return a != null && string.Equals(a, root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryEnsureWritable(string directory)
    {
        try
        {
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
