using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Vesper.Player;

namespace Vesper;

/// <summary>A bounded, local preview. The encoder never waits for a preview frame.</summary>
internal static class MonitorFrames
{
    internal const int FrameIntervalMs = 100;

    public static (int Width, int Height) Fit(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        double scale = Math.Min(1, Math.Min(960d / width, 720d / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    public static Task RunAsync(DesktopLayout.Output source, Action<ThumbnailBuffer, Pointer?> paint, CancellationToken ct,
        Func<bool>? interacting = null) =>
        Task.Factory.StartNew(() => Run(source, paint, ct, interacting), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // CreateDC belongs to its creating thread. Release every GDI object on
    // that same worker, including when a display disappears during capture.
    private static void Run(DesktopLayout.Output source, Action<ThumbnailBuffer, Pointer?> paint, CancellationToken ct, Func<bool>? interacting)
    {
        ct.ThrowIfCancellationRequested();
        nint previous = SetThreadDpiAwarenessContext(-4); // Per-monitor aware v2
        nint screen = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(source.Device) || !DesktopLayout.IsPreviewCurrent(source)) return;
            screen = CreateDCW(source.Device, source.Device, 0, 0);
            const int horizontalResolution = 8, verticalResolution = 10;
            if (screen == 0 || GetDeviceCaps(screen, horizontalResolution) != source.Width ||
                GetDeviceCaps(screen, verticalResolution) != source.Height)
                throw new IOException("Windows couldn’t open this display for preview.");

            var (width, height) = Fit(source.Width, source.Height);
            using var frame = new ThumbnailBuffer(screen, width, height);
            while (!ct.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                if (!DesktopLayout.IsPreviewCurrent(source)) return;
                frame.ScaleFrom(screen, source.Width, source.Height);
                ct.ThrowIfCancellationRequested();
                paint(frame, PointerPosition(source));
                int elapsed = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                int interval = interacting?.Invoke() == true ? 33 : FrameIntervalMs;
                if (ct.WaitHandle.WaitOne(Math.Max(8, interval - elapsed))) break;
            }
        }
        finally
        {
            if (screen != 0) DeleteDC(screen);
            if (previous != 0) SetThreadDpiAwarenessContext(previous);
        }
    }

    internal readonly record struct Pointer(double X, double Y);

    internal static Pointer? RelativePointer(DesktopLayout.Output source, int x, int y)
    {
        int left = x - source.X, top = y - source.Y;
        return left >= 0 && left < source.Width && top >= 0 && top < source.Height
            ? new Pointer((double)left / source.Width, (double)top / source.Height) : null;
    }

    private static Pointer? PointerPosition(DesktopLayout.Output source)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref cursor) && cursor.Flags == 1 ? RelativePointer(source, cursor.X, cursor.Y) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size, Flags;
        public nint Cursor;
        public int X, Y;
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDCW(string driver, string device, nint output, nint settings);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
