using System.Runtime.InteropServices;

namespace SSDMark.Benchmark;

internal sealed class AlignedBuffer : IDisposable
{
    private IntPtr _raw;
    private bool _disposed;

    public IntPtr Pointer { get; }
    public int Size { get; }

    public AlignedBuffer(int size, int alignment)
    {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        if (alignment <= 0 || (alignment & (alignment - 1)) != 0)
            alignment = 4096;

        Size = size;
        _raw = Marshal.AllocHGlobal(size + alignment);
        long addr = _raw.ToInt64();
        long aligned = (addr + alignment - 1) & ~(alignment - 1L);
        Pointer = new IntPtr(aligned);
    }

    public void FillRandom(Random rng)
    {
        unsafe
        {
            rng.NextBytes(new Span<byte>((void*)Pointer, Size));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_raw != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_raw);
            _raw = IntPtr.Zero;
        }
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    ~AlignedBuffer() => Dispose();
}
