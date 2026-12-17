using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Vesper;
using Vesper.Core;
using Vesper.Player;

internal sealed class PlaybackChecks(PreviewFixture previews)
{
    private const int PositionSeconds = 2810;
    private const int DurationSeconds = 6735;
    private static readonly PlaybackStatus Movie = new(PlaybackState.Playing,
        TimeSpan.FromSeconds(PositionSeconds), TimeSpan.FromSeconds(DurationSeconds));
    private static readonly TimeSpan Saved = TimeSpan.FromSeconds(3733);
    private static readonly PlayerUpdate AtSaved = new(Movie with { Position = Saved }, 1000, false);
    private MainWindow Window => previews.Window;

    public void Verify(Video local)
    {
        CheckStatusTransitions();
        CheckPlaybackModes();
        CheckBookmarks(local);
        CheckDirectLink();
        CheckYouTube();
        CheckUnsupportedPage();
        CheckCaptureTransition(local);
    }

    private void CheckStatusTransitions()
    {
        Window.BeginPlayback(restart: true);
        // A misleading early PLAYING response cannot outrank the lack of a media request.
        Report(new(Movie, 0, true), "Waiting for TV…");
        if (Window.Timeline.IsEnabled || Window.Elapsed.Text != "0:00" || Window.Transfer.Text != "No video request yet")
            throw new InvalidOperationException("A control acknowledgement was presented as media playback.");
        previews.Render("waiting");
        Report(new(Movie, 0, false, TimeSpan.FromMinutes(2)), "Waiting for TV…");
        if (Window.Transfer.Text != "No video data sent yet")
            throw new InvalidOperationException($"Metadata read counted as video. Found ‘{Window.Transfer.Text}’.");
        Report(new(Movie with { Position = TimeSpan.Zero }, 1024, false), "Loading video…", "loading");
        Report(new(Movie with { Position = null }, 1024, false), "Playback unconfirmed", "unconfirmed");
        Report(new(Movie, 2048, false), "Playing on TV");
        var buffering = new PlayerUpdate(Movie with { State = PlaybackState.Buffering }, 2048, false);
        Report(buffering, "Buffering…", "buffering");
        Report(buffering with { IsStalled = true }, "Playback stalled", "stalled");
        Window.ShowPlaybackWarning(PlaybackController.NoStatus);
        CheckStatus("TV status unavailable");
        if (Window.Elapsed.Text != "46:50" || Window.Notice.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Missing reports must keep the clock and avoid duplicate warnings.");
        previews.Render("no-status");
        Report(new(Movie, 4096, false), "Playing on TV");
        Window.ShowPlaybackWarning("The TV did not respond to the seek command. Check the connection and try again.");
        previews.Render("status-error");
        DesignChecks.DismissWarning(Window);
        CheckStatus("Playing on TV");
        Window.FinishPlayback(completed: true);
    }

    private void Report(PlayerUpdate update, string expected, string? preview = null)
    {
        Window.ShowPlaybackStatus(update);
        CheckStatus(expected);
        if (preview != null) previews.Render(preview);
    }

    private void CheckStatus(string expected)
    {
        if (Window.PlayState.Text != expected || !Window.Pause.IsEnabled || !Window.Stop.IsEnabled)
            throw new InvalidOperationException($"Expected {expected} with controls, got {Window.PlayState.Text}, " +
                $"pause enabled = {Window.Pause.IsEnabled}, stop enabled = {Window.Stop.IsEnabled}.");
        DesignChecks.Playback(Window, expected);
    }

    private void CheckPlaybackModes()
    {
        CheckPlayback(seekable: true, preview: "playing");
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        previews.Render("adaptive-selected");
        RenderModes("modes");
        if (!Window.ModeDetail.Text.Contains("compressed") || !Window.Play.IsEnabled ||
            !AutomationProperties.GetHelpText(Window.ModeButton).Contains("upscaling"))
            throw new InvalidOperationException("Adaptive 4K should describe compression and allow a local file on DLNA.");
        Window.Devices.SelectedIndex = 1;
        if (Window.Play.IsEnabled || !Window.ModeDetail.Text.Contains("DLNA") || !Window.ModeDetail.Text.Contains("Direct play"))
            throw new InvalidOperationException("Cast must explain how to switch out of Adaptive 4K.");
        previews.Render("adaptive-cast");
        SelectMode(Window.DirectOption, "Direct play");
        if (!Window.Play.IsEnabled) throw new InvalidOperationException("Direct play should re-enable Cast.");
        Window.Devices.SelectedIndex = 0;
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        CheckPlayback(seekable: false, preview: "adaptive-playing", adaptive: true);
        SelectMode(Window.LowBandwidthOption, "Weak Wi-Fi");
        CheckPlayback(seekable: false, preview: "weak-wifi");
        SelectMode(Window.CompactOption, "Smaller MP4");
        CheckPlayback(seekable: true);
        SelectMode(Window.CompatibleOption, "Compatible MP4");
        CheckPlayback(seekable: true);
        SelectMode(Window.DirectOption, "Direct play");
        CheckPlayback(seekable: true);
    }

    private void SelectMode(Button button, string name)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int selected = Window.ModeOptions.Children.OfType<Button>()
            .Count(b => AutomationProperties.GetItemStatus(b) == "Selected");
        if (Window.ModeTitle.Text != name || AutomationProperties.GetItemStatus(button) != "Selected" || selected != 1)
            throw new InvalidOperationException($"Expected {name} as the only selection. " +
                $"Found {selected} selected modes with title {Window.ModeTitle.Text}.");
    }

    private void RenderModes(string name) =>
        previews.SaveAtDesiredHeight(Window.ModePicker.Child, (int)Window.ModeButton.ActualWidth, name);

    private void CheckPlayback(bool seekable, string? preview = null, bool adaptive = false)
    {
        Window.BeginPlayback(restart: false);
        var update = new PlayerUpdate(Movie, 14_200_000_000, false, seekable ? null : TimeSpan.FromSeconds(3004))
        {
            VideoKbps = adaptive ? 12_500 : null
        };
        Window.ShowPlaybackStatus(update);
        CheckTransport(seekable, adaptive);
        if (preview != null) previews.Render(preview);
        if (preview != null && seekable)
        {
            if (Window.Pause.ActualHeight is < 52 or > 56 || Window.Pause.ActualWidth != Window.Pause.ActualHeight)
                throw new InvalidOperationException("The central playback key is not circular or is too small.");
            DesignChecks.SliderPosition(Window.Timeline, DurationSeconds);
        }
        if (adaptive) CheckRateChanges(update);

        var playingIcon = Window.PauseIcon.Data;
        Window.ShowPlaybackStatus(update with { Status = Movie with { State = PlaybackState.Paused } });
        if (Window.PlayState.Text != "Paused" || Window.Timeline.IsEnabled != seekable || Window.PauseIcon.Data == playingIcon)
            throw new InvalidOperationException($"Incorrect paused state for {Window.ModeTitle.Text}.");
        if (preview != null && seekable) previews.Render("paused");
        Window.FinishPlayback(completed: true);
    }

    private void CheckTransport(bool seekable, bool adaptive)
    {
        if (!Window.Pause.IsEnabled || !Window.Stop.IsEnabled)
            throw new InvalidOperationException($"Pause and Stop must stay available in {Window.ModeTitle.Text}.");
        if (Window.Timeline.Value != PositionSeconds)
            throw new InvalidOperationException($"Expected {PositionSeconds} seconds in {Window.ModeTitle.Text}, found {Window.Timeline.Value}.");
        if (Window.SkipBack.IsEnabled != seekable || Window.SkipForward.IsEnabled != seekable ||
            Window.Timeline.IsEnabled != seekable || Window.NoSeek.Visibility != (seekable ? Visibility.Collapsed : Visibility.Visible))
            throw new InvalidOperationException($"Expected seek enabled = {seekable} for {Window.ModeTitle.Text}. " +
                $"Back = {Window.SkipBack.IsEnabled}, forward = {Window.SkipForward.IsEnabled}, " +
                $"timeline = {Window.Timeline.IsEnabled}, unavailable label = {Window.NoSeek.Visibility}.");
        if (!seekable && Window.Transfer.Text != "Prepared through 50:04")
            throw new InvalidOperationException($"Expected a prepared time of 50:04. Found ‘{Window.Transfer.Text}’.");
        if (Window.TargetRate.Visibility != (adaptive ? Visibility.Visible : Visibility.Collapsed) ||
            adaptive && (!Window.TargetRate.Text.Contains($"{12.5:0.##} Mbps") ||
                         !Window.NoSeek.Text.Contains("Adaptive 4K")))
            throw new InvalidOperationException("Incorrect adaptive bitrate display.");
    }

    private void CheckRateChanges(PlayerUpdate update)
    {
        Window.ShowPlaybackStatus(update with { VideoKbps = 850 });
        if (!Window.TargetRate.Text.Contains("850 kbps"))
            throw new InvalidOperationException("The target rate did not update.");
        Window.ShowPlaybackStatus(update with { VideoKbps = null });
        if (Window.TargetRate.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("A stale bitrate remained visible.");
    }

    private void CheckBookmarks(Video local)
    {
        PlayUntilStopped(AtSaved);
        previews.Render("resume");
        if (Window.PlayLabel.Text != "Resume from 1:02:13" || !Window.PlayFromStart.IsEnabled ||
            Window.PlayFromStart.Visibility != Visibility.Visible ||
            AutomationProperties.GetName(Window.Play) != Window.PlayLabel.Text)
            throw new InvalidOperationException("The saved position and start-over choice were not offered.");

        // A mode change or failed startup must preserve a local bookmark.
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        if (Window.BeginPlayback(restart: false) != Saved || Window.Elapsed.Text != "1:02:13")
            throw new InvalidOperationException("Adaptive 4K did not preserve the bookmark.");
        Window.FinishPlayback(completed: false);
        SelectMode(Window.LowBandwidthOption, "Weak Wi-Fi");
        if (Window.BeginPlayback(restart: false) != Saved || Window.Elapsed.Text != "1:02:13")
            throw new InvalidOperationException("Weak Wi-Fi did not start at the stored position.");
        Window.ShowPlaybackStatus(AtSaved with { Status = Movie with { Position = TimeSpan.Zero } });
        Window.FinishPlayback(completed: false);
        if (Window.BeginPlayback(restart: true) != null || Window.Elapsed.Text != "0:00")
            throw new InvalidOperationException("Start over did not start at zero.");
        Window.FinishPlayback(completed: false);
        Window.SelectVideo(local);
        if (Window.BeginPlayback(restart: false) != Saved)
            throw new InvalidOperationException("A cancelled startup erased the stored position.");
        Window.FinishPlayback(completed: true);
        CheckNoResume("completed playback");
        PlayUntilStopped(AtSaved with { Status = Movie with { Position = Movie.Duration - TimeSpan.FromSeconds(1) } });
        CheckNoResume("stopping near the end");
        PlayUntilStopped(AtSaved);
        Window.SelectVideo(previews.Sample());
        CheckNoResume("selecting a different file");
    }

    private void PlayUntilStopped(PlayerUpdate update)
    {
        Window.BeginPlayback(restart: false);
        Window.ShowPlaybackStatus(update);
        Window.FinishPlayback(completed: false);
    }

    private void CheckNoResume(string context)
    {
        if (Window.PlayLabel.Text != "Play on TV" || Window.PlayFromStart.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException($"Unexpected resume action after {context}. Found ‘{Window.PlayLabel.Text}’.");
    }

    private void CheckDirectLink()
    {
        Window.SelectVideo(Video.FromLink("https://example.com/movie.mp4"));
        if (Window.ModeButton.IsTabStop || Window.AdaptiveOption.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Direct web links should not offer Adaptive 4K.");
        previews.Render("direct-link");
        PlayUntilStopped(AtSaved);
        CheckNoResume("a direct link");
    }

    private void CheckYouTube()
    {
        Window.SelectVideo(Video.FromLink("https://youtu.be/xOvu3VaAXPA"));
        if (Window.ModeTitle.Text != "Highest quality" || Window.VideoDetail.Text.Contains("2160p") ||
            !Window.ModeButton.IsTabStop || Window.ModeOptions.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible) != 2)
            throw new InvalidOperationException("The requested quality must be distinct from the actual download.");
        previews.Render("youtube");
        RenderModes("youtube-modes");
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        if (!Window.VideoDetail.Text.Contains("Compressed") || Window.VideoDetail.Text.Contains("Highest"))
            throw new InvalidOperationException("YouTube adaptive output was incorrectly labeled as original quality.");
        Window.Devices.SelectedIndex = 1;
        if (Window.Play.IsEnabled || !Window.ModeDetail.Text.Contains("Highest quality"))
            throw new InvalidOperationException("YouTube on Cast should direct users to Highest quality.");
        previews.Render("youtube-cast");
        Window.Devices.SelectedIndex = 0;
        var duration = TimeSpan.FromSeconds(1313.621);
        Window.BeginPlayback(restart: true);
        Window.ShowPlaybackStatus(AtSaved with
        {
            DownloadInfo = new VideoInfo(duration, 2160, "vp9") { Size = 2_679_250_586 },
            Status = Movie with { Position = TimeSpan.FromSeconds(83), Duration = duration },
            PreparedThrough = TimeSpan.FromSeconds(112),
            VideoKbps = 6000
        });
        if (!Window.VideoDetail.Text.Contains("2160p") || !Window.VideoDetail.Text.Contains($"{16.3:0.#} Mbps"))
            throw new InvalidOperationException("Missing the downloaded resolution or average bitrate.");
        previews.Render("youtube-adaptive");
        Window.FinishPlayback(completed: false);
        CheckNoResume("a YouTube download");
        if (Window.VideoDetail.Text.Contains("2160p"))
            throw new InvalidOperationException("A new download should not promise the previous resolution.");
        SelectMode(Window.DirectOption, "Highest quality");
        if (!Window.VideoDetail.Text.Contains("Highest available quality"))
            throw new InvalidOperationException("The default YouTube quality was not restored.");
    }

    private void CheckUnsupportedPage()
    {
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        Window.SelectVideo(Video.FromLink("https://example.com/watch?v=test"));
        if (Window.ModeTitle.Text != "Web video" || Window.ModeButton.IsTabStop || !Window.NoticeText.Text.Contains("YouTube"))
            throw new InvalidOperationException("Unsupported web sources need a clear fallback.");
        previews.Render("web-warning");
    }

    private void CheckCaptureTransition(Video local)
    {
        Window.SelectVideo(local);
        Window.SetStartTime("10:00");
        SelectMode(Window.AdaptiveOption, "Adaptive 4K");
        CaptureChecks.Verify(Window, local, previews.Render, previews.SaveImage);
        CheckNoResume("returning from screen sharing");
        CheckPlayback(seekable: true);
    }
}
