using System.IO;
using System.Management;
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
            // Map logical drive letter → physical disk via WMI (best-effort)
            string letter = driveRoot.TrimEnd('\\');
            using var searcher = new ManagementObjectSearcher(
                "SELECT * FROM Win32_DiskDrive");
            foreach (ManagementObject disk in searcher.Get())
            {
                try
                {
                    foreach (ManagementObject partition in disk.GetRelated("Win32_DiskPartition"))
                    {
                        foreach (ManagementObject logical in partition.GetRelated("Win32_LogicalDisk"))
                        {
                            string? id = logical["DeviceID"]?.ToString();
                            if (!string.Equals(id, letter, StringComparison.OrdinalIgnoreCase))
                                continue;

                            details.Model = disk["Model"]?.ToString()?.Trim();
                            details.InterfaceType = disk["InterfaceType"]?.ToString();
                            details.MediaType = disk["MediaType"]?.ToString();
                            details.Serial = disk["SerialNumber"]?.ToString()?.Trim();
                            return details;
                        }
                    }
                }
                catch
                {
                    // continue other disks
                }
            }
        }
        catch
        {
            // WMI may be unavailable; volume info is enough
        }

        return details;
    }
}
