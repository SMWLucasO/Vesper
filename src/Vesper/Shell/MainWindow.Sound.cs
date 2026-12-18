using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Vesper.Core;
using Vesper.Dlna;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private readonly TvAudioController tvAudio;
    private bool syncingSound;
    private bool draggingVolume;
    private LiveAudio? liveAudio;
    private bool SoundOpen => SoundPanel.Visibility == Visibility.Visible;
    private CaptureVolume? ShareVolume => video?.Capture is { } target && (liveAudio?.Enabled ?? target.IncludeAudio)
        ? target.Volume : null;
    private Receiver? SoundReceiver => Devices.SelectedItem is Receiver device && TvAudio.IsSupported(device) ? device : null;

    private void ToggleLiveAudio(object sender, RoutedEventArgs e)
    {
        if (liveAudio == null) return;
        liveAudio.Enabled = LiveAudioToggle.IsChecked == true;
        RefreshLiveAudio();
    }

    private void RefreshLiveAudio()
    {
        if (video?.Capture is not { } target) return;
        bool enabled = liveAudio?.Enabled ?? target.IncludeAudio;
        var text = ShareAudioText.For(target.AudioScope);
        LiveAudioToggle.Content = text.During;
        LiveAudioToggle.IsChecked = enabled;
        string help = text == ShareAudioText.Screen ? ShareAudioText.ScreenHelp : text.Description;
        LiveAudioToggle.ToolTip = help;
        AutomationProperties.SetHelpText(LiveAudioToggle, help);
        string sound = !enabled ? "Audio off" : target.AudioScope switch
        {
            CaptureAudioScope.Application => "App audio on",
            CaptureAudioScope.ExtendedDisplay => "Audio on",
            _ => "All PC audio on"
        };
        VideoDetail.Text = $"{ShareFormat}   ·   {sound}";
        if (streamDisplay != null) preview?.SetAudioState(liveAudio?.Enabled);
        if (target.AudioScope == CaptureAudioScope.ExtendedDisplay && enabled && liveAudio != null)
            ShowDisplayAudio(liveAudio.DisplayState);
        else
            ClearDisplayAudio();
        RefreshSoundButton();
        RefreshAudio();
    }

    private DisplayAudioState? displayAudioState;

    internal void ShowDisplayAudio(DisplayAudioState state)
    {
        displayAudioState = state;
        var hint = ShareAudioText.Hint(state);
        VideoDetail.Text = hint ?? $"{ShareFormat}   ·   Audio on";
        bool offerFirefox = state is DisplayAudioState.SharedFirefox or DisplayAudioState.PartialFirefox
            or DisplayAudioState.Waiting;
        OpenTvFirefox.Visibility = offerFirefox && TvFirefox.Available ? Visibility.Visible : Visibility.Collapsed;
        if (streamDisplay != null) preview?.SetAudioHint(hint);
    }

    private void ClearDisplayAudio()
    {
        displayAudioState = null;
        OpenTvFirefox.Visibility = Visibility.Collapsed;
        if (streamDisplay != null) preview?.SetAudioHint(null);
    }

    private async void LaunchTvFirefox(object sender, RoutedEventArgs e)
    {
        OpenTvFirefox.IsEnabled = false;
        try
        {
            bool isolated = await TvFirefox.OpenAsync(lifetime.Token);
            if (!closing) Warn(isolated
                ? "Move TV Firefox to the extended screen and start playback."
                : "Move the new Firefox window to the TV and open your video there.");
        }
        catch (OperationCanceledException) when (closing) { }
        catch (System.IO.IOException ex) { Warn(ex.Message); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or UnauthorizedAccessException or InvalidOperationException)
        {
            Warn("Couldn’t open TV Firefox. Use a separate browser on the extended screen.");
        }
        finally { OpenTvFirefox.IsEnabled = true; }
    }

    private void RefreshSoundButton()
    {
        int boost = ShareVolume?.BoostDb ?? 0;
        SoundButton.Visibility = SoundReceiver != null || ShareVolume != null ? Visibility.Visible : Visibility.Collapsed;
        BoostHint.Text = boost > 0 ? $"+{boost} dB" : "";
        BoostHint.Visibility = boost > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(SoundButton, boost > 0 ? $"Stream boost {boost} decibels" : "");
    }

    private void ToggleSound(object sender, RoutedEventArgs e)
    {
        if (SoundOpen)
        {
            CloseSound();
            SoundButton.Focus();
            return;
        }
        if (closing || SoundButton.Visibility != Visibility.Visible) return;
        ModePicker.IsOpen = false;
        SoundPanel.Visibility = Visibility.Visible;
        SoundDevice.Text = (Devices.SelectedItem as Receiver)?.Name ?? "Sound";
        if (SoundReceiver is { } receiver) tvAudio.Open(receiver, lifetime.Token);
        RefreshAudio();
        SoundClose.Focus();
    }

    private void CloseSound()
    {
        if (!SoundOpen) return;
        CommitVolumeDrag();
        SoundPanel.Visibility = Visibility.Collapsed;
        tvAudio.Close();
    }

    private void DismissSound(object sender, MouseButtonEventArgs e)
    {
        if (SoundOpen && !SoundPanel.IsMouseOver && !SoundButton.IsMouseOver) CloseSound();
    }

    private void RefreshAudio()
    {
        if (!SoundOpen) return;
        // A fresh device read, a remote acknowledgement and moving to another
        // source must never feed a value back to the device or the stream.
        syncingSound = true;
        try
        {
            // Reserve the slider row while the receiver responds, so the
            // boost thumb stays put if a slow read finishes during a drag.
            TvRegion.MinHeight = SoundReceiver == null ? 0 : 68;
            string message = SoundReceiver == null ? Devices.SelectedItem == null ? "" : "Use the TV remote for volume." :
                tvAudio.Loading ? "Reading TV volume…" :
                tvAudio.Failed ? "TV volume unavailable." : "";
            SoundMessage.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (SoundMessage.Text != message)
            {
                SoundMessage.Text = message;
                FrameworkElementAutomationPeer.FromElement(SoundMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            int? level = draggingVolume && tvAudio.Volume.HasValue ? (int)TvVolume.Value : tvAudio.Volume;
            TvSoundLabel.Text = level.HasValue ? "TV volume" : "TV sound";
            TvControls.Visibility = level.HasValue || tvAudio.Muted.HasValue ? Visibility.Visible : Visibility.Collapsed;
            VolumeControls.Visibility = level.HasValue ? Visibility.Visible : Visibility.Collapsed;
            VolumeNumber.Text = level?.ToString() ?? "";
            Quieter.IsEnabled = level > 0;
            Louder.IsEnabled = level < 100;
            if (level is int value) TvVolume.Value = value;
            Mute.Visibility = tvAudio.Muted.HasValue ? Visibility.Visible : Visibility.Collapsed;
            Mute.Content = tvAudio.Muted == true ? "Unmute" : "Mute";
            AutomationProperties.SetName(Mute, $"{Mute.Content} TV");

            BoostControls.Visibility = ShareVolume == null ? Visibility.Collapsed : Visibility.Visible;
            if (ShareVolume is { } volume)
            {
                StreamBoost.Value = volume.BoostDb;
                BoostNumber.Text = volume.BoostDb == 0 ? "0 dB" : $"+{volume.BoostDb} dB";
                LowerBoost.IsEnabled = volume.BoostDb > 0;
                RaiseBoost.IsEnabled = volume.BoostDb < CaptureVolume.MaxBoostDb;
            }
        }
        finally { syncingSound = false; }
    }

    private void ToggleTvMute(object sender, RoutedEventArgs e)
    {
        if (SoundOpen && tvAudio.Muted.HasValue) tvAudio.ToggleMute();
    }

    private void StepVolume(object sender, RoutedEventArgs e)
    {
        if (SoundOpen && tvAudio.Volume is int current)
            tvAudio.SetVolume(current + (sender == Louder ? 1 : -1));
    }

    private void BeginVolumeDrag(object sender, DragStartedEventArgs e) => draggingVolume = true;

    private void EndVolumeDrag(object sender, DragCompletedEventArgs e) => CommitVolumeDrag();

    private void CommitVolumeDrag()
    {
        if (!draggingVolume) return;
        draggingVolume = false;
        tvAudio.SetVolume((int)Math.Round(TvVolume.Value));
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncingSound || !SoundOpen || !tvAudio.Volume.HasValue) return;
        int value = (int)Math.Round(e.NewValue);
        if (draggingVolume) VolumeNumber.Text = value.ToString();
        else tvAudio.SetVolume(value);
    }

    private void StepBoost(object sender, RoutedEventArgs e)
    {
        if (SoundOpen && ShareVolume is { } volume)
            StreamBoost.Value = volume.BoostDb + (sender == RaiseBoost ? 1 : -1);
    }

    private void BoostChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncingSound || !SoundOpen || ShareVolume is not { } volume) return;
        volume.BoostDb = (int)Math.Round(e.NewValue);
        RefreshAudio();
        RefreshSoundButton();
    }
}
