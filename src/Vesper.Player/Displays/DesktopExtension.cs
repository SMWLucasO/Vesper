namespace Vesper.Player;

/// <summary>Owns only the virtual output attached by this playback session.</summary>
internal sealed class DesktopExtension : IDisposable
{
    private const int MonitorAttempts = 40;
    private static readonly TimeSpan MonitorRetryDelay = TimeSpan.FromMilliseconds(150);
    private readonly IDesktopDisplays displays;
    private readonly string device;
    private bool attachedHere;
    private string? outputId;
    public CaptureTarget Target { get; private set; }

    private DesktopExtension(IDesktopDisplays displays, CaptureTarget selection)
    {
        this.displays = displays;
        device = selection.VirtualDevice ?? throw new ArgumentException("Choose a virtual display.", nameof(selection));
        outputId = selection.VirtualOutputId;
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
        if (ReadCurrentOutput(layout) == null)
        {
            var edge = layout.Outputs.MaxBy(o => o.Right)
                ?? throw new IOException("Connect your main display before extending the desktop.");
            ct.ThrowIfCancellationRequested();
            displays.Attach(device, edge.Right, edge.Y);
            attachedHere = true;
        }

        // Windows reports the display path before it creates the HMONITOR.
        // Pin the first path even while waiting for the handle.
        for (int attempt = 0; attempt < MonitorAttempts; attempt++)
        {
            if (attempt > 0) await Task.Delay(MonitorRetryDelay, ct);
            var output = ReadCurrentOutput(displays.Read());
            ct.ThrowIfCancellationRequested();
            if (output == null) continue;

            var handle = displays.Monitor(output);
            if (handle == 0) continue;
            Target = Target with { Kind = CaptureKind.Monitor, Handle = handle };
            CheckHealth();
            return;
        }
        throw new IOException("The virtual display did not appear. Choose Extend in Windows Display settings and try again.");
    }

    private DesktopLayout.Output? ReadCurrentOutput(DesktopLayout layout)
    {
        var output = layout.VirtualOutput(device);
        outputId ??= output?.Id;
        if (output?.Id != outputId)
            throw new IOException("The extended display changed. Sharing stopped.");
        return output;
    }

    internal void CheckHealth()
    {
        var output = ReadCurrentOutput(displays.Read());
        if (output == null || displays.Monitor(output) != Target.Handle)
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
        if (output?.Id == outputId)
            displays.Detach(device);
    }
}
