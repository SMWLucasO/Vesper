using System.Runtime.InteropServices;

namespace Vesper.Player;

/// <summary>Windows Connecting and Configuring Displays (CCD), using active, non-virtual-mode paths.</summary>
internal sealed partial class WindowsDisplays : IDesktopDisplays
{
    internal static WindowsDisplays Instance { get; } = new();
    private const uint ActivePaths = 2;
    private const uint Miracast = 15;

    public DesktopLayout Read() => new(ReadActive(), VirtualDevices());

    internal static IReadOnlyList<DesktopLayout.Output> ReadActive()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Extending the desktop requires Windows.");
        // Hot-plug can change array sizes between these calls.
        const int insufficientBuffer = 122;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Check(GetDisplayConfigBufferSizes(ActivePaths, out uint pathCount, out uint modeCount));
            var paths = new DisplayPath[pathCount];
            var modes = new Mode[modeCount];
            int result = QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == insufficientBuffer) continue;
            Check(result);
            var active = new DesktopLayout.Output[pathCount];
            for (int i = 0; i < active.Length; i++)
            {
                const uint sourceMode = 1;
                uint index = paths[i].Source.ModeIndex;
                if (index >= modeCount || modes[index].Type != sourceMode)
                    throw new IOException("Windows is changing displays. Refresh in a moment.");
                active[i] = ReadOutput(paths[i], modes[index]);
            }
            return active;
        }
        throw new IOException("Windows is changing displays. Refresh in a moment.");
    }

    private static DesktopLayout.Output ReadOutput(DisplayPath path, Mode mode)
    {
        const uint getSourceName = 1, getTargetName = 2, getBaseType = 6;
        var source = new SourceName { Header = Header.For<SourceName>(getSourceName, path.Source) };
        Check(DisplayConfigGetDeviceInfo(ref source));

        // A Miracast dongle can report HDMI as the sink technology.
        var connector = new BaseType { Header = Header.For<BaseType>(getBaseType, path.Target) };
        bool wireless = path.Technology == Miracast ||
            (DisplayConfigGetDeviceInfo(ref connector) == 0 && connector.Technology == Miracast);
        var target = new TargetName { Header = Header.For<TargetName>(getTargetName, path.Target) };
        bool named = DisplayConfigGetDeviceInfo(ref target) == 0;
        string name = named && !string.IsNullOrWhiteSpace(target.Name) ? target.Name : "Wireless display";
        string id = $"{path.Target.Adapter.High}:{path.Target.Adapter.Low}:{path.Target.Id}:{target.Path}";
        return new(source.Device, id, name, wireless, mode.X, mode.Y, mode.Width, mode.Height);
    }

    internal static void ExtendWireless()
    {
        const uint extend = 4, validate = 0x40, apply = 0x80;
        // Use the Windows-saved layout for the currently connected monitors.
        Check(SetDisplayConfig(0, 0, 0, 0, validate | extend));
        Check(SetDisplayConfig(0, 0, 0, 0, apply | extend));
    }

    private static void Check(int error)
    {
        if (error != 0) throw new IOException($"Windows could not configure the displays (error {error}). Check the TV in Display settings.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Endpoint
    {
        public Luid Adapter;
        public uint Id, ModeIndex;
    }

    // DISPLAYCONFIG_PATH_INFO and DISPLAYCONFIG_MODE_INFO contain native unions.
    // Only the source mode's dimensions and absolute position are needed here.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DisplayPath
    {
        [FieldOffset(0)] public Endpoint Source;
        [FieldOffset(20)] public Endpoint Target;
        [FieldOffset(36)] public uint Technology;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Mode
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(16)] public int Width;
        [FieldOffset(20)] public int Height;
        [FieldOffset(28)] public int X;
        [FieldOffset(32)] public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Type;
        public int Size;
        public Luid Adapter;
        public uint Id;
        public static Header For<T>(uint type, Endpoint endpoint) where T : struct =>
            new() { Type = type, Size = Marshal.SizeOf<T>(), Adapter = endpoint.Adapter, Id = endpoint.Id };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BaseType { public Header Header; public uint Technology; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public Header Header;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount,
        [Out] DisplayPath[] paths, ref uint modeCount, [Out] Mode[] modes, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName source);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref BaseType target);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName target);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint paths, nint pathArray, uint modes, nint modeArray, uint flags);
}
