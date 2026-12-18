using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Vesper;

/// <summary>A single Windows touch contact, independent of the mouse operating the preview.</summary>
internal sealed class WindowsTouch : IDisposable
{
    private const uint InRange = 2, InContact = 4, Canceled = 0x8000, Down = 0x10000, Update = 0x20000, Up = 0x40000;
    private const uint Touch = 2;
    private nint device;
    private Pixel position;
    internal bool Active { get; private set; }

    internal void Press(Pixel pixel)
    {
        const uint noFeedback = 3;
        if (device == 0) device = CreateSyntheticPointerDevice(Touch, 1, noFeedback);
        if (device == 0) throw new Win32Exception();
        Send(pixel, InRange | InContact | Down);
        position = pixel;
        Active = true;
    }

    internal void Move(Pixel pixel)
    {
        Send(pixel, InRange | InContact | Update);
        position = pixel;
    }

    internal void Release(Pixel pixel)
    {
        // Windows requires the release to have the exact position of the last update.
        Move(pixel);
        Send(position, Up);
        Active = false;
    }

    internal void Cancel()
    {
        if (!Active) return;
        Active = false;
        try { Send(position, Up | Canceled); }
        catch (Win32Exception) { /* A display change cancels all contacts in Windows. */ }
    }

    private void Send(Pixel pixel, uint flags)
    {
        const int notReady = 21;
        var contact = new PointerTypeInfo
        {
            Type = Touch,
            Contact = new TouchInfo
            {
                Pointer = new PointerInfo { Type = Touch, Id = 1, Flags = flags, Position = pixel }
            }
        };
        // Closely spaced packets can fall in the same Windows timestamp slot.
        for (int attempt = 0; ; attempt++)
        {
            if (InjectSyntheticPointerInput(device, ref contact, 1)) return;
            int error = Marshal.GetLastPInvokeError();
            if (error != notReady || attempt >= 2) throw new Win32Exception(error);
            Thread.Sleep(1);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Pixel(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, FrameId, Flags;
        public nint Source, Target;
        public Pixel Position, Metric, Raw, RawMetric;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChange;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchInfo
    {
        public PointerInfo Pointer;
        public uint Flags, Mask;
        public Pixel TopLeft, BottomRight, RawTopLeft, RawBottomRight;
        public uint Orientation, Pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerTypeInfo
    {
        public uint Type;
        public TouchInfo Contact;
    }

    public void Dispose()
    {
        Cancel();
        if (device != 0) DestroySyntheticPointerDevice(device);
        device = 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateSyntheticPointerDevice(uint type, uint maxCount, uint feedback);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(nint device, ref PointerTypeInfo pointer, uint count);
    [DllImport("user32.dll")] private static extern void DestroySyntheticPointerDevice(nint device);
}
