using System.IO;
using System.Windows;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private DesktopPreview? preview;
    private DesktopLayout.Output? streamDisplay;

    private void EndStreamPreview()
    {
        PreviewButton.Visibility = Visibility.Collapsed;
        if (streamDisplay != null) preview?.Close();
        streamDisplay = null;
    }

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        if (streamDisplay != null && preview != null) preview.Close();
        else if (video?.Capture is { } target) ShowStreamPreview(target);
    }

    private void ShowStreamPreview(CaptureTarget target)
    {
        OpenPreview(layout => layout.PreviewFor(target), target.Label, forStream: true);
    }

    private void ShowWirelessPreview(WirelessDisplay tv)
    {
        OpenPreview(layout => layout.PreviewFor(tv), tv.Name, forStream: false);
    }

    private void OpenPreview(Func<DesktopLayout, DesktopLayout.Output?> select, string title, bool forStream)
    {
        try
        {
            var source = select(DesktopLayout.Read());
            if (source == null || (forStream && streamDisplay != null && source != streamDisplay))
            {
                Warn("Preview unavailable. Check the selected display in Windows.");
                return;
            }

            preview?.Close();
            if (forStream) streamDisplay = source;
            // Keep this window independent so minimizing the player leaves it visible.
            bool interactive = !forStream || video?.Capture?.Kind == CaptureKind.ExtendedDesktop;
            var window = new DesktopPreview(source, title, interactive);
            if (forStream && liveAudio != null)
            {
                window.SetAudioState(liveAudio.Enabled);
                if (displayAudioState is { } state) window.SetAudioHint(ShareAudioText.Hint(state));
                window.AudioChanged += enabled =>
                {
                    if (preview != window || liveAudio == null) return;
                    liveAudio.Enabled = enabled;
                    RefreshLiveAudio();
                };
            }
            window.Failed += Warn;
            window.Closed += (_, _) =>
            {
                if (preview == window) preview = null;
            };
            preview = window;
            window.Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Warn("Couldn’t open the local preview. Check the display in Windows.");
        }
    }
}
