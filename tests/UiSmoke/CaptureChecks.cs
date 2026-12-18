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
        var first = CaptureChoice.Display(101, @"\\.\DISPLAY1", 2, true, 0, 0, 3840, 2160, 3840);
        var second = CaptureChoice.Display(202, @"\\.\DISPLAY2", 1, false, -2560, 120, 0, 1560, 3840);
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

        if (!CaptureSources.IsAppWindow(0, "Fullscreen") || CaptureSources.IsAppWindow(0x80, "Tooltip") ||
            CaptureSources.IsAppWindow(0, "Shell_TrayWnd") || string.IsNullOrWhiteSpace(game.Name))
            throw new InvalidOperationException("Fullscreen/shell window filtering failed.");
        var status = new ExtensionStatus();
        var picker = new CapturePicker(List, inspect: () => status);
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

        picker.Extend.IsChecked = true;
        Draw("extend");
        if (picker.Selection != null || picker.Sources.Items.Count != 0 || picker.Audio.Visibility != Visibility.Collapsed ||
            picker.Confirm.Content as string != "Open Windows Cast" || picker.Extension.Visibility != Visibility.Visible)
            throw new InvalidOperationException("The Extend tab must never begin capturing the current display.");
        status = new(new("tv", "Living room TV", false));
        picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Confirm.Content as string != "Extend desktop")
            throw new InvalidOperationException("A mirrored display should offer Extend.");
        status = new(new("tv", "Living room TV", true));
        picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw("extend-connected", 390);
        if (!picker.ExtensionText.Text.Contains("extended") || picker.Selection != null ||
            picker.Confirm.Content as string != "Show preview")
            throw new InvalidOperationException("A wireless desktop should not select a Vesper video source.");

        picker.SwitchRoute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw("extend-setup");
        if (picker.Selection != null || picker.Confirm.Content as string != "Get driver on GitHub")
            throw new InvalidOperationException("Show setup before enabling virtual capture.");
        status = new(Device: @"\\.\DISPLAY3");
        picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw("extend-virtual");
        if (picker.Selection is not { Kind: CaptureKind.ExtendedDesktop, IncludeAudio: false, Handle: 0 } extension)
            throw new InvalidOperationException("Selecting virtual output should defer creation and start muted.");
        status = status with { NeedsSetup = true };
        picker.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.Selection != null || picker.Confirm.Content as string != "Display settings")
            throw new InvalidOperationException("Never offer to share a mirrored virtual display.");
        main.SelectVideo(Video.FromCapture(extension));
        render("extended-ready");
        main.BeginPlayback(restart: false);
        if (!main.Title.Contains("Extending desktop") || main.StopText.Text != "Stop sharing")
            throw new InvalidOperationException("The extended desktop needs its own live indicator and stop command.");
        main.ShowPlaybackStatus(new(new(PlaybackState.Playing, null, null), 1, false));
        render("extended-live");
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
                throw new InvalidOperationException("Missing live readouts or audio changes were allowed mid-share.");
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
            main.FinishPlayback(completed: false);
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
