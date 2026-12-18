using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Vesper;
using Vesper.Core;
using Vesper.Player;

internal static class SoundChecks
{
    // No receiver provider, screen or audio device. All four TV operations
    // use in-memory state, including failure and cancellation paths.
    public static void Verify(Video local, Action<MainWindow, string> render)
    {
        int reads = 0, writes = 0, muteWrites = 0, level = 17;
        bool muted = false, fail = false, muteUnsupported = false;
        TaskCompletionSource<int>? pending = null;
        var audio = new TvAudioController((_, _) =>
            {
                reads++;
                return fail ? throw new IOException() : pending?.Task ?? Task.FromResult(level);
            },
            (_, _) => muteUnsupported ? throw new NotSupportedException() : Task.FromResult(muted),
            (_, value, _) => { writes++; level = value; return Task.CompletedTask; },
            (_, state, _) => { muteWrites++; muted = state; return Task.CompletedTask; });
        var main = new MainWindow([], audio: audio);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var device = new Receiver("Hisense TV", IPAddress.Parse("192.0.2.15"), ReceiverKind.Dlna,
            new Uri("http://192.0.2.15/play"), RenderingControl: new(new Uri("http://192.0.2.15/sound"),
                "urn:schemas-upnp-org:service:RenderingControl:1"));
        main.Empty.Visibility = Visibility.Collapsed;
        main.Devices.Items.Add(device);
        main.Devices.Items.Add(new Receiver("Living room", IPAddress.Parse("192.0.2.16"), ReceiverKind.Cast,
            new Uri("cast://192.0.2.16:8009")));
        main.Devices.SelectedIndex = 0;
        PreviewFixture.SelectFilm(main, local, showBitrate: false);
        if (reads != 0 || main.SoundButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Volume must be read only on explicit open.");
        Click(main.SoundButton);
        if (reads != 1 || writes != 0 || muteWrites != 0 || main.VolumeNumber.Text != "17" ||
            main.BoostControls.Visibility != Visibility.Collapsed || main.Mute.Content as string != "Mute")
            throw new InvalidOperationException("Unexpected TV read, write or movie volume display.");
        render(main, "sound-movie");
        Click(main.Louder);
        Click(main.Mute);
        Click(main.SoundClose);
        if (level != 18 || writes != 1 || !muted || muteWrites != 1 || audio.Volume.HasValue)
            throw new InvalidOperationException("Each explicit volume and mute action must write once.");
        Click(main.SoundButton);
        render(main, "sound-muted");
        Click(main.SoundClose);
        level = 22;
        main.BeginPlayback(restart: true);
        main.PlayingOn.Text = device.Name;
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing, TimeSpan.FromMinutes(3), TimeSpan.FromHours(2)), 150000, false));
        Click(main.SoundButton);
        if (main.TvVolume.Value != 22 || main.Mute.Content as string != "Unmute" || writes != 1 || muteWrites != 1)
            throw new InvalidOperationException("Reopening must use fresh TV values.");
        render(main, "sound-playing");
        main.TvVolume.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        main.TvVolume.Value = 21;
        main.TvVolume.Value = 20;
        if (writes != 1 || main.VolumeNumber.Text != "20")
            throw new InvalidOperationException("Volume dragging must update the label without sending intermediate levels.");
        main.TvVolume.RaiseEvent(new DragCompletedEventArgs(-2, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        if (writes != 2 || level != 20)
            throw new InvalidOperationException("Releasing the volume slider must send only its final level.");
        main.FinishPlayback(completed: false);
        if (main.SoundPanel.Visibility != Visibility.Collapsed || level != 20 || writes != 2)
            throw new InvalidOperationException("Movie slider or end-of-playback cleanup failed.");

        var target = new CaptureTarget(CaptureKind.Monitor, 55, 0, "Display 2", true);
        main.SelectVideo(Video.FromCapture(target));
        muted = false;
        pending = new();
        Click(main.SoundButton);
        render(main, "sound-reading");
        if (main.SoundMessage.Text != "Reading TV volume…" || main.VolumeControls.Visibility == Visibility.Visible ||
            main.BoostControls.Visibility != Visibility.Visible || !main.RaiseBoost.IsEnabled)
            throw new InvalidOperationException("Reading TV volume should leave shared gain available.");
        double pendingY = main.StreamBoost.TranslatePoint(default, main.SoundPanel).Y;
        Click(main.SoundClose);
        pending.SetCanceled();
        pending = null;
        Click(main.SoundButton);
        if (main.StreamBoost.Value != 0 || main.LowerBoost.IsEnabled || main.BoostControls.Visibility != Visibility.Visible)
            throw new InvalidOperationException("A fresh display must start without gain.");
        main.StreamBoost.Value = 5;
        Click(main.RaiseBoost);
        if (target.Volume.BoostDb != 6 || main.BoostHint.Text != "+6 dB" || writes != 2)
            throw new InvalidOperationException("Pre-share gain must affect the PC stream only.");
        render(main, "sound-share");
        DesignChecks.SliderPosition(main.TvVolume, 100);
        DesignChecks.SliderPosition(main.StreamBoost, 24);
        if (Math.Abs(pendingY - main.StreamBoost.TranslatePoint(default, main.SoundPanel).Y) > 1 ||
            new[] { main.Quieter, main.Louder, main.LowerBoost, main.RaiseBoost }
                .Any(step => step.ActualWidth < 32 || step.ActualHeight < 32))
            throw new InvalidOperationException("Sound controls moved after reading TV volume or lost their step targets.");
        main.BeginPlayback(restart: false);
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing), 15_000_000, false) { CaptureFps = 60, CaptureEncoder = "NVENC" });
        Click(main.SoundButton);
        main.StreamBoost.Value = 24;
        if (target.Volume.BoostDb != 24 || main.RaiseBoost.IsEnabled || writes != 2 || muteWrites != 1)
            throw new InvalidOperationException("Live stream boost crossed its limit or changed TV sound.");
        render(main, "sound-live");
        var sound = main.SoundButton;
        var center = sound.TranslatePoint(new Point(sound.ActualWidth / 2, sound.ActualHeight / 2), main.Surface);
        var hit = VisualTreeHelper.HitTest(main.Surface, center)?.VisualHit;
        if (hit is null || (hit != sound && !sound.IsAncestorOf(hit)))
            throw new InvalidOperationException("The window caption covers the Sound button.");
        if (main.SoundPanel.TranslatePoint(new Point(0, main.SoundPanel.ActualHeight), main.Stop).Y > 0)
            throw new InvalidOperationException("The sound panel obscured Stop sharing.");
        if (main.SoundPanel.TranslatePoint(new Point(0, main.SoundPanel.ActualHeight), main.LiveReadout).Y > 0)
            throw new InvalidOperationException("The sound panel obscured the live readout.");
        main.FinishPlayback(completed: false);

        level = 0;
        Click(main.SoundButton);
        if (main.Quieter.IsEnabled || !main.Louder.IsEnabled || main.RaiseBoost.IsEnabled || !main.LowerBoost.IsEnabled)
            throw new InvalidOperationException("The audio step controls did not respect their limits.");
        render(main, "sound-limits");
        Click(main.SoundClose);
        muteUnsupported = true;
        Click(main.SoundButton);
        if (main.Mute.Visibility != Visibility.Collapsed || main.VolumeControls.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Lack of TV mute support should not block TV volume.");
        Click(main.SoundClose);
        muteUnsupported = false;
        fail = true;
        Click(main.SoundButton);
        if (main.Mute.Visibility != Visibility.Visible || main.VolumeControls.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Lack of TV volume support should not block TV mute.");
        Click(main.SoundClose);
        muteUnsupported = true;
        Click(main.SoundButton);
        if (main.SoundMessage.Visibility != Visibility.Visible || main.TvControls.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("An unreadable volume must be unavailable.");
        Click(main.LowerBoost);
        if (target.Volume.BoostDb != 23) throw new InvalidOperationException("A failed TV read blocked stream boost.");
        render(main, "sound-unavailable");
        main.Devices.SelectedIndex = 1;
        if (main.SoundPanel.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The previous receiver's controls stayed open.");
        int before = reads;
        Click(main.SoundButton);
        main.StreamBoost.Value = 0;
        if (reads != before || writes != 2 || muteWrites != 1 || target.Volume.BoostDb != 0 ||
            main.BoostControls.Visibility != Visibility.Visible || main.TvControls.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Boost-only mode must work without any native volume operations.");
        render(main, "sound-boost");
        main.ShareDetails.IsChecked = false;
        if (main.SoundPanel.Visibility == Visibility.Visible || main.SoundButton.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Disabling share audio left controls active on an unsupported receiver.");
        var app = new CaptureTarget(CaptureKind.Window, 56, 1, "Example window", true);
        main.SelectVideo(Video.FromCapture(app));
        Click(main.SoundButton);
        Click(main.RaiseBoost);
        if (app.Volume.BoostDb != 1 || target.Volume.BoostDb != 0 || reads != before)
            throw new InvalidOperationException("The new app window did not get independent audio gain.");
        Click(main.SoundClose);

        var longName = device with { Name = "Hisense living room television with surround speakers and a long receiver name" };
        main.Devices.Items.Insert(0, longName);
        main.Devices.SelectedItem = longName;
        var source = Video.FromLink("https://example.org/Midnight%20in%20Iceland%20-%20Special%20edition%20with%20commentary%20and%20bonus%20scenes.mp4");
        main.SelectVideo(source);
        render(main, "long-names");
        if (main.Devices.ItemContainerGenerator.ContainerFromIndex(0) is not ListBoxItem row ||
            !Equals(row.ToolTip, longName.Name) || main.VideoTitle.TextTrimming != TextTrimming.CharacterEllipsis ||
            !Equals(main.VideoTitle.ToolTip, source.Title))
            throw new InvalidOperationException("Full source and receiver names must remain available.");
        main.BeginPlayback(restart: true);
        main.PlayingOn.Text = longName.Name;
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing, TimeSpan.FromMinutes(3), TimeSpan.FromHours(2)), null, false));
        render(main, "long-playing");
        if (main.PlayingOn.TextTrimming != TextTrimming.CharacterEllipsis || !Equals(main.PlayingOn.ToolTip, longName.Name))
            throw new InvalidOperationException("A long playing receiver name needs an ellipsis and full tooltip.");
        main.FinishPlayback(completed: true);
    }
}
