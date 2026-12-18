using System.Runtime.InteropServices;

namespace Vesper.Player;

/// <summary>A connected Windows monitor and its bounds in desktop coordinates.</summary>
public sealed record DisplayMonitor(nint Handle, string Device, bool Primary, int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public static IReadOnlyList<DisplayMonitor> Enumerate()
    {
        var monitors = new List<DisplayMonitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            if (FromHandle(handle) is { } monitor) monitors.Add(monitor);
            return true;
        }, 0);
        return monitors;
    }

    internal static DisplayMonitor? FromHandle(nint handle)
    {
        const uint primary = 1;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == 0 || !GetMonitorInfoW(handle, ref info) || info.Right <= info.Left || info.Bottom <= info.Top)
            return null;
        return new(handle, info.Device, (info.Flags & primary) != 0, info.Left, info.Top, info.Right, info.Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
}
