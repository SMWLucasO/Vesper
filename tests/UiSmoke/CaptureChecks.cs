using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Vesper;
using Vesper.Core;
using Vesper.Player;

internal static class CaptureChecks
{
    // Offline rendering only. Never open dialogs, invoke native enumeration,
    // click Start sharing or run the encoder with these synthetic targets.
    public static void Verify(MainWindow main, Video local, Action<string> render, Action<UIElement, int, int, string> save)
    {
        var first = CaptureChoice.Display(new(101, @"\\.\DISPLAY1", true, 0, 0, 3840, 2160), 2, 3840);
        var second = CaptureChoice.Display(new(202, @"\\.\DISPLAY2", false, -2560, 120, 0, 1560), 1, 3840);
        if (second.Name != "Display 2" || !second.Detail.Contains("2560 × 1440") || !second.Detail.Contains("Left"))
            throw new InvalidOperationException("Secondary display numbering or negative bounds were misinterpreted.");
        var film = CaptureChoice.Window(303, 52, "Player", "Hidden document title – Player");
        var game = CaptureChoice.Window(404, 63, "Adventure", "");
        var browser = CaptureChoice.Window(505, 74, "Browser", "Browser with a long title that should be truncated at the right edge of the list item");
        bool missing = false;
        int windowQueries = 0;
        IReadOnlyList<CaptureChoice> List(CaptureKind kind)
        {
            if (kind == CaptureKind.Monitor) return [first, second];
            windowQueries++;
            return missing ? [] : [film, game, browser, CaptureChoice.Window(606, 52, "Player", "Intro – Player")];
        }

        if (!ApplicationWindow.IsAppWindow(0, "Fullscreen") || ApplicationWindow.IsAppWindow(0x80, "Tooltip") ||
            ApplicationWindow.IsAppWindow(0, "Shell_TrayWnd") || string.IsNullOrWhiteSpace(game.Name))
            throw new InvalidOperationException("Fullscreen/shell window filtering failed.");
        var desktop = new ExtensionChecks();
        var picker = new CapturePicker(List, inspect: desktop.Read);
        void Draw(string name, int? height = null) =>
            save((UIElement)picker.Content, (int)picker.Width, height ?? (int)picker.Height, name);

        if (picker.Confirm.IsEnabled || picker.Selection != null || windowQueries != 0 || picker.Audio.IsChecked != false)
            throw new InvalidOperationException("A fresh picker must not select a source, inspect windows or enable sound.");
        picker.Sources.SelectedIndex = 1;
        Draw("screens");
        DesignChecks.Picker(picker, audio: false);
        picker.Audio.IsChecked = true;
        var display = picker.Selection;
        if (display is not { Kind: CaptureKind.Monitor, Handle: 202, ProcessId: 0, IncludeAudio: true } ||
            !picker.AudioScope.Text.Contains("all sound") || !picker.Confirm.IsEnabled)
            throw new InvalidOperationException("The selected display or system audio scope was lost.");
        picker.Windows.IsChecked = true;
        if (picker.Selection != null || picker.Confirm.IsEnabled || picker.Audio.IsChecked != false || windowQueries != 1)
            throw new InvalidOperationException("A change of source type must clear the display selection and audio.");
        picker.Sources.SelectedIndex = 0;
        picker.Audio.IsChecked = true;
        Draw("windows");
        DesignChecks.Picker(picker, audio: true);
        var window = picker.Selection;
        if (window is not { Kind: CaptureKind.Window, Handle: 303, ProcessId: 52, IncludeAudio: true } ||
            window.Label.Contains("Hidden") || !picker.AudioScope.Text.Contains("other windows"))
            throw new InvalidOperationException("The picker lost the exact HWND/PID, persisted a title or did not explain app audio.");
        picker.Sources.SelectedIndex = 1;
        if (picker.Selection is not { Handle: 404, IncludeAudio: false })
            throw new InvalidOperationException("Sound consent must not carry over to another app.");
        Draw("windows-short", 390);
        missing = true;
        picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Confirm.IsEnabled || picker.Missing.Visibility != Visibility.Visible || picker.Selection != null)
            throw new InvalidOperationException("A vanished source remained selected.");
        Draw("windows-empty", 390);

        var extension = desktop.Verify(picker, Draw);
        main.SelectVideo(Video.FromCapture(extension));
        render("extended-ready");
        main.BeginPlayback(restart: false);
        if (!main.Title.Contains("Extending desktop") || main.StopText.Text != "Stop sharing")
            throw new InvalidOperationException("The extended desktop needs its own live indicator and stop command.");
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing, null, null), 1, false));
        render("extended-live");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
        {
            if (main.LiveAudioToggle.Visibility != Visibility.Visible || main.LiveAudioToggle.IsChecked != false)
                throw new InvalidOperationException("A fresh extension must allow opt-in while remaining silent.");
            main.LiveAudioToggle.IsChecked = true;
            main.LiveAudioToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (main.VideoDetail.Text != ShareAudioText.Hint(DisplayAudioState.Waiting) ||
                !Equals(main.LiveAudioToggle.Content, "Share screen audio") || !main.Stop.IsEnabled)
                throw new InvalidOperationException("An empty extended display must wait for app audio.");
            main.ShowDisplayAudio(DisplayAudioState.Active);
            if (!main.VideoDetail.Text.Contains("Audio on"))
                throw new InvalidOperationException("An extension must never offer whole-computer sound.");
            render("extended-audio");
            main.ShowDisplayAudio(DisplayAudioState.SharedFirefox);
            if (!main.VideoDetail.Text.Contains("Firefox muted") || (main.OpenTvFirefox.Visibility == Visibility.Visible) != TvFirefox.Available)
                throw new InvalidOperationException("Shared Firefox must explain why it is silent.");
            render("extended-firefox");
            if (main.OpenTvFirefox.Visibility == Visibility.Visible &&
                main.OpenTvFirefox.TranslatePoint(new Point(main.OpenTvFirefox.ActualWidth, 0), main.TitleSizer).X >
                main.TitleSizer.ActualWidth + 1)
                throw new InvalidOperationException("TV Firefox must fit next to screen audio.");
            main.ShowDisplayAudio(DisplayAudioState.Ready);
            if (!main.VideoDetail.Text.Contains("start playback"))
                throw new InvalidOperationException("Waiting for an app must not claim isolated playback.");
            main.ShowDisplayAudio(DisplayAudioState.TvOutput);
            if (!main.VideoDetail.Text.Contains("VB-CABLE") || main.OpenTvFirefox.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Live output should confirm isolation for any player.");
            render("extended-tv-output");
            main.ShowDisplayAudio(DisplayAudioState.LocalOutput);
            if (!main.VideoDetail.Text.Contains("CABLE Input") || main.OpenTvFirefox.Visibility == Visibility.Visible)
                throw new InvalidOperationException("An app playing locally needs generic routing help.");
            render("extended-local-output");
            var info = TvFirefox.StartInfo(@"C:\Program Files\Mozilla Firefox\firefox.exe", @"C:\Local App Data");
            if (info.UseShellExecute || !info.ArgumentList.SequenceEqual(
                ["-profile", @"C:\Local App Data\Vesper\Firefox-TV", "-new-window", "about:blank"]))
                throw new InvalidOperationException("TV Firefox must use a separate profile with no private URL.");
            main.LiveAudioToggle.IsChecked = false;
            main.LiveAudioToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!main.VideoDetail.Text.Contains("Audio off") || main.OpenTvFirefox.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Live mute failed.");
        }
        if (main.PreviewButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Extended screen preview control is missing.");
        main.FinishPlayback(completed: false);
        if (main.PreviewButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The preview control survived Stop.");
        PreviewChecks.Verify(save);
        picker.Screens.IsChecked = true;
        if (picker.Selection != null || picker.Confirm.IsEnabled || picker.Extension.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("A pending virtual selection leaked to screen sharing.");

        foreach (var target in new[] { display, window, game.Target })
        {
            string key = target.Kind == CaptureKind.Monitor ? "display" : target.IncludeAudio ? "window" : "fullscreen";
            main.SelectVideo(Video.FromCapture(target));
            render(key);
            if (!main.Play.IsEnabled || main.PlayLabel.Text != "Start sharing" || main.ModeButton.IsTabStop ||
                main.PlayFromStart.Visibility != Visibility.Collapsed || main.Options.Visibility != Visibility.Collapsed ||
                main.ShareDetails.Visibility != Visibility.Visible || main.Sharing.Visibility != Visibility.Collapsed ||
                main.VideoFrame.Source != null || main.VideoTitle.Text.Contains("Hidden") ||
                main.ScreenButton.ActualWidth <= 0 || main.SourceActions.DesiredSize.Width > main.TitleSizer.ActualWidth ||
                target.IncludeAudio != main.ShareDetails.IsChecked)
                throw new InvalidOperationException($"Unexpected idle state for {key}.");
            main.Devices.SelectedIndex = -1;
            if (main.Play.IsEnabled) throw new InvalidOperationException("A receiver is required.");
            main.Devices.SelectedIndex = target.Kind == CaptureKind.Monitor ? 0 : 1;
            main.PlayingOn.Text = ((Receiver)main.Devices.SelectedItem).Name;
            int fps = target.Kind == CaptureKind.Monitor ? 60 : 30;
            if (!main.VideoDetail.Text.Contains($"{fps} fps")) throw new InvalidOperationException("Stale capture target.");
            main.ShareDetails.IsChecked = !target.IncludeAudio;
            if (!main.Play.IsEnabled || main.BeginPlayback(restart: false) != null)
                throw new InvalidOperationException("An old adaptive mode or bookmark was retained.");
            if (main.VideoDetail.Text.Contains("Audio off") != target.IncludeAudio)
                throw new InvalidOperationException("The selected audio preference was not applied.");
            var live = new PlaybackStatus(PlaybackState.Playing, null, null);
            main.ShowPlaybackStatus(new(live, 0, true));
            if (main.PlayState.Text != "Waiting for TV…" || !main.Stop.IsEnabled)
                throw new InvalidOperationException("A TV that has not requested video must show a waiting state.");
            main.ShowPlaybackStatus(new(live, 15000000, false));
            if (main.SendRate.Text != "—" || main.EncodeRate.Text != "—")
                throw new InvalidOperationException("Missing encoder observations must not be presented as measurements.");
            main.UpdateReadout(new(live, 0, true), TimeSpan.Zero);
            long bytes = 0;
            for (int i = 0; i <= 40; ++i)
            {
                bytes += i == 40 ? 750_000 : (long)(850_000 + 227_000 * Math.Sin(i * .49) + 188_000 * Math.Cos(i * 3.43));
                main.UpdateReadout(new(live, bytes, false) { CaptureFps = fps - .5, CaptureEncoder = "NVENC" },
                    TimeSpan.FromSeconds(i));
            }
            render(key + "-live");
            if ((main.PreviewButton.Visibility == Visibility.Visible) != (target.Kind == CaptureKind.Monitor))
                throw new InvalidOperationException("Only a shared display may offer a desktop preview.");
            if (main.LiveReadout.Visibility != Visibility.Visible || !main.EncodeLabel.Text.Contains("NVENC") ||
                main.EncodeRate.Text != $"{fps - .5:0.#} fps" || main.SendRate.Text != "6 Mbps" ||
                main.SendTrace.Points.Count != 32 || main.ShareDetails.Visibility == Visibility.Visible || main.ShareDetails.IsEnabled)
                throw new InvalidOperationException("Missing live readouts or pre-share controls left enabled mid-share.");
            main.UpdateReadout(new(live, bytes + 125_000, false) { CaptureEncoder = "CPU" }, TimeSpan.FromSeconds(42));
            if (main.SendRate.Text != "500 kbps" || main.EncodeRate.Text != "—" || !main.EncodeLabel.Text.Contains("CPU"))
                throw new InvalidOperationException("The readout did not handle variable update intervals or encoder changes.");
            if (main.TimelinePanel.Visibility != Visibility.Collapsed || main.Transport.Visibility != Visibility.Collapsed ||
                main.Sharing.Visibility != Visibility.Visible || main.Pause.IsEnabled || main.Timeline.IsEnabled ||
                !main.Stop.IsEnabled || AutomationProperties.GetName(main.Stop) != "Stop sharing" ||
                main.PlayState.Text != "Sending live video" || !main.Title.Contains("Sharing"))
                throw new InvalidOperationException("Live sharing requires a clear indicator and stop-only controls.");
            main.ShowPlaybackWarning(PlaybackController.NoStatus);
            if (main.Sharing.Visibility != Visibility.Visible || !main.Stop.IsEnabled || main.LiveReadout.Visibility == Visibility.Visible)
                throw new InvalidOperationException("A loss of status hid active sharing.");
            if (target.Kind == CaptureKind.Monitor) render("display-no-status");
            main.UpdateReadout(new(live, bytes + 625_000, false), TimeSpan.FromSeconds(46));
            if (main.SendRate.Text != "—" || main.SendTrace.Points.Count != 0)
                throw new InvalidOperationException("Stale values after a reporting gap.");
            if (main.LiveAudioToggle.Visibility == Visibility.Visible)
            {
                string label = target.Kind == CaptureKind.Window ? "Share app audio" : "Share PC audio";
                if (!Equals(main.LiveAudioToggle.Content, label))
                    throw new InvalidOperationException("The switch must describe exactly which audio is shared.");
                main.LiveAudioToggle.IsChecked = target.IncludeAudio;
                main.LiveAudioToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            main.FinishPlayback(completed: false);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && main.ShareDetails.IsChecked != false)
                throw new InvalidOperationException("A live mute or a one-time unmute must leave the next session silent.");
            if (main.Sharing.Visibility == Visibility.Visible || main.PlayLabel.Text != "Start sharing" || !main.ShareDetails.IsEnabled ||
                main.Title.Contains("Sharing") || main.Options.Visibility == Visibility.Visible)
                throw new InvalidOperationException("The ended session retained its live state.");
        }
        main.SelectVideo(local);
        if (main.ModeTitle.Text != "Direct play" || main.Options.Visibility != Visibility.Visible ||
            main.ShareStage.Visibility != Visibility.Collapsed || main.ShareDetails.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Local playback options were not restored.");
    }
}
