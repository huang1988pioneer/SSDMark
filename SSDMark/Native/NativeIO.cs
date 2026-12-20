using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SSDMark.Native;

/// <summary>
/// Cross-platform file I/O helpers for cache-bypassing SSD tests.
/// Windows: Win32 FILE_FLAG_NO_BUFFERING | WRITE_THROUGH.
/// macOS: fcntl F_NOCACHE. Linux: best-effort buffered + WriteThrough.
/// </summary>
internal static class NativeIO
{
    public static bool SupportsWin32Unbuffered => OperatingSystem.IsWindows();

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint GenericReadWrite = GenericRead | GenericWrite;

    public const uint FileShareRead = 0x00000001;
    public const uint FileShareWrite = 0x00000002;
    public const uint FileShareNone = 0;

    public const uint OpenExisting = 3;

    public const uint FileAttributeNormal = 0x00000080;
    public const uint FileFlagNoBuffering = 0x20000000;
    public const uint FileFlagWriteThrough = 0x80000000;
    public const uint FileFlagRandomAccess = 0x10000000;
    public const uint FileFlagSequentialScan = 0x08000000;

    public const uint UnbufferedFlags = FileFlagNoBuffering | FileFlagWriteThrough;
    public const uint FileBegin = 0;

    // ── Windows P/Invoke ────────────────────────────────────────────────────

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "ReadFile", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFileWin(
        SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", EntryPoint = "WriteFile", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFileWin(
        SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilePointerEx(
        SafeFileHandle hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

    [DllImport("kernel32.dll", EntryPoint = "SetEndOfFile", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEndOfFileWin(SafeFileHandle hFile);

    [DllImport("kernel32.dll", EntryPoint = "FlushFileBuffers", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffersWin(SafeFileHandle hFile);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceW(
        string lpRootPathName, out uint lpSectorsPerCluster, out uint lpBytesPerSector,
        out uint lpNumberOfFreeClusters, out uint lpTotalNumberOfClusters);

    // ── Unix ────────────────────────────────────────────────────────────────

    private const int F_NOCACHE = 48; // macOS

    [DllImport("libc", SetLastError = true)]
    private static extern int fcntl(int fd, int cmd, int arg);

    // ── Public API (Windows-compatible surface used by engines) ─────────────

    public static SafeFileHandle CreateFile(
        string path, uint access, uint share, IntPtr sec,
        uint disposition, uint flags, IntPtr template)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Win32 CreateFile is Windows-only.");
        return CreateFileW(path, access, share, sec, disposition, flags, template);
    }

    public static bool ReadFile(SafeFileHandle h, IntPtr buf, uint n, out uint read, IntPtr ov)
    {
        if (!OperatingSystem.IsWindows()) { read = 0; return false; }
        return ReadFileWin(h, buf, n, out read, ov);
    }

    public static bool WriteFile(SafeFileHandle h, IntPtr buf, uint n, out uint written, IntPtr ov)
    {
        if (!OperatingSystem.IsWindows()) { written = 0; return false; }
        return WriteFileWin(h, buf, n, out written, ov);
    }

    public static bool SetEndOfFile(SafeFileHandle h)
        => OperatingSystem.IsWindows() && SetEndOfFileWin(h);

    public static bool FlushFileBuffers(SafeFileHandle h)
        => OperatingSystem.IsWindows() && FlushFileBuffersWin(h);

    public static SafeFileHandle OpenUnbuffered(string path, uint access, uint disposition, uint extraFlags = 0)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Unbuffered CreateFile is Windows-only.");

        var handle = CreateFileW(
            path, access, FileShareNone, IntPtr.Zero, disposition,
            FileAttributeNormal | UnbufferedFlags | extraFlags, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"CreateFile failed for '{path}' (Win32 {err}).", err);
        }
        return handle;
    }

    public static void Seek(SafeFileHandle handle, long offset)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        if (!SetFilePointerEx(handle, offset, out _, FileBegin))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"SetFilePointerEx failed (Win32 {err}).", err);
        }
    }

    public static uint GetBytesPerSector(string rootPath)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (GetDiskFreeSpaceW(rootPath, out _, out uint bps, out _, out _) && bps > 0)
                    return bps;
            }
            catch { /* ignore */ }
        }
        return 4096; // APFS / modern default
    }

    /// <summary>
    /// Best-effort cache bypass for a FileStream on Unix (macOS F_NOCACHE).
    /// </summary>
    public static void TryDisableOsCache(FileStream fs)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            int fd = fs.SafeFileHandle.DangerousGetHandle().ToInt32();
            if (fd < 0) return;
            if (OperatingSystem.IsMacOS())
                _ = fcntl(fd, F_NOCACHE, 1);
        }
        catch
        {
            // best-effort
        }
    }

    public static FileStream OpenBuffered(
        string path, FileMode mode, FileAccess access, FileShare share,
        int bufferSize, bool sequential, bool writeThrough, bool disableCache)
    {
        var opts = sequential ? FileOptions.SequentialScan : FileOptions.RandomAccess;
        if (writeThrough) opts |= FileOptions.WriteThrough;

        var fs = new FileStream(path, mode, access, share, bufferSize, opts);
        if (disableCache)
            TryDisableOsCache(fs);
        return fs;
    }

    public static long AlignUp(long value, int alignment)
        => (value + alignment - 1) / alignment * alignment;

    public static int AlignUp(int value, int alignment)
        => (value + alignment - 1) / alignment * alignment;
}
