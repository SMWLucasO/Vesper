using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vesper;
using Vesper.Player;
using Output = Vesper.Player.DesktopLayout.Output;

// Feed the picker synthetic Windows layouts without querying or changing the runner's desktop.
internal sealed class ExtensionChecks
{
    private const string Device = @"\\.\DISPLAY3";
    private static readonly Output Main = new("main", "pc", "PC", false, 0, 0, 1920, 1080);
    private static readonly Output Tv = new("wireless", "tv", "Living room TV", true, 0, 0, 1920, 1080);
    private static readonly Output Virtual = new(Device, "virtual", "VDD", false, 1920, 0, 1920, 1080);
    private DesktopLayout? layout = new([Main], []);

    internal DesktopLayout Read() => layout ?? throw new IOException("Layout unavailable");

    internal CaptureTarget Verify(CapturePicker picker, Action<string, int?> draw)
    {
        void Refresh(DesktopLayout? next)
        {
            layout = next;
            picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void ExpectNoCapture(string action)
        {
            if (picker.Selection != null || picker.Confirm.Content as string != action || !picker.Confirm.IsEnabled)
                throw new InvalidOperationException($"Expected '{action}' without a capture selection.");
        }

        // Verify the exact SetThreadExecutionState flags without issuing any power requests.
        const uint keepSystemAwake = 0x80000001, keepDisplayAwake = 0x80000003;
        if (MainWindow.PlaybackRequirements(CaptureKind.ExtendedDesktop) != keepSystemAwake ||
            MainWindow.PlaybackRequirements(null) != keepSystemAwake ||
            MainWindow.PlaybackRequirements(CaptureKind.Monitor) != keepDisplayAwake ||
            MainWindow.PlaybackRequirements(CaptureKind.Window) != keepDisplayAwake)
            throw new InvalidOperationException("Extending the desktop must not wake physical monitors.");

        picker.Extend.IsChecked = true;
        draw("extend", null);
        ExpectNoCapture("Open Windows Cast");
        if (picker.Sources.Items.Count != 0 || picker.Audio.Visibility != Visibility.Collapsed ||
            picker.Extension.Visibility != Visibility.Visible)
            throw new InvalidOperationException("The Extend tab must never begin capturing the current display.");

        Refresh(new([Main, Tv, Tv with { Id = "other" }], []));
        ExpectNoCapture("Display settings");
        Refresh(new([Main, Virtual, Tv], [Device]));
        ExpectNoCapture("Display settings");
        Refresh(new([Main, Tv], []));
        ExpectNoCapture("Extend desktop");
        Refresh(new([Main, Tv with { X = 1920 }], []));
        draw("extend-connected", 390);
        ExpectNoCapture("Show preview");

        picker.SwitchRoute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        draw("extend-setup", null);
        ExpectNoCapture("Get driver on GitHub");
        Refresh(new([Main], [Device]));
        draw("extend-temporary", null);
        if (picker.Confirm.Content as string != "Use temporary screen" || picker.Selection?.VirtualOutputId != null)
            throw new InvalidOperationException("A temporary display must be an explicit choice.");
        if (picker.Selection is not { Kind: CaptureKind.ExtendedDesktop, IncludeAudio: false, Handle: 0 } extension ||
            extension.VirtualDevice != Device)
            throw new InvalidOperationException("Selecting virtual output should defer creation and start muted.");

        // Even when the button label is identical, a new target requires a second click.
        layout = new([Main], ["other"]);
        picker.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Selection?.VirtualDevice != "other" || picker.DialogResult == true)
            throw new InvalidOperationException("The picker accepted an unseen replacement display.");

        Refresh(new([Main, Virtual], [Device]));
        draw("extend-virtual", null);
        if (picker.Selection?.VirtualOutputId != Virtual.Id || !picker.ExtensionText.Text.Contains("stays connected"))
            throw new InvalidOperationException("An existing desktop must be preserved after sharing.");
        layout = new([Main, Virtual with { Id = "replacement" }], [Device]);
        picker.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Selection?.VirtualOutputId != "replacement" || picker.DialogResult == true)
            throw new InvalidOperationException("A replacement with the same device name requires another confirmation.");
        Refresh(new([Main, Virtual with { X = 0 }], [Device]));
        ExpectNoCapture("Display settings");
        Refresh(new([Main], [Device, "other"]));
        ExpectNoCapture("Display settings");
        Refresh(null);
        ExpectNoCapture("Try again");
        layout = new([Main], [Device]);
        picker.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Selection?.VirtualDevice != Device || picker.DialogResult == true)
            throw new InvalidOperationException("Retry must refresh the layout without accepting a selection.");
        return extension;
    }
}
