using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Vesper.Player;

namespace Vesper;

public partial class CapturePicker
{
    private readonly Func<DesktopLayout> inspect;
    private readonly DispatcherTimer refreshDesktop = new() { Interval = TimeSpan.FromSeconds(2) };
    private ExtensionPage? page;
    private bool viaVesper;
    private bool previewWhenConnected;
    internal WirelessDisplay? WirelessPreview { get; private set; }

    private CaptureTarget? ExtensionSelection => page?.Action is ExtensionPage.SelectVirtual selection
        ? CaptureTarget.Extend(selection.Device, audio: false, outputId: selection.OutputId) : null;

    private void ChangeRoute(object sender, RoutedEventArgs e)
    {
        previewWhenConnected = false;
        viaVesper = !viaVesper;
        InspectDesktop(force: true);
    }

    private void InspectDesktop(bool force = false)
    {
        ExtensionPage next;
        try
        {
            var layout = inspect();
            next = viaVesper ? ExtensionPage.ForVirtual(layout) : ExtensionPage.ForWireless(layout);
        }
        catch (IOException ex) { next = ExtensionPage.Unavailable(ex.Message); }

        if (!force && next == page) return;
        page = next;
        Route.Text = viaVesper ? "DLNA  /  GOOGLE CAST" : "WINDOWS WIRELESS DISPLAY";
        SwitchRoute.Content = viaVesper ? "Use Windows wireless display" : "Use DLNA or Google Cast";
        ExtensionTitle.Text = next.Title;
        ExtensionTitle.ToolTip = next.Title;
        ExtensionText.Text = next.Description;
        ExtensionNote.Text = next.Note;
        Confirm.Content = next.Action.Label;
        Confirm.IsEnabled = true;

        if (previewWhenConnected && IsVisible && next.Action is ExtensionPage.PreviewWireless preview)
            ShowWirelessPreview(preview.Display);
    }

    private bool AcceptExtension()
    {
        // A refresh may have changed what the action means since it was drawn.
        var shown = page;
        InspectDesktop(force: true);
        if (page != shown) return false;

        switch (page?.Action)
        {
            case ExtensionPage.SelectVirtual:
                return true;
            case ExtensionPage.Link link:
                previewWhenConnected = Launch(link) && link == ExtensionPage.CastPanel;
                break;
            case ExtensionPage.PreviewWireless preview:
                ShowWirelessPreview(preview.Display);
                break;
            case ExtensionPage.ExtendWireless extend:
                ExtendWireless(extend.Id);
                break;
        }
        return false;
    }

    private void ExtendWireless(string id)
    {
        try
        {
            DesktopLayout.ExtendWireless(id);
            previewWhenConnected = true;
            InspectDesktop(force: true);
            if (page?.Action is ExtensionPage.ExtendWireless)
                ExtensionNote.Text = "Waiting for Windows. If the screen stays mirrored, select the TV in Display settings.";
        }
        catch (IOException ex) { ExtensionNote.Text = ex.Message; }
    }

    private void ShowWirelessPreview(WirelessDisplay tv)
    {
        WirelessPreview = tv;
        DialogResult = true;
    }

    private void OpenDisplaySettings(object sender, RoutedEventArgs e) => Launch(ExtensionPage.DisplaySettings);

    private bool Launch(ExtensionPage.Link link)
    {
        try
        {
            Process.Start(new ProcessStartInfo(link.Destination) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ExtensionNote.Text = link.Fallback;
            return false;
        }
    }
}
