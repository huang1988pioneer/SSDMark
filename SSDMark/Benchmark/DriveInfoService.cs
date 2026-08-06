using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using SSDMark.Native;

namespace SSDMark.Benchmark;

public static class DriveInfoService
{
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

        return details;
    }

    private static void FillMacOsDetails(DriveDetails details, string root)
    {
        // diskutil info <mountPoint>
        string mount = root.TrimEnd('/');
        if (string.IsNullOrEmpty(mount)) mount = "/";

        string output = RunProcess("diskutil", $"info \"{mount}\"");
        if (string.IsNullOrEmpty(output)) return;

        details.Model ??= MatchValue(output, @"Device / Media Name:\s*(.+)");
        details.Model ??= MatchValue(output, @"Volume Name:\s*(.+)");
        details.MediaType ??= MatchValue(output, @"Solid State:\s*(Yes|No)", m =>
            m.Equals("Yes", StringComparison.OrdinalIgnoreCase) ? "Solid State" : "Rotational");
        details.InterfaceType ??= MatchValue(output, @"Protocol:\s*(.+)");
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
