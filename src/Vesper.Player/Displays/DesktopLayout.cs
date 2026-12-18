namespace Vesper.Player;

public sealed record WirelessDisplay(string Id, string Name, bool Extended);

/// <summary>One desktop snapshot. Reading it never connects to a receiver or changes the desktop.</summary>
public sealed class DesktopLayout
{
    public sealed record Output(string Device, string Id, string Name, bool Wireless, int X, int Y, int Width, int Height)
    {
        public bool Primary => X == 0 && Y == 0;
    }

    internal IReadOnlyList<Output> Outputs { get; }
    public WirelessDisplay? Wireless { get; }
    public bool MultipleWireless { get; }
    public string? VirtualDevice { get; }
    private Output? VirtualPath => VirtualDevice == null ? null : Outputs.FirstOrDefault(o => o.Device == VirtualDevice);
    public bool VirtualAttached => VirtualPath != null;
    public bool VirtualNeedsSetup => VirtualPath is { } path && (path.Primary || !IsIndependent(path));
    public bool MultipleVirtual { get; }

    internal DesktopLayout(IReadOnlyList<Output> outputs, IReadOnlyList<string> virtualDevices)
    {
        Outputs = outputs;
        var receivers = outputs.Where(o => o.Wireless).ToArray();
        MultipleWireless = receivers.Length > 1;
        if (receivers is [var receiver])
            Wireless = new(receiver.Id, receiver.Name, outputs.Count > 1 && IsIndependent(receiver));

        MultipleVirtual = virtualDevices.Count > 1;
        VirtualDevice = virtualDevices.Count == 1 ? virtualDevices[0] : null;
    }

    // Cloned paths may use different GDI device names. Compare desktop positions too.
    private bool IsIndependent(Output source) =>
        Outputs.Count(o => o.Device == source.Device || (o.X == source.X && o.Y == source.Y)) == 1;

    // Bind a preview to the original display path. Coordinates alone can be
    // reused by another monitor after a disconnect or a layout change.
    public Output? PreviewFor(WirelessDisplay tv) =>
        Wireless is { Extended: true } connected && connected.Id == tv.Id
            ? Outputs.Single(o => o.Wireless) : null;

    public Output? PreviewFor(CaptureTarget selection)
    {
        if (selection.Kind == CaptureKind.ExtendedDesktop)
            return selection.VirtualDevice == VirtualDevice && !VirtualNeedsSetup ? VirtualPath : null;
        if (selection.Kind != CaptureKind.Monitor || selection.Handle == 0) return null;
        return Outputs.FirstOrDefault(o => IsIndependent(o) &&
            WindowsDisplays.MatchesMonitor(selection.Handle, o.Device, allowPrimary: true));
    }

    public bool CanPreview(Output source) =>
        Outputs.Contains(source) && IsIndependent(source) && source.Width > 0 && source.Height > 0;

    internal Output? VirtualOutput(string expected)
    {
        if (expected != VirtualDevice)
            throw new IOException("The virtual display changed. Open Extend and select it again.");
        if (VirtualNeedsSetup)
            throw new IOException("Set the virtual display to Extend and keep a physical screen as your main display in Windows.");
        return VirtualPath;
    }

    internal void ValidateWirelessChange(string expected)
    {
        if (Wireless?.Id != expected || Wireless.Extended)
            throw new IOException("The wireless connection changed. Refresh and check the display.");
        // Windows' Extend command applies to the whole desktop. Preserve existing
        // physical mirror groups and let the user arrange those in Settings.
        var local = Outputs.Where(o => !o.Wireless).ToArray();
        if (local.Length == 0 || local.DistinctBy(o => (o.X, o.Y)).Count() != local.Length)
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
