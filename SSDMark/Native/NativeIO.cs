using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SSDMark.Native;

/// <summary>
/// Unbuffered / write-through file I/O via Win32 for cache-bypassing SSD tests.
/// </summary>
internal static class NativeIO
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint GenericReadWrite = GenericRead | GenericWrite;

    public const uint FileShareRead = 0x00000001;
    public const uint FileShareWrite = 0x00000002;
    public const uint FileShareNone = 0;

    public const uint CreateAlways = 2;
    public const uint OpenExisting = 3;
    public const uint OpenAlways = 4;

    public const uint FileAttributeNormal = 0x00000080;
    public const uint FileFlagNoBuffering = 0x20000000;
    public const uint FileFlagWriteThrough = 0x80000000;
    public const uint FileFlagRandomAccess = 0x10000000;
    public const uint FileFlagSequentialScan = 0x08000000;
    public const uint FileFlagDeleteOnClose = 0x04000000;

    public const uint UnbufferedFlags = FileFlagNoBuffering | FileFlagWriteThrough;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint SetFilePointer(
        SafeFileHandle hFile,
        int lDistanceToMove,
        ref int lpDistanceToMoveHigh,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetFilePointerEx(
        SafeFileHandle hFile,
        long liDistanceToMove,
        out long lpNewFilePointer,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetEndOfFile(SafeFileHandle hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FlushFileBuffers(SafeFileHandle hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpace(
        string lpRootPathName,
        out uint lpSectorsPerCluster,
        out uint lpBytesPerSector,
        out uint lpNumberOfFreeClusters,
        out uint lpTotalNumberOfClusters);

    public const uint FileBegin = 0;
    public const uint FileCurrent = 1;
    public const uint FileEnd = 2;

    public static SafeFileHandle OpenUnbuffered(
        string path,
        uint access,
        uint disposition,
        uint extraFlags = 0)
    {
        var handle = CreateFile(
            path,
            access,
            FileShareNone,
            IntPtr.Zero,
            disposition,
            FileAttributeNormal | UnbufferedFlags | extraFlags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"CreateFile failed for '{path}' (Win32 {err}).", err);
        }

        return handle;
    }

    public static void Seek(SafeFileHandle handle, long offset)
    {
        if (!SetFilePointerEx(handle, offset, out _, FileBegin))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"SetFilePointerEx failed (Win32 {err}).", err);
        }
    }

    public static uint GetBytesPerSector(string rootPath)
    {
        if (!GetDiskFreeSpace(rootPath, out _, out uint bps, out _, out _))
            return 4096;
        return bps == 0 ? 4096 : bps;
    }

    /// <summary>Round size up to multiple of alignment.</summary>
    public static long AlignUp(long value, int alignment)
        => (value + alignment - 1) / alignment * alignment;

    public static int AlignUp(int value, int alignment)
        => (value + alignment - 1) / alignment * alignment;
}
