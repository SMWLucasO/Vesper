namespace Vesper.Player;

public sealed record WirelessDisplay(string Id, string Name, bool Extended);

/// <summary>One desktop snapshot. Reading it never connects to a receiver or changes the desktop.</summary>
public sealed class DesktopLayout
{
    public sealed record Output(string Device, string Id, string Name, bool Wireless, int X, int Y, int Width, int Height)
    {
        internal int Right => X + Width;
        public bool Primary => X == 0 && Y == 0;
    }

    private readonly Output? wirelessPath;
    private readonly Output? virtualPath;

    internal IReadOnlyList<Output> Outputs { get; }
    public WirelessDisplay? Wireless { get; }
    public bool MultipleWireless { get; }
    public string? VirtualDevice { get; }
    public string? VirtualOutputId => virtualPath?.Id;
    public bool VirtualAttached => virtualPath != null;
    public bool VirtualNeedsSetup { get; }
    public bool MultipleVirtual { get; }

    // Windows' global Extend preset is only appropriate for one PC screen and its mirrored TV.
    public bool CanExtendWireless => Wireless is { Extended: false } && Outputs.Count == 2 &&
        Outputs.Any(o => !o.Wireless && o.Primary);

    internal DesktopLayout(IReadOnlyList<Output> outputs, IReadOnlyList<string> virtualDevices)
    {
        Outputs = outputs;
        var receivers = outputs.Where(o => o.Wireless).ToArray();
        MultipleWireless = receivers.Length > 1;
        if (receivers is [var receiver])
        {
            wirelessPath = receiver;
            Wireless = new(receiver.Id, receiver.Name, outputs.Count > 1 && IsIndependent(outputs, receiver));
        }

        MultipleVirtual = virtualDevices.Count > 1;
        if (virtualDevices is [var device])
        {
            VirtualDevice = device;
            virtualPath = outputs.FirstOrDefault(o => o.Device == device);
            VirtualNeedsSetup = virtualPath != null && (virtualPath.Primary || !IsIndependent(outputs, virtualPath));
        }
    }

    // Cloned paths may use different GDI device names. Compare desktop positions too.
    private static bool IsIndependent(IReadOnlyList<Output> outputs, Output source) =>
        outputs.Count(o => o.Device == source.Device || (o.X == source.X && o.Y == source.Y)) == 1;

    // Bind a preview to the original display path. Coordinates alone can be
    // reused by another monitor after a disconnect or a layout change.
    public Output? PreviewFor(WirelessDisplay tv) =>
        Wireless is { Extended: true } connected && connected.Id == tv.Id ? wirelessPath : null;

    public Output? PreviewFor(CaptureTarget selection)
    {
        if (selection.Kind == CaptureKind.ExtendedDesktop)
        {
            if (selection.VirtualDevice != VirtualDevice || VirtualNeedsSetup) return null;
            if (selection.VirtualOutputId is { } id && id != VirtualOutputId) return null;
            return virtualPath;
        }
        if (selection.Kind != CaptureKind.Monitor || DisplayMonitor.FromHandle(selection.Handle) is not { } monitor)
            return null;
        var output = Outputs.FirstOrDefault(o => o.Device == monitor.Device);
        return output != null && CanPreview(output) ? output : null;
    }

    public bool CanPreview(Output source) => CanPreview(Outputs, source);

    // Check the live paths before each frame without scanning installed and inactive adapters.
    public static bool IsPreviewCurrent(Output source) => CanPreview(WindowsDisplays.ReadActive(), source);

    // Synthetic touch is relative to the upper-left of the virtual desktop. A monitor
    // above or to the left of the primary moves that origin away from (0, 0).
    public static (int X, int Y)? PreviewInputOrigin(Output source) =>
        PreviewInputOrigin(WindowsDisplays.ReadActive(), source);

    internal static (int X, int Y)? PreviewInputOrigin(IReadOnlyList<Output> outputs, Output source) =>
        CanPreview(outputs, source) ? (outputs.Min(o => o.X), outputs.Min(o => o.Y)) : null;

    private static bool CanPreview(IReadOnlyList<Output> outputs, Output source) =>
        source.Width > 0 && source.Height > 0 && outputs.Contains(source) && IsIndependent(outputs, source);

    internal Output? VirtualOutput(string expected)
    {
        if (expected != VirtualDevice)
            throw new IOException("The virtual display changed. Open Extend and select it again.");
        if (VirtualNeedsSetup)
            throw new IOException("Set the virtual display to Extend and keep a physical screen as your main display in Windows.");
        return virtualPath;
    }

    internal void ValidateWirelessChange(string expected)
    {
        if (Wireless?.Id != expected || Wireless.Extended)
            throw new IOException("The wireless connection changed. Refresh and check the display.");
        if (!CanExtendWireless)
            throw new IOException("Use Windows Display settings to extend just the TV and keep your other displays as they are.");
    }

    public static DesktopLayout Read() => WindowsDisplays.Instance.Read();

    public static void ExtendWireless(string expected)
    {
        Read().ValidateWirelessChange(expected);
        WindowsDisplays.ExtendWireless();
    }
}

internal interface IDesktopDisplays
{
    DesktopLayout Read();
    void Attach(string device, int x, int y);
    void Detach(string device);
    nint Monitor(DesktopLayout.Output output);
}
