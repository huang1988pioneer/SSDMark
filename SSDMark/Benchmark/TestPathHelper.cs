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

        string appDir = Path.Combine(root, "SSDMark");
        if (TryEnsureWritable(appDir))
            return appDir;

        string temp = Path.GetTempPath();
        if (SameRoot(temp, root))
        {
            string tempDir = Path.Combine(temp, "SSDMark");
            if (TryEnsureWritable(tempDir))
                return tempDir;
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (SameRoot(profile, root))
        {
            string profileDir = Path.Combine(profile, "SSDMark");
            if (TryEnsureWritable(profileDir))
                return profileDir;
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local) && SameRoot(local, root))
        {
            string localDir = Path.Combine(local, "SSDMark");
            if (TryEnsureWritable(localDir))
                return localDir;
        }

        // On macOS, many volumes mount under /Volumes/… — try root of that volume
        if (TryEnsureWritable(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            return root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string GetTestFilePath(string driveRoot, string fileName)
        => Path.Combine(GetTestDirectory(driveRoot), fileName);

    public static string NormalizeRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            driveRoot = OperatingSystem.IsWindows()
                ? (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\")
                : "/";
        }

        string root = Path.GetPathRoot(driveRoot.Trim()) ?? driveRoot;
        if (string.IsNullOrEmpty(root))
            root = driveRoot;

        // On Unix, Path.GetPathRoot("/") is "/" — keep as-is
        if (OperatingSystem.IsWindows())
        {
            if (!root.EndsWith('\\') && !root.EndsWith('/'))
                root += Path.DirectorySeparatorChar;
        }
        else if (root != "/" && !root.EndsWith(Path.DirectorySeparatorChar))
        {
            // /Volumes/Data → keep without forcing trailing slash for Path.Combine
            // but DriveInfo.Name often ends with /
            if (!root.EndsWith('/'))
                root += "/";
        }

        return root;
    }

    private static bool SameRoot(string path, string root)
    {
        string? a = Path.GetPathRoot(path);
        string? b = Path.GetPathRoot(root);
        if (a is null || b is null) return false;

        // On Unix all absolute paths share root "/" — treat volume mount points carefully
        if (!OperatingSystem.IsWindows() && a == "/" && b == "/")
        {
            // Compare first path segments for /Volumes/X
            string na = NormalizeVolumeKey(path);
            string nb = NormalizeVolumeKey(root);
            return string.Equals(na, nb, StringComparison.Ordinal);
        }

        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVolumeKey(string path)
    {
        // /Users/foo → / (system volume)
        // /Volumes/External/bar → /Volumes/External
        path = path.Replace('\\', '/');
        if (path.StartsWith("/Volumes/", StringComparison.Ordinal))
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return "/Volumes/" + parts[1];
        }
        return "/";
    }

    private static bool TryEnsureWritable(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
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
