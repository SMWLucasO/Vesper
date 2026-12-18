namespace Vesper.Player;

/// <summary>Owns only the virtual output attached by this playback session.</summary>
internal sealed class DesktopExtension : IDisposable
{
    private readonly IDesktopDisplays displays;
    private readonly string device;
    private bool attachedHere;
    private string? outputId;
    public CaptureTarget Target { get; private set; }

    private DesktopExtension(IDesktopDisplays displays, CaptureTarget selection)
    {
        this.displays = displays;
        device = selection.VirtualDevice ?? throw new ArgumentException("Choose a virtual display.");
        Target = selection;
    }

    internal static async Task<DesktopExtension> OpenAsync(IDesktopDisplays displays,
        CaptureTarget selection, CancellationToken ct)
    {
        var session = new DesktopExtension(displays, selection);
        try
        {
            await session.ConnectAsync(ct);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var layout = displays.Read();
        if (layout.VirtualOutput(device) == null)
        {
            var edge = layout.Outputs.MaxBy(o => o.X + o.Width)
                ?? throw new IOException("Connect your main display before extending the desktop.");
            ct.ThrowIfCancellationRequested();
            displays.Attach(device, edge.X + edge.Width, edge.Y);
            attachedHere = true;
        }

        // CCD often reports the path before Windows creates its matching HMONITOR.
        for (int attempt = 0; attempt < 40; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var output = displays.Read().VirtualOutput(device);
            if (output != null)
            {
                var handle = displays.Monitor(output);
                if (handle != 0)
                {
                    outputId = output.Id;
                    Target = Target with { Kind = CaptureKind.Monitor, Handle = handle };
                    return;
                }
            }
            await Task.Delay(150, ct);
        }
        throw new IOException("The virtual display did not appear. Choose Extend in Windows Display settings and try again.");
    }

    internal void CheckHealth()
    {
        var output = displays.Read().VirtualOutput(device);
        if (output == null || output.Id != outputId || displays.Monitor(output) != Target.Handle)
            throw new IOException("The extended display changed. Sharing stopped.");
    }

    public void Dispose()
    {
        if (!attachedHere) return;
        attachedHere = false;
        // Never disconnect another display if the user reconfigured the desktop.
        var layout = displays.Read();
        if (layout.VirtualDevice != device || layout.VirtualNeedsSetup) return;
        var output = layout.VirtualOutput(device);
        // A cancelled attachment may still be waiting for its first display path.
        if (outputId == null || output?.Id == outputId)
            displays.Detach(device);
    }
}
