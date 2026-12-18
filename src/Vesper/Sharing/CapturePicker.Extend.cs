using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Vesper.Player;

namespace Vesper;

internal sealed record ExtensionStatus(WirelessDisplay? Wireless = null, string? Device = null, bool Attached = false,
    bool MultipleWireless = false, bool MultipleVirtual = false, bool NeedsSetup = false, string? Error = null)
{
    internal static ExtensionStatus Read()
    {
        try
        {
            var layout = DesktopLayout.Read();
            return new(layout.Wireless, layout.VirtualDevice, layout.VirtualAttached,
                layout.MultipleWireless, layout.MultipleVirtual, layout.VirtualNeedsSetup);
        }
        catch (IOException ex) { return new(Error: ex.Message); }
    }
}

public partial class CapturePicker
{
    private const string CastPanel = "ms-settings-connectabledevices:devicediscovery";
    private const string DisplaySettings = "ms-settings:display";
    private const string DriverReleases = "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/latest";
    private readonly Func<ExtensionStatus> inspect;
    private readonly DispatcherTimer refreshDesktop = new() { Interval = TimeSpan.FromSeconds(2) };
    private ExtensionStatus? desktop;
    private bool viaVesper;
    private bool previewWhenConnected;
    internal WirelessDisplay? WirelessPreview { get; private set; }

    private CaptureTarget? ExtensionSelection => viaVesper && desktop is { Device: { } device, NeedsSetup: false }
        ? CaptureTarget.Extend(device, audio: false) : null;

    private void ChangeRoute(object sender, RoutedEventArgs e)
    {
        previewWhenConnected = false;
        viaVesper = !viaVesper;
        InspectDesktop(force: true);
    }

    private void InspectDesktop(bool force = false)
    {
        var next = inspect();
        if (!force && next == desktop) return;
        desktop = next;
        Route.Text = viaVesper ? "DLNA  /  GOOGLE CAST" : "WINDOWS WIRELESS DISPLAY";
        SwitchRoute.Content = viaVesper ? "Use Windows wireless display" : "Use DLNA or Google Cast";
        Confirm.IsEnabled = true;
        if (next.Error != null)
            Describe("Check your displays", next.Error, "You can also connect with Win + K.", "Try again");
        else if (viaVesper) DescribeVirtual(next);
        else if (next.MultipleWireless)
            Describe("Multiple wireless displays", "Select the TV in Windows Display settings and choose Extend desktop to this display.",
                "Windows manages these connections. Use Win + K to disconnect.", "Display settings");
        else if (next.Wireless is not { } tv)
            Describe("Use your TV as another screen",
                "Open Screen Sharing on your TV. Choose it in Windows Cast, then return here to extend your desktop.",
                "Windows may mirror your screen and play PC audio on the TV as soon as you connect.", "Open Windows Cast");
        else if (tv.Extended)
        {
            Describe(tv.Name, "Your desktop is extended. Open a small live preview on this PC to see the other screen and your pointer.",
                "The preview stays above other apps. Use Win + K to disconnect the TV.", "Show preview");
            if (previewWhenConnected && IsVisible) ShowWirelessPreview(tv);
        }
        else
            Describe(tv.Name, "Switch Windows to Extend so you can move windows to the TV and keep working on your PC.",
                "This changes the layout of connected displays. Use Win + K to disconnect.", "Extend desktop");
    }

    private void DescribeVirtual(ExtensionStatus status)
    {
        if (status.MultipleVirtual)
            Describe("Choose one virtual display", "Several virtual displays are installed. Enable the one you want in Windows, then select it under Entire screen.",
                "Use Identify in Display settings to check the display number.", "Display settings");
        else if (status.NeedsSetup)
            Describe("Check your virtual display", "Keep a physical monitor as your main screen. Select the virtual display in Windows and choose Extend desktop to this display.",
                "Vesper won’t share a primary or mirrored virtual display.", "Display settings");
        else if (status.Device == null)
            Describe("Add a virtual display", "Install Virtual Display Driver with the Virtual Driver Control app, then return here and refresh.",
                "Optional third-party driver. Setup needs administrator access and can change your screen layout.", "Get driver on GitHub");
        else
            Describe("Extend with Vesper", status.Attached
                    ? "Vesper will share the existing virtual screen. Keep it extended in Windows. It stays connected when sharing stops."
                    : "Start sharing to add a screen on the right of your desktop. Vesper disconnects it when you stop.",
                "A preview opens on this PC. Everything on the virtual screen is shared. PC audio starts off.", "Select extended screen");
    }

    private void Describe(string title, string text, string note, string action)
    {
        ExtensionTitle.Text = title;
        ExtensionTitle.ToolTip = title;
        ExtensionText.Text = text;
        ExtensionNote.Text = note;
        Confirm.Content = action;
    }

    private bool AcceptExtension()
    {
        // A refresh may have changed what the action means since it was drawn.
        var shown = desktop;
        InspectDesktop(force: true);
        if (desktop != shown || desktop is not { Error: null } status) return false;
        if (ExtensionSelection != null) return true;
        if (viaVesper) Launch(status.MultipleVirtual || status.NeedsSetup ? DisplaySettings : DriverReleases);
        else if (status.MultipleWireless) Launch(DisplaySettings);
        else if (status.Wireless is { Extended: true } wireless) ShowWirelessPreview(wireless);
        else if (status.Wireless is { Extended: false } tv)
        {
            try
            {
                DesktopLayout.ExtendWireless(tv.Id);
                previewWhenConnected = true;
                InspectDesktop(force: true);
                if (desktop?.Wireless?.Extended != true)
                    ExtensionNote.Text = "Waiting for Windows. If the screen stays mirrored, press Win + P and choose Extend.";
            }
            catch (IOException ex) { ExtensionNote.Text = ex.Message; }
        }
        else
        {
            previewWhenConnected = true;
            Launch(CastPanel);
        }
        return false;
    }

    private void ShowWirelessPreview(WirelessDisplay tv)
    {
        WirelessPreview = tv;
        DialogResult = true;
    }

    private void OpenDisplaySettings(object sender, RoutedEventArgs e) => Launch(DisplaySettings);

    private void Launch(string destination)
    {
        try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ExtensionNote.Text = destination switch
            {
                CastPanel => "Press Win + K to open Windows Cast.",
                DisplaySettings => "Open Settings → System → Display.",
                _ => "Visit github.com/VirtualDrivers/Virtual-Display-Driver/releases."
            };
        }
    }
}
