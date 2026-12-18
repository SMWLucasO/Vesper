using System.Runtime.InteropServices;

namespace Vesper.Player;

internal sealed partial class WindowsDisplays
{
    // Match the MttVDD adapter, never a user-editable monitor name or an
    // arbitrary secondary display. Inactive adapters have no HMONITOR yet.
    private static List<string> VirtualDevices()
    {
        var devices = new List<string>();
        var adapter = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint index = 0; EnumDisplayDevicesW(null, index, ref adapter, 0); index++)
        {
            if (adapter.Description.Equals("Virtual Display Driver", StringComparison.OrdinalIgnoreCase) ||
                adapter.HardwareId.Equals(@"ROOT\MttVDD", StringComparison.OrdinalIgnoreCase) ||
                adapter.HardwareId.Equals("MttVDD", StringComparison.OrdinalIgnoreCase))
                devices.Add(adapter.Device);
        }
        return devices;
    }

    public nint Monitor(DesktopLayout.Output output)
    {
        nint selected = 0;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (!MatchesMonitor(monitor, output.Device)) return true;
            selected = monitor;
            return false;
        }, 0);
        return selected;
    }

    internal static bool MatchesMonitor(nint monitor, string expected, bool allowPrimary = false)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor, ref info) && (allowPrimary || (info.Flags & 1) == 0) && info.Device == expected;
    }

    private const uint Position = 0x20, Width = 0x80000, Height = 0x100000, Frequency = 0x400000;

    public void Attach(string device, int x, int y)
    {
        // Use the encoder's native size if the driver offers it. Otherwise
        // let Windows choose the monitor's preferred mode.
        var mode = new DeviceMode
        {
            Size = (ushort)Marshal.SizeOf<DeviceMode>(),
            Fields = Position | Width | Height | Frequency,
            X = x,
            Y = y,
            Width = 1920,
            Height = 1080,
            Frequency = 60
        };
        const uint test = 2;
        if (ChangeDisplaySettingsExW(device, ref mode, 0, test, 0) != 0)
            mode = new DeviceMode { Size = mode.Size, Fields = Position, X = x, Y = y };
        Apply(device, ref mode);
    }

    public void Detach(string device)
    {
        var mode = new DeviceMode { Size = (ushort)Marshal.SizeOf<DeviceMode>(), Fields = Position | Width | Height };
        Apply(device, ref mode);
    }

    private static void Apply(string device, ref DeviceMode mode)
    {
        // Flags = 0 changes the running desktop only, without saving a new default.
        int result = ChangeDisplaySettingsExW(device, ref mode, 0, 0, 0);
        if (result != 0)
            throw new IOException($"Windows could not change the virtual display (code {result}). Open Display settings to adjust it.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string HardwareId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    // Display branch of DEVMODEW, excluding the printer union and color data.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DeviceMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Frequency;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice adapter, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ChangeDisplaySettingsExW(string device, ref DeviceMode mode, nint window, uint flags, nint data);
}
