using Vesper.Player;

namespace Vesper;

/// <summary>The explanation and the one action offered for the current desktop layout.</summary>
internal sealed record ExtensionPage(string Title, string Description, string Note, ExtensionPage.Command Action)
{
    internal abstract record Command(string Label);
    internal sealed record SelectVirtual(string Device) : Command("Select extended screen");
    internal sealed record ExtendWireless(string Id) : Command("Extend desktop");
    internal sealed record PreviewWireless(WirelessDisplay Display) : Command("Show preview");
    internal sealed record Link(string Label, string Destination, string Fallback) : Command(Label);
    internal sealed record Retry() : Command("Try again");

    internal static readonly Link CastPanel = new("Open Windows Cast", "ms-settings-connectabledevices:devicediscovery",
        "Press Win + K to open Windows Cast.");
    internal static readonly Link DisplaySettings = new("Display settings", "ms-settings:display",
        "Open Settings → System → Display.");
    private static readonly Link DriverReleases = new("Get driver on GitHub",
        "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/latest",
        "Visit github.com/VirtualDrivers/Virtual-Display-Driver/releases.");

    internal static ExtensionPage Unavailable(string error) =>
        new("Check your displays", error, "You can also connect with Win + K.", new Retry());

    internal static ExtensionPage ForWireless(DesktopLayout layout)
    {
        if (layout.MultipleWireless)
            return new("Multiple wireless displays",
                "Select the TV in Windows Display settings and choose Extend desktop to this display.",
                "Windows manages these connections. Use Win + K to disconnect.", DisplaySettings);

        if (layout.Wireless is not { } tv)
            return new("Use your TV as another screen",
                "Open Screen Sharing on your TV. Choose it in Windows Cast, then return here to extend your desktop.",
                "Windows may mirror your screen and play PC audio on the TV as soon as you connect.", CastPanel);

        if (tv.Extended)
            return new(tv.Name,
                "Your desktop is extended. Open a small live preview on this PC to see the other screen and your pointer.",
                "The preview stays above other apps. Use Win + K to disconnect the TV.", new PreviewWireless(tv));

        return new(tv.Name, "Switch Windows to Extend so you can move windows to the TV and keep working on your PC.",
            "This changes the layout of connected displays. Use Win + K to disconnect.", new ExtendWireless(tv.Id));
    }

    internal static ExtensionPage ForVirtual(DesktopLayout layout)
    {
        if (layout.MultipleVirtual)
            return new("Choose one virtual display",
                "Several virtual displays are installed. Enable the one you want in Windows, then select it under Entire screen.",
                "Use Identify in Display settings to check the display number.", DisplaySettings);

        if (layout.VirtualNeedsSetup)
            return new("Check your virtual display",
                "Keep a physical monitor as your main screen. Select the virtual display in Windows and choose Extend desktop to this display.",
                "Vesper won’t share a primary or mirrored virtual display.", DisplaySettings);

        if (layout.VirtualDevice == null)
            return new("Add a virtual display",
                "Install Virtual Display Driver with the Virtual Driver Control app, then return here and refresh.",
                "Optional third-party driver. Setup needs administrator access and can change your screen layout.", DriverReleases);

        string description = layout.VirtualAttached
            ? "Vesper will share the existing virtual screen. Keep it extended in Windows. It stays connected when sharing stops."
            : "Start sharing to add a screen on the right of your desktop. Vesper disconnects it when you stop.";
        return new("Extend with Vesper", description,
            "A preview opens on this PC. Everything on the virtual screen is shared. PC audio starts off.",
            new SelectVirtual(layout.VirtualDevice));
    }
}
