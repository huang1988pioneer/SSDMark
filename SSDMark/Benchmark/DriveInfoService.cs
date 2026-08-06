using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using SSDMark.Native;

namespace SSDMark.Benchmark;

public static class DriveInfoService
{
    /// <summary>
    /// Enumerate volumes suitable for benchmarking. Merges DriveInfo.GetDrives()
    /// with a macOS /Volumes scan so external disks (e.g. ExFAT via fskit) are not missed.
    /// </summary>
    public static List<DriveInfo> ListBenchmarkVolumes()
    {
        var byKey = new Dictionary<string, DriveInfo>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                // Resolve symlinks like /Volumes/Macintosh HD → /
                try
                {
                    var link = Directory.ResolveLinkTarget(path.TrimEnd('/'), returnFinalTarget: true);
                    if (link != null)
                        path = link.FullName;
                }
                catch { /* not a link or unsupported */ }

                var di = new DriveInfo(path);
                if (!IsBenchmarkable(di)) return;

                string key = NormalizeRootKey(di.Name);
                // Prefer the DriveInfo instance that already carries a stable Name
                if (!byKey.ContainsKey(key))
                    byKey[key] = di;
            }
            catch
            {
                // skip unreadable mount
            }
        }

        try
        {
            foreach (var d in DriveInfo.GetDrives())
                TryAdd(d.Name);
        }
        catch { /* ignore */ }

        if (OperatingSystem.IsMacOS())
        {
            // Explicit /Volumes scan — catches external USB / fskit mounts reliably
            try
            {
                if (Directory.Exists("/Volumes"))
                {
                    foreach (var dir in Directory.GetDirectories("/Volumes"))
                    {
                        string leaf = Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(leaf) || leaf.StartsWith('.'))
                            continue;
                        TryAdd(dir);
                    }
                }
            }
            catch { /* ignore */ }

            // Also parse `mount` for paths under /Volumes that may be missing
            try
            {
                string mountOut = RunProcess("mount", "");
                foreach (var line in mountOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    // /dev/disk4s2 on /Volumes/adata (exfat, ...)
                    int on = line.IndexOf(" on ", StringComparison.Ordinal);
                    if (on < 0) continue;
                    int paren = line.IndexOf(" (", on + 4, StringComparison.Ordinal);
                    string mp = paren > on
                        ? line[(on + 4)..paren].Trim()
                        : line[(on + 4)..].Trim();
                    if (mp.StartsWith("/Volumes/", StringComparison.Ordinal) || mp == "/")
                        TryAdd(mp);
                }
            }
            catch { /* ignore */ }
        }

        // External /Volumes first, then Data, then root, then the rest
        return byKey.Values
            .OrderBy(d => VolumeSortKey(d.Name))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsBenchmarkable(DriveInfo d)
    {
        try
        {
            if (!d.IsReady) return false;
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Unknown or DriveType.Network))
                return false;

            // Skip tiny pseudo volumes
            if (!OperatingSystem.IsWindows() && d.TotalSize < 64L * 1024 * 1024)
                return false;

            string name = NormalizeRootKey(d.Name);

            if (OperatingSystem.IsMacOS())
            {
                if (name.StartsWith("/System/Volumes/", StringComparison.Ordinal))
                    return string.Equals(name, "/System/Volumes/Data", StringComparison.Ordinal);

                if (name == "/dev" || name.StartsWith("/dev/", StringComparison.Ordinal))
                    return false;

                try
                {
                    if (d.DriveFormat is "autofs" or "devfs" or "nullfs")
                        return false;
                }
                catch { /* ignore */ }
            }
            else if (OperatingSystem.IsLinux())
            {
                if (name is "/boot" or "/boot/efi" or "/boot/firmware")
                    return false;
                if (name.StartsWith("/snap/", StringComparison.Ordinal) ||
                    name.StartsWith("/run/", StringComparison.Ordinal) ||
                    name.StartsWith("/sys/", StringComparison.Ordinal) ||
                    name.StartsWith("/proc/", StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizeRootKey(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "/";
        string n = root.Replace('\\', '/').TrimEnd('/');
        return string.IsNullOrEmpty(n) ? "/" : n;
    }

    private static int VolumeSortKey(string name)
    {
        string n = NormalizeRootKey(name);
        if (n.StartsWith("/Volumes/", StringComparison.Ordinal)) return 0; // external first
        if (string.Equals(n, "/System/Volumes/Data", StringComparison.Ordinal)) return 1;
        if (n == "/") return 2;
        return 3;
    }

    public static DriveDetails GetDetails(string driveRoot)
    {
        var di = new DriveInfo(driveRoot);
        var details = new DriveDetails
        {
            Root = di.Name,
            VolumeLabel = di.IsReady ? di.VolumeLabel : "",
            DriveFormat = di.IsReady ? di.DriveFormat : "",
            DriveType = di.DriveType.ToString(),
            TotalSize = di.IsReady ? di.TotalSize : 0,
            FreeSpace = di.IsReady ? di.AvailableFreeSpace : 0,
            BytesPerSector = NativeIO.GetBytesPerSector(driveRoot)
        };

        try
        {
            if (OperatingSystem.IsMacOS())
                FillMacOsDetails(details, di.Name);
            else if (OperatingSystem.IsWindows())
                FillWindowsDetails(details, di.Name);
            else if (OperatingSystem.IsLinux())
                FillLinuxDetails(details, di.Name);
        }
        catch
        {
            // optional metadata only
        }

        // Final cleanup: never keep a path-looking "label"
        if (string.IsNullOrWhiteSpace(details.VolumeLabel) ||
            details.VolumeLabel.Contains('/') || details.VolumeLabel.Contains('\\') ||
            string.Equals(NormalizeRootKey(details.VolumeLabel), NormalizeRootKey(details.Root), StringComparison.OrdinalIgnoreCase))
        {
            string key = NormalizeRootKey(details.Root);
            if (key.StartsWith("/Volumes/", StringComparison.Ordinal))
                details.VolumeLabel = key["/Volumes/".Length..];
            else if (key == "/System/Volumes/Data")
                details.VolumeLabel = "Macintosh HD - Data";
            else if (key == "/")
                details.VolumeLabel = "Macintosh HD";
        }

        return details;
    }

    private static void FillMacOsDetails(DriveDetails details, string root)
    {
        // diskutil info <mountPoint>
        string mount = root.TrimEnd('/');
        if (string.IsNullOrEmpty(mount)) mount = "/";

        string output = RunProcess("diskutil", $"info \"{mount}\"");
        if (string.IsNullOrEmpty(output)) return;

        // Prefer real volume name over DriveInfo.VolumeLabel (often the mount path on macOS)
        string? volumeName = MatchValue(output, @"Volume Name:\s*(.+)");
        if (!string.IsNullOrWhiteSpace(volumeName))
            details.VolumeLabel = volumeName!;

        // Device / Media Name lives on the whole disk; partitions only have "Part of Whole"
        string? model = MatchValue(output, @"Device / Media Name:\s*(.+)");
        string? protocol = MatchValue(output, @"Protocol:\s*(.+)");
        string? solid = MatchValue(output, @"Solid State:\s*(Yes|No)");

        string? whole = MatchValue(output, @"Part of Whole:\s*(.+)");
        if (!string.IsNullOrEmpty(whole) &&
            (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(protocol)))
        {
            string parent = RunProcess("diskutil", $"info {whole}");
            if (!string.IsNullOrEmpty(parent))
            {
                model ??= MatchValue(parent, @"Device / Media Name:\s*(.+)");
                protocol ??= MatchValue(parent, @"Protocol:\s*(.+)");
                solid ??= MatchValue(parent, @"Solid State:\s*(Yes|No)");
            }
        }

        details.Model ??= model;
        // Don't fall back to volume name as "model" — that hid real hardware names
        details.MediaType ??= solid is null
            ? null
            : solid.Equals("Yes", StringComparison.OrdinalIgnoreCase) ? "Solid State" : "Rotational";
        details.InterfaceType ??= protocol;
        details.Serial ??= MatchValue(output, @"Disk / Partition UUID:\s*(.+)");
        details.DriveFormat = MatchValue(output, @"Type \(Bundle\):\s*(.+)") ?? details.DriveFormat;
        details.DriveFormat = MatchValue(output, @"File System Personality:\s*(.+)") ?? details.DriveFormat;
    }

    private static void FillWindowsDetails(DriveDetails details, string root)
    {
        // Best-effort without System.Management: use PowerShell CIM when available
        string letter = root.TrimEnd('\\', '/');
        if (letter.Length >= 2 && letter[1] == ':')
            letter = letter[..2];

        string script =
            $"$d=Get-CimInstance Win32_LogicalDisk -Filter \"DeviceID='{letter}'\";" +
            "$p=Get-CimAssociatedInstance -InputObject $d -ResultClassName Win32_DiskPartition -ErrorAction SilentlyContinue | Select-Object -First 1;" +
            "$disk=if($p){Get-CimAssociatedInstance -InputObject $p -ResultClassName Win32_DiskDrive -ErrorAction SilentlyContinue | Select-Object -First 1};" +
            "if($disk){Write-Output ('MODEL='+$disk.Model);Write-Output ('IF='+$disk.InterfaceType);Write-Output ('MEDIA='+$disk.MediaType);Write-Output ('SN='+$disk.SerialNumber)}";

        string output = RunProcess("powershell", $"-NoProfile -Command \"{script.Replace("\"", "\\\"")}\"");
        if (string.IsNullOrEmpty(output)) return;

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("MODEL=", StringComparison.OrdinalIgnoreCase))
                details.Model = line[6..].Trim();
            else if (line.StartsWith("IF=", StringComparison.OrdinalIgnoreCase))
                details.InterfaceType = line[3..].Trim();
            else if (line.StartsWith("MEDIA=", StringComparison.OrdinalIgnoreCase))
                details.MediaType = line[6..].Trim();
            else if (line.StartsWith("SN=", StringComparison.OrdinalIgnoreCase))
                details.Serial = line[3..].Trim();
        }
    }

    private static void FillLinuxDetails(DriveDetails details, string root)
    {
        // /proc/mounts + lsblk best-effort
        string output = RunProcess("lsblk", "-o NAME,MODEL,TRAN,ROTA,SERIAL,FSTYPE,MOUNTPOINT -P");
        if (string.IsNullOrEmpty(output)) return;

        string mount = root.TrimEnd('/');
        if (string.IsNullOrEmpty(mount)) mount = "/";

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains($"MOUNTPOINT=\"{mount}\"", StringComparison.Ordinal) &&
                !(mount == "/" && line.Contains("MOUNTPOINT=\"/\"", StringComparison.Ordinal)))
                continue;

            details.Model = MatchQuoted(line, "MODEL") ?? details.Model;
            details.InterfaceType = MatchQuoted(line, "TRAN") ?? details.InterfaceType;
            details.Serial = MatchQuoted(line, "SERIAL") ?? details.Serial;
            string? rota = MatchQuoted(line, "ROTA");
            if (rota == "0") details.MediaType = "Solid State";
            else if (rota == "1") details.MediaType = "Rotational";
            details.DriveFormat = MatchQuoted(line, "FSTYPE") ?? details.DriveFormat;
            break;
        }
    }

    private static string? MatchQuoted(string line, string key)
    {
        var m = Regex.Match(line, key + "=\"([^\"]*)\"");
        return m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value) ? m.Groups[1].Value.Trim() : null;
    }

    private static string? MatchValue(string text, string pattern, Func<string, string>? map = null)
    {
        var m = Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        string v = m.Groups[1].Value.Trim();
        if (string.IsNullOrEmpty(v) || v.Equals("Not applicable", StringComparison.OrdinalIgnoreCase))
            return null;
        return map != null ? map(v) : v;
    }

    private static string RunProcess(string fileName, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "";
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            return stdout;
        }
        catch
        {
            return "";
        }
    }
}
