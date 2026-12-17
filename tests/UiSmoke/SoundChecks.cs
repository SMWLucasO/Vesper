using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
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
        var audio = new TvAudioController((_, _) =>
            {
                reads++;
                return fail ? throw new IOException() : Task.FromResult(level);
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
        main.SelectVideo(local);
        main.VideoTitle.Text = "Midnight in Iceland.mkv";
        main.VideoDetail.Text = "MKV   ·   2160p   ·   1:52:15   ·   34.2 GB";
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
        level = 22;
        main.BeginPlayback(restart: true);
        main.PlayingOn.Text = device.Name;
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing, TimeSpan.FromMinutes(3), TimeSpan.FromHours(2)), 150000, false));
        Click(main.SoundButton);
        if (main.TvVolume.Value != 22 || main.Mute.Content as string != "Unmute" || writes != 1 || muteWrites != 1)
            throw new InvalidOperationException("Reopening must use fresh TV values.");
        render(main, "sound-playing");
        main.TvVolume.Value = 20;
        main.FinishPlayback(completed: false);
        if (main.SoundPanel.Visibility != Visibility.Collapsed || level != 20 || writes != 2)
            throw new InvalidOperationException("Movie slider or end-of-playback cleanup failed.");

        var target = new CaptureTarget(CaptureKind.Monitor, 55, 0, "Display 2", true);
        main.SelectVideo(Video.FromCapture(target));
        Click(main.SoundButton);
        if (main.StreamBoost.Value != 0 || main.LowerBoost.IsEnabled || main.BoostControls.Visibility != Visibility.Visible)
            throw new InvalidOperationException("A fresh display must start without gain.");
        main.StreamBoost.Value = 5;
        Click(main.RaiseBoost);
        if (target.Volume.BoostDb != 6 || main.BoostHint.Text != "+6 dB" || writes != 2)
            throw new InvalidOperationException("Pre-share gain must affect the PC stream only.");
        render(main, "sound-share");
        main.BeginPlayback(restart: false);
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing), 15_000_000, false) { CaptureFps = 60, CaptureEncoder = "NVENC" });
        Click(main.SoundButton);
        main.StreamBoost.Value = 24;
        if (target.Volume.BoostDb != 24 || main.RaiseBoost.IsEnabled || writes != 2 || muteWrites != 1)
            throw new InvalidOperationException("Live stream boost crossed its limit or changed TV sound.");
        render(main, "sound-live");
        if (main.SoundPanel.TranslatePoint(new Point(0, main.SoundPanel.ActualHeight), main.Stop).Y > 0)
            throw new InvalidOperationException("The sound panel obscured Stop sharing.");
        if (main.SoundPanel.TranslatePoint(new Point(0, main.SoundPanel.ActualHeight), main.LiveReadout).Y > 0)
            throw new InvalidOperationException("The sound panel obscured the live readout.");
        main.FinishPlayback(completed: false);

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
    }
}
