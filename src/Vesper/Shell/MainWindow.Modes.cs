using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private PlaybackMode mode;
    private bool canChooseMode;
    private bool ReceiverMismatch => Devices.SelectedItem is Receiver receiver && !mode.SupportsReceiver(receiver.Kind);
    private bool IsProgressive => mode.IsProgressive();

    private void ToggleMode(object sender, RoutedEventArgs e)
    {
        if (Busy || !canChooseMode) return;
        ModePicker.IsOpen = true;
    }

    private void PickMode(object sender, RoutedEventArgs e)
    {
        ModePicker.IsOpen = false;
        if (Busy || !canChooseMode || sender is not Button { Tag: PlaybackMode choice, Visibility: Visibility.Visible }) return;
        ModeButton.Focus();
        mode = choice;
        UpdateMode();
        if (video?.IsYouTubePage == true) RefreshDetails();
    }

    private Button SelectedMode => ModeOptions.Children.OfType<Button>().Single(option => Equals(option.Tag, mode));

    private void ModeOpened(object? sender, EventArgs e) => SelectedMode.Focus();

    private void ModeKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Home or Key.End)
        {
            e.Handled = true;
            var choices = ModeOptions.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible);
            (e.Key == Key.Home ? choices.First() : choices.Last()).Focus();
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ModePicker.IsOpen = false;
        ModeButton.Focus();
    }

    private void UpdateMode()
    {
        bool youtube = video?.IsYouTubePage == true;
        bool adaptive = mode == PlaybackMode.Adaptive4K;
        bool highestQuality = youtube && mode == PlaybackMode.Direct;
        int available = 0;
        foreach (Button option in ModeOptions.Children)
        {
            var candidate = (PlaybackMode)option.Tag;
            bool supported = candidate.SupportsSource(video);
            option.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
            if (supported) available++;
            AutomationProperties.SetItemStatus(option, candidate == mode ? "Selected" : "");
        }
        canChooseMode = available > 1;
        AdaptiveIcon.Visibility = adaptive ? Visibility.Visible : Visibility.Collapsed;
        QualityIcon.Visibility = highestQuality ? Visibility.Visible : Visibility.Collapsed;
        ModeIcon.Visibility = adaptive || highestQuality ? Visibility.Collapsed : Visibility.Visible;
        DirectOption.Content = youtube ? "Highest quality" : "Direct play";
        AutomationProperties.SetHelpText(DirectOption, youtube ? "Downloads a temporary copy first" : "Original quality, no conversion");
        if (IsCapture)
        {
            ModePicker.IsOpen = false;
        }
        else if (!canChooseMode)
        {
            ModePicker.IsOpen = false;
            ModeTitle.Text = video!.IsPage ? "Web video" : "Direct link";
            ModeDetail.Text = video.IsPage ? "Downloads a temporary copy first" : "The TV opens the video link";
            ModeIcon.Data = (Geometry)FindResource("LinkOutline");
        }
        else
        {
            var selected = SelectedMode;
            ModeTitle.Text = (string)selected.Content;
            ModeDetail.Text = AutomationProperties.GetHelpText(selected);
            ModeIcon.Data = (Geometry)FindResource(mode switch
            {
                PlaybackMode.LowBandwidth => "WirelessOutline",
                PlaybackMode.Compact => "CompactOutline",
                PlaybackMode.Compatible => "CompatibleOutline",
                _ => "DirectOutline"
            });
        }
        ModeDetail.Visibility = mode == PlaybackMode.Direct && canChooseMode ? Visibility.Collapsed : Visibility.Visible;
        ModeButton.Focusable = ModeButton.IsTabStop = canChooseMode;
        ModeArrow.Visibility = canChooseMode ? Visibility.Visible : Visibility.Collapsed;
        Options.IsHitTestVisible = canChooseMode;
        RefreshPlay();
    }

    private void RefreshModeHint()
    {
        bool blocked = ReceiverMismatch;
        if (mode == PlaybackMode.Adaptive4K)
        {
            string hint = blocked ? $"Choose a DLNA TV or {DirectOption.Content}" : "NVIDIA · compressed · no seeking";
            if (ModeDetail.Text != hint)
            {
                ModeDetail.Text = hint;
                FrameworkElementAutomationPeer.FromElement(ModeDetail)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
        ModeDetail.SetResourceReference(ForegroundProperty, blocked ? "Accent" : "Muted");
        Play.ToolTip = blocked ? $"Adaptive 4K requires DLNA. Select a DLNA TV or choose {DirectOption.Content}." : null;
        ModeButton.ToolTip = Play.ToolTip ?? (mode == PlaybackMode.Adaptive4K ? AdaptiveOption.ToolTip : "Choose how to send this video");
        AutomationProperties.SetHelpText(ModeButton, mode == PlaybackMode.Adaptive4K ? (string)ModeButton.ToolTip : ModeDetail.Text);
    }
}
