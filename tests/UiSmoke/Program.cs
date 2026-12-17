using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vesper;
using Vesper.Core;
using Vesper.Player;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        TvAudioChecks.Run();
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        if (args is ["--verify", var path]) return CheckPlayer(path);
        DesignChecks.Palette();
        var output = Directory.CreateDirectory(args.FirstOrDefault() ?? "artifacts/ui");
        var window = new MainWindow([]);
        int width = args.Length > 1 ? int.Parse(args[1]) : (int)window.Width;
        int height = args.Length > 2 ? int.Parse(args[2]) : (int)window.Height;
        void Render(string name)
        {
            var surface = window.Surface;
            surface.Background = window.Background;
            SaveImage(surface, width, height, name);
        }

        void SaveImage(UIElement surface, int width, int height, string name)
        {
            surface.Measure(new Size(width, height));
            surface.Arrange(new Rect(0, 0, width, height));
            surface.UpdateLayout();
            var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(output.FullName, name + ".png"));
            encoder.Save(file);
        }

        // Show the native searching state without invoking network discovery.
        window.ScanText.Text = "Scanning…";
        window.ScanButton.IsEnabled = window.ManualButton.IsEnabled = false;
        Render("scanning");
        window.ScanButton.IsEnabled = window.ManualButton.IsEnabled = true;
        window.ScanText.Text = "Rescan";
        window.EmptyTitle.Text = "No TVs found";
        window.EmptyDetail.Text = "Enable Content Sharing on your TV, then select Rescan.";
        Render("empty");
        if (window.Title != "Vesper" || window.Masthead.Visibility != Visibility.Visible ||
            window.Landscape.ImageSource.Width < 1000)
            throw new InvalidOperationException("Vesper artwork is missing.");
        var guide = new SetupGuide();
        foreach (var page in new[] { guide.Television, guide.Films, guide.Sharing, guide.Keys })
        {
            page.IsChecked = true;
            SaveImage((UIElement)guide.Content, (int)guide.Width, (int)guide.Height, "help-" + page.Name);
            DesignChecks.Tab(page);
        }
        void PromptPreview(string name, string title, string detail, string action, string input)
        {
            var prompt = new Prompt(null, title, detail, action, input);
            var dialog = (UIElement)prompt.Content;
            dialog.Measure(new Size(prompt.Width, double.PositiveInfinity));
            SaveImage(dialog, (int)prompt.Width, (int)Math.Ceiling(dialog.DesiredSize.Height), name);
            if (prompt.Input.Text != input || prompt.InputBox.ActualHeight is < 36 or > 40 ||
                !prompt.Confirm.IsDefault || !prompt.Cancel.IsCancel)
                throw new InvalidOperationException($"Unexpected field or keyboard actions in {name}.");
        }
        PromptPreview("prompt", "Add a receiver", "Enter the local IPv4 address shown in your TV or Chromecast network settings.",
            "Find TV", "192.168.1.25");
        PromptPreview("prompt-link", "Paste a video link",
            "The TV opens direct video URLs. For supported web pages, yt-dlp saves one public video temporarily on this PC before playback. Use links you trust and have permission to play.",
            "Use link", "https://example.org/film.mp4");
        PromptPreview("prompt-time", "Start at a time",
            "Enter minutes and seconds or hours, minutes and seconds. Use 0:00 to start over.", "Set time", "1:02:13");
        window.Empty.Visibility = Visibility.Collapsed;
        window.Devices.Items.Add(new Receiver("Hisense 50A72NQ", IPAddress.Parse("192.168.1.34"), ReceiverKind.Dlna, new Uri("http://192.168.1.34")));
        window.Devices.Items.Add(new Receiver("Living Room", IPAddress.Parse("192.168.1.18"), ReceiverKind.Cast, new Uri("cast://192.168.1.18:8009")));
        window.Devices.SelectedIndex = 0;
        SaveImage(window.Surface, 694, 414, "ready-compact");
        DesignChecks.Ready(window);
        Render("ready");
        DesignChecks.Ready(window);
        Video Sample()
        {
            // Only metadata is needed by these disconnected UI checks.
            string path = Path.Combine(output.FullName, $"{Guid.NewGuid():N}.mp4");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose);
            file.SetLength(1);
            return Video.Open(path);
        }

        var local = Sample();
        window.SelectVideo(local);
        window.VideoTitle.Text = "Midnight in Iceland.mkv";
        if (args.Length > 3) window.VideoFrame.Source = new BitmapImage(new Uri(Path.GetFullPath(args[3])));
        window.VideoDetail.Text = "MKV   ·   2160p   ·   1:52:15   ·   34.2 GB   ·   40.6 Mbps";
        Render("selected");
        if (!window.Play.IsEnabled || window.OpenText.Text != "Change file" ||
            window.Masthead.Visibility == Visibility.Visible || window.CaptionBrand.Visibility != Visibility.Visible)
            throw new InvalidOperationException("The selected video did not switch to the compact caption and play action.");
        window.PlayingOn.Text = "Hisense 50A72NQ";
        var movie = new PlaybackStatus(PlaybackState.Playing, TimeSpan.FromSeconds(2810), TimeSpan.FromSeconds(6735));

        var editor = new TextBox();
        window.Surface.Children.Add(editor);
        if (window.OwnsShortcut(editor) || !window.OwnsShortcut(window.Play))
            throw new InvalidOperationException("Window shortcuts must not intercept text editing.");
        window.Surface.Children.Remove(editor);
        window.SetStartTime("1:99");
        Render("warning");
        DesignChecks.DismissWarning(window);
        window.SetStartTime("1:02:13");
        if (window.PlayLabel.Text != "Resume from 1:02:13") throw new InvalidOperationException("Invalid time entry.");
        window.SetStartTime("0:00");

        void CheckStatus(string expected)
        {
            if (window.PlayState.Text != expected || !window.Pause.IsEnabled || !window.Stop.IsEnabled)
                throw new InvalidOperationException($"Expected {expected} with controls, got {window.PlayState.Text}.");
            DesignChecks.Playback(window, expected);
        }

        window.BeginPlayback(restart: true);
        // A misleading early PLAYING response cannot outrank the lack of a media request.
        window.ShowPlaybackStatus(new(movie, 0, true));
        CheckStatus("Waiting for TV…");
        if (window.Timeline.IsEnabled || window.Elapsed.Text != "0:00" || window.Transfer.Text != "No video request yet")
            throw new InvalidOperationException("A control acknowledgement was presented as media playback.");
        Render("waiting");
        window.ShowPlaybackStatus(new(movie, 0, false, TimeSpan.FromMinutes(2)));
        CheckStatus("Waiting for TV…");
        if (window.Transfer.Text != "No video data sent yet") throw new InvalidOperationException("Metadata read counted as video.");
        window.ShowPlaybackStatus(new(movie with { Position = TimeSpan.Zero }, 1024, false));
        CheckStatus("Loading video…");
        Render("loading");
        window.ShowPlaybackStatus(new(movie with { Position = null }, 1024, false));
        CheckStatus("Playback unconfirmed");
        Render("unconfirmed");
        window.ShowPlaybackStatus(new(movie, 2048, false));
        CheckStatus("Playing on TV");
        window.ShowPlaybackStatus(new(movie with { State = PlaybackState.Buffering }, 2048, false));
        CheckStatus("Buffering…");
        Render("buffering");
        window.ShowPlaybackStatus(new(movie with { State = PlaybackState.Buffering }, 2048, false) { IsStalled = true });
        CheckStatus("Playback stalled");
        Render("stalled");
        window.ShowPlaybackWarning(PlaybackController.NoStatus);
        CheckStatus("TV status unavailable");
        if (window.Elapsed.Text != "46:50" || window.Notice.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Missing reports must keep the clock and avoid duplicate warnings.");
        Render("no-status");
        window.ShowPlaybackStatus(new(movie, 4096, false));
        CheckStatus("Playing on TV");
        window.ShowPlaybackWarning("The TV did not respond to the seek command. Check the connection and try again.");
        Render("status-error");
        DesignChecks.DismissWarning(window);
        CheckStatus("Playing on TV");
        window.FinishPlayback(completed: true);

        void SelectMode(Button button, string name)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.ModeTitle.Text != name || AutomationProperties.GetItemStatus(button) != "Selected" ||
                window.ModeOptions.Children.OfType<Button>().Count(b => AutomationProperties.GetItemStatus(b) == "Selected") != 1)
                throw new InvalidOperationException($"Incorrect mode selection for {name}.");
        }

        // Measure the disconnected popup content without creating a visible desktop window.
        void RenderModes(string name)
        {
            int panelWidth = (int)window.ModeButton.ActualWidth;
            var popup = window.ModePicker.Child;
            popup.Measure(new Size(panelWidth, double.PositiveInfinity));
            SaveImage(popup, panelWidth, (int)Math.Ceiling(popup.DesiredSize.Height), name);
        }

        void CheckPlayback(string? render, bool seekable, bool adaptive = false)
        {
            window.BeginPlayback(restart: false);
            var update = new PlayerUpdate(movie, 14_200_000_000, false, seekable ? null : TimeSpan.FromSeconds(3004))
            { VideoKbps = adaptive ? 12500 : null };
            window.ShowPlaybackStatus(update);
            if (window.SkipBack.IsEnabled != seekable || window.SkipForward.IsEnabled != seekable ||
                window.Timeline.IsEnabled != seekable || window.Timeline.Value != 2810 ||
                window.NoSeek.Visibility != (seekable ? Visibility.Collapsed : Visibility.Visible) ||
                !window.Pause.IsEnabled || !window.Stop.IsEnabled)
                throw new InvalidOperationException($"Incorrect transport state for {window.ModeTitle.Text}.");
            if (!seekable && window.Transfer.Text != "Prepared through 50:04")
                throw new InvalidOperationException("The prepared position was not displayed.");
            if (window.TargetRate.Visibility != (adaptive ? Visibility.Visible : Visibility.Collapsed) ||
                adaptive && (!window.TargetRate.Text.Contains($"{12.5:0.##} Mbps") ||
                             !window.NoSeek.Text.Contains("Adaptive 4K")))
                throw new InvalidOperationException("Incorrect adaptive bitrate display.");
            if (render != null) Render(render);
            if (render == "playing")
            {
                if (window.Pause.ActualHeight is < 52 or > 56 || window.Pause.ActualWidth != window.Pause.ActualHeight)
                    throw new InvalidOperationException("The central playback key is not circular or is too small.");
                DesignChecks.SliderPosition(window.Timeline, 6735);
            }
            if (adaptive)
            {
                window.ShowPlaybackStatus(update with { VideoKbps = 850 });
                if (!window.TargetRate.Text.Contains("850 kbps"))
                    throw new InvalidOperationException("The target rate did not update.");
                window.ShowPlaybackStatus(update with { VideoKbps = null });
                if (window.TargetRate.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("A stale bitrate remained visible.");
            }
            var playingIcon = window.PauseIcon.Data;
            window.ShowPlaybackStatus(update with { Status = movie with { State = PlaybackState.Paused } });
            if (window.PlayState.Text != "Paused" || window.Timeline.IsEnabled != seekable || window.PauseIcon.Data == playingIcon)
                throw new InvalidOperationException($"Incorrect paused state for {window.ModeTitle.Text}.");
            if (render == "playing") Render("paused");
            window.FinishPlayback(completed: true);
        }

        CheckPlayback("playing", true);
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        Render("adaptive-selected");
        RenderModes("modes");
        if (!window.ModeDetail.Text.Contains("compressed") || !window.Play.IsEnabled ||
            !AutomationProperties.GetHelpText(window.ModeButton).Contains("upscaling"))
            throw new InvalidOperationException("Adaptive 4K should describe compression and allow a local file on DLNA.");
        window.Devices.SelectedIndex = 1;
        if (window.Play.IsEnabled || !window.ModeDetail.Text.Contains("DLNA") || !window.ModeDetail.Text.Contains("Direct play"))
            throw new InvalidOperationException("Cast must explain how to switch out of Adaptive 4K.");
        Render("adaptive-cast");
        SelectMode(window.DirectOption, "Direct play");
        if (!window.Play.IsEnabled) throw new InvalidOperationException("Direct play should re-enable Cast.");
        window.Devices.SelectedIndex = 0;
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        CheckPlayback("adaptive-playing", false, adaptive: true);
        SelectMode(window.LowBandwidthOption, "Weak Wi-Fi");
        CheckPlayback("weak-wifi", false);
        SelectMode(window.CompactOption, "Smaller MP4");
        CheckPlayback(null, true);
        SelectMode(window.CompatibleOption, "Compatible MP4");
        CheckPlayback(null, true);
        SelectMode(window.DirectOption, "Direct play");
        CheckPlayback(null, true);

        var saved = TimeSpan.FromSeconds(3733);
        var atSaved = new PlayerUpdate(movie with { Position = saved }, 1000, false);
        window.BeginPlayback(restart: false);
        window.ShowPlaybackStatus(atSaved);
        window.FinishPlayback(completed: false);
        Render("resume");
        if (window.PlayLabel.Text != "Resume from 1:02:13" || !window.PlayFromStart.IsEnabled ||
            window.PlayFromStart.Visibility != Visibility.Visible ||
            AutomationProperties.GetName(window.Play) != window.PlayLabel.Text)
            throw new InvalidOperationException("The saved position and start-over choice were not offered.");

        // A mode change or failed startup must preserve a local bookmark.
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        if (window.BeginPlayback(restart: false) != saved || window.Elapsed.Text != "1:02:13")
            throw new InvalidOperationException("Adaptive 4K did not preserve the bookmark.");
        window.FinishPlayback(completed: false);
        SelectMode(window.LowBandwidthOption, "Weak Wi-Fi");
        if (window.BeginPlayback(restart: false) != saved || window.Elapsed.Text != "1:02:13")
            throw new InvalidOperationException("Weak Wi-Fi did not start at the stored position.");
        window.ShowPlaybackStatus(atSaved with { Status = movie with { Position = TimeSpan.Zero } });
        window.FinishPlayback(completed: false);
        if (window.BeginPlayback(restart: true) != null || window.Elapsed.Text != "0:00")
            throw new InvalidOperationException("Start over did not start at zero.");
        window.FinishPlayback(completed: false);
        window.SelectVideo(local);
        if (window.BeginPlayback(restart: false) != saved)
            throw new InvalidOperationException("A cancelled startup erased the stored position.");
        window.FinishPlayback(completed: true);

        void CheckNoResume()
        {
            if (window.PlayLabel.Text != "Play on TV" || window.PlayFromStart.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("An obsolete resume point is still shown.");
        }

        CheckNoResume();
        window.BeginPlayback(restart: false);
        window.ShowPlaybackStatus(atSaved with { Status = movie with { Position = movie.Duration - TimeSpan.FromSeconds(1) } });
        window.FinishPlayback(completed: false);
        CheckNoResume();
        window.BeginPlayback(restart: false);
        window.ShowPlaybackStatus(atSaved);
        window.FinishPlayback(completed: false);
        window.SelectVideo(Sample());
        CheckNoResume();
        window.SelectVideo(Video.FromLink("https://example.com/movie.mp4"));
        if (window.ModeButton.IsTabStop || window.AdaptiveOption.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Direct web links should not offer Adaptive 4K.");
        Render("direct-link");
        window.BeginPlayback(restart: false);
        window.ShowPlaybackStatus(atSaved);
        window.FinishPlayback(completed: false);
        CheckNoResume();
        window.SelectVideo(Video.FromLink("https://youtu.be/xOvu3VaAXPA"));
        if (window.ModeTitle.Text != "Highest quality" || window.VideoDetail.Text.Contains("2160p") ||
            !window.ModeButton.IsTabStop || window.ModeOptions.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible) != 2)
            throw new InvalidOperationException("The requested quality must be distinct from the actual download.");
        Render("youtube");
        RenderModes("youtube-modes");
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        if (!window.VideoDetail.Text.Contains("Compressed") || window.VideoDetail.Text.Contains("Highest"))
            throw new InvalidOperationException("YouTube adaptive output was incorrectly labeled as original quality.");
        window.Devices.SelectedIndex = 1;
        if (window.Play.IsEnabled || !window.ModeDetail.Text.Contains("Highest quality"))
            throw new InvalidOperationException("YouTube on Cast should direct users to Highest quality.");
        Render("youtube-cast");
        window.Devices.SelectedIndex = 0;
        window.BeginPlayback(restart: true);
        window.ShowPlaybackStatus(atSaved with
        {
            DownloadInfo = new VideoInfo(TimeSpan.FromSeconds(1313.621), 2160, "vp9") { Size = 2_679_250_586 },
            Status = movie with { Position = TimeSpan.FromSeconds(83), Duration = TimeSpan.FromSeconds(1313.621) },
            PreparedThrough = TimeSpan.FromSeconds(112),
            VideoKbps = 6000
        });
        if (!window.VideoDetail.Text.Contains("2160p") || !window.VideoDetail.Text.Contains($"{16.3:0.#} Mbps"))
            throw new InvalidOperationException("Missing the downloaded resolution or average bitrate.");
        Render("youtube-adaptive");
        window.FinishPlayback(completed: false);
        CheckNoResume();
        if (window.VideoDetail.Text.Contains("2160p"))
            throw new InvalidOperationException("A new download should not promise the previous resolution.");
        SelectMode(window.DirectOption, "Highest quality");
        if (!window.VideoDetail.Text.Contains("Highest available quality"))
            throw new InvalidOperationException("The default YouTube quality was not restored.");
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        window.SelectVideo(Video.FromLink("https://example.com/watch?v=test"));
        if (window.ModeTitle.Text != "Web video" || window.ModeButton.IsTabStop || !window.NoticeText.Text.Contains("YouTube"))
            throw new InvalidOperationException("Unsupported web sources need a clear fallback.");
        Render("web-warning");
        window.SelectVideo(local);
        window.SetStartTime("10:00");
        SelectMode(window.AdaptiveOption, "Adaptive 4K");
        CaptureChecks.Verify(window, local, Render, SaveImage);
        CheckNoResume();
        CheckPlayback(null, true);
        SoundChecks.Verify(local, (source, name) =>
        {
            source.Surface.Background = source.Background;
            SaveImage(source.Surface, width, height, name);
        });
        Console.WriteLine(output.FullName);
        return 0;
    }

    private static int CheckPlayer(string path)
    {
        int exitCode = 1;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await PlayerCheck.VerifyAsync(Path.GetFullPath(path));
                exitCode = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return exitCode;
    }
}
