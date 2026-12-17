using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vesper.Cast;
using Vesper.Core;
using Vesper.Dlna;
using Vesper.Player;
using Microsoft.Win32;

namespace Vesper;

public partial class MainWindow : Window
{
    private readonly IReadOnlyList<IReceiverProvider> providers;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? probe;
    private Video? video;
    private VideoInfo? info;
    private PlaybackMode mode;
    private bool IsCapture => video?.Capture != null;
    private string ShareFormat => $"Up to 1080p   ·   {MediaTools.CaptureFrameRate((Devices.SelectedItem as Receiver)?.Kind ?? ReceiverKind.Dlna)} fps target";
    private bool CanChooseMode => !IsCapture && (video?.Link == null || video.IsYouTubePage);
    private bool ReceiverMismatch => mode == PlaybackMode.Adaptive4K && Devices.SelectedItem is Receiver { Kind: not ReceiverKind.Dlna };
    private bool IsProgressive => mode is PlaybackMode.LowBandwidth or PlaybackMode.Adaptive4K;
    private bool closing;
    private bool Busy => playbackToken != null;

    public MainWindow() : this([new DlnaProvider(), new CastProvider()],
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vesper", "receiver.txt"))
    {
        Loaded += async (_, _) =>
        {
            if (Environment.GetCommandLineArgs() is [_, var file]) OpenFile(file);
            await ScanAsync();
        };
    }

    internal MainWindow(IReadOnlyList<IReceiverProvider> providers, string? preferencePath = null,
        TvAudioController? audio = null)
    {
        this.providers = providers;
        this.preferencePath = preferencePath;
        tvAudio = audio ?? new TvAudioController();
        InitializeComponent();
        tvAudio.Changed += RefreshAudio;
        PreviewMouseDown += DismissSound;
        Deactivated += (_, _) => CloseSound();
        UpdateMode();
        StateChanged += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            Surface.Margin = new Thickness(maximized ? 8 : 0);
            WindowGlyph.Data = (Geometry)FindResource(maximized ? "RestoreOutline" : "MaximizeOutline");
        };
        MaxHeight = SystemParameters.WorkArea.Height;
    }

    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Exit(object sender, RoutedEventArgs e) => Close();

    private void FrameCover(object sender, SizeChangedEventArgs e)
    {
        var (width, height) = (e.NewSize.Width, e.NewSize.Height);
        if (width < 1 || height < 1) return;
        // Crop around the sun at (79%, 40%). Leave room for the swift just
        // above it and the wordmark on the left when the window is narrow.
        double ratio = width * Landscape.ImageSource.Height / (height * Landscape.ImageSource.Width);
        double w = Math.Min(1, ratio), h = Math.Min(1, 1 / ratio);
        double left = Math.Clamp(Math.Max(.723 - .66 * w, .868 - .93 * w), 0, 1 - w);
        Landscape.Viewbox = new Rect(left, .37 * (1 - h), w, h);
        Masthead.Width = Math.Clamp(Math.Min(width * .32, height * .53), 118, 250);
        Masthead.Height = Masthead.Width * .32;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) { e.Cancel = Busy; return; }
        closing = true;
        CloseSound();
        lifetime.Cancel();
        if (running != null)
        {
            e.Cancel = true;
            IsEnabled = false;
            playbackToken?.Cancel();
            await running;
            await Dispatcher.InvokeAsync(Close, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var dialog = new OpenFileDialog
        {
            Title = "Choose a video",
            Filter = $"Video files|{Video.Extensions}",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    internal void OpenFile(string path)
    {
        try
        {
            var file = Video.Open(path);
            SelectVideo(file);
            _ = ProbeVideoAsync(file.FilePath!);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        { Warn(ex.Message); }
    }

    private void Link(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        ShowLinkPrompt(ClipboardLink());
    }

    private void ChooseScreen(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var picker = new CapturePicker(CaptureSources.List, video?.Capture?.Kind ?? CaptureKind.Monitor);
        if (picker.Ask(this) is { } target) SelectVideo(Video.FromCapture(target));
    }

    private static string ClipboardLink()
    {
        try
        {
            var text = Clipboard.GetText().Trim();
            if (Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") return text;
        }
        catch (System.Runtime.InteropServices.COMException) { }
        return "";
    }

    private void ShowLinkPrompt(string initial)
    {
        var link = new Prompt(this, "Paste a video link",
            "The TV opens direct video URLs. For supported web pages, yt-dlp saves one public video temporarily on this PC before playback. Use links you trust and have permission to play.",
            "Use link", initial).Ask();
        if (link == null) return;
        try { SelectVideo(Video.FromLink(link)); }
        catch (ArgumentException ex) { Warn(ex.Message); }
    }

    internal void SelectVideo(Video next)
    {
        CloseSound();
        ClearNotice();
        probe?.Cancel();
        if (next.FilePath == null || !string.Equals(next.FilePath, video?.FilePath, StringComparison.OrdinalIgnoreCase) ||
            video?.Size != next.Size)
            resumePosition = null;
        if (mode == PlaybackMode.Adaptive4K && next.Link != null && !next.IsYouTubePage)
            Warn("Adaptive 4K needs a local file or a YouTube video. You can play this link in its default mode.");
        if (next.Link != null || video?.Link != null || next.Capture != null) mode = PlaybackMode.Direct;
        video = next;
        info = null;
        VideoTitle.Text = next.Title;
        VideoFrame.Source = null;
        OpenButton.ClearValue(StyleProperty);
        Masthead.Visibility = Visibility.Collapsed;
        CaptionBrand.Visibility = VideoDetail.Visibility = Visibility.Visible;
        LinkSymbol.Visibility = next.Link == null ? Visibility.Collapsed : Visibility.Visible;
        CaptureBadge.Visibility = IsCapture ? Visibility.Visible : Visibility.Collapsed;
        if (next.Capture is { } target)
            CaptureSymbol.Data = (Geometry)FindResource(target.Kind == CaptureKind.Window ? "WindowOutline" : "ScreenOutline");
        VideoTitle.ToolTip = next.FilePath ?? next.Title;
        OpenText.Text = IsCapture ? "Open file" : "Change file";
        ShareStage.Visibility = ShareDetails.Visibility = IsCapture ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = IsCapture ? Visibility.Collapsed : Visibility.Visible;
        UpdateMode();
        RefreshDetails();
    }

    private async Task ProbeVideoAsync(string path)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        probe = request;
        try
        {
            var result = await Task.Run(() => MediaTools.ProbeAsync(path, request.Token));
            if (!request.IsCancellationRequested)
            {
                info = result;
                RefreshDetails();
                var preview = await Task.Run(() => LoadPreviewAsync(path, result?.Duration, request.Token));
                if (!request.IsCancellationRequested) VideoFrame.Source = preview;
            }
        }
        finally { if (probe == request) probe = null; }
    }

    private static async Task<BitmapSource?> LoadPreviewAsync(string path, TimeSpan? duration, CancellationToken ct)
    {
        var data = await MediaTools.PreviewAsync(path, duration, ct);
        if (data == null || ct.IsCancellationRequested) return null;
        try
        {
            using var stream = new MemoryStream(data);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is FileFormatException or IOException or NotSupportedException) { return null; }
    }

    private void RefreshDetails()
    {
        if (video == null) return;
        if (video.Capture is { } capture)
        {
            bool window = capture.Kind == CaptureKind.Window;
            ShareDetails.IsChecked = capture.IncludeAudio;
            AudioStatus.Text = window ? "Include app audio" : "Include PC audio";
            Privacy.Text = window ? "Sound from all windows of this app" : "All PC sound, including notifications";
            ShareStage.Text = window ? "Only this window will be visible." : "Everything on this display will be visible.";
            VideoDetail.Text = ShareFormat;
            SharingText.Text = window ? "Sharing one window" : "Sharing entire screen";
            return;
        }
        if (video.Link != null && info == null)
        {
            VideoDetail.Text = video.IsYouTubePage && mode == PlaybackMode.Adaptive4K ? "YouTube   ·   Compressed HEVC   ·   Up to 4K" :
                video.IsYouTubePage ? "YouTube   ·   Highest available quality" :
                video.IsPage ? "Video page" : $"Direct link   ·   {video.Link.IdnHost}";
            return;
        }

        var source = video.IsYouTubePage ? "YouTube" : video.IsPage ? "Web video" : video.Extension[1..].ToUpperInvariant();
        var fields = new List<string> { source };
        if (info is { Height: > 0 }) fields.Add(info.Height + "p");
        if (info?.Duration is { } duration) fields.Add(FormatTime(duration));
        if ((video.Size ?? info?.Size) is long size)
        {
            fields.Add(FormatSize(size));
            if (info?.Duration is { TotalSeconds: > 0 } time)
                fields.Add($"{size * 8d / time.TotalSeconds / 1e6:0.#} Mbps");
        }
        VideoDetail.Text = string.Join("   ·   ", fields);
    }

    private void ChangeAudio(object sender, RoutedEventArgs e)
    {
        if (Busy || !ShareDetails.IsEnabled || video?.Capture is not { } target) return;
        bool include = ShareDetails.IsChecked == true;
        if (target.IncludeAudio != include)
        {
            CloseSound();
            video = Video.FromCapture(target with { IncludeAudio = include });
            RefreshSoundButton();
        }
    }

    private void ToggleMode(object sender, RoutedEventArgs e)
    {
        if (Busy || !CanChooseMode) return;
        ModePicker.IsOpen = true;
    }

    private void PickMode(object sender, RoutedEventArgs e)
    {
        ModePicker.IsOpen = false;
        if (Busy || !CanChooseMode || sender is not Button { Tag: PlaybackMode choice, Visibility: Visibility.Visible }) return;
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
        bool web = video?.Link != null;
        bool youtube = video?.IsYouTubePage == true;
        bool adaptive = mode == PlaybackMode.Adaptive4K;
        bool highestQuality = youtube && mode == PlaybackMode.Direct;
        LowBandwidthOption.Visibility = CompactOption.Visibility = CompatibleOption.Visibility =
            web ? Visibility.Collapsed : Visibility.Visible;
        AdaptiveOption.Visibility = CanChooseMode ? Visibility.Visible : Visibility.Collapsed;
        AdaptiveIcon.Visibility = adaptive ? Visibility.Visible : Visibility.Collapsed;
        QualityIcon.Visibility = highestQuality ? Visibility.Visible : Visibility.Collapsed;
        ModeIcon.Visibility = adaptive || highestQuality ? Visibility.Collapsed : Visibility.Visible;
        DirectOption.Content = youtube ? "Highest quality" : "Direct play";
        AutomationProperties.SetHelpText(DirectOption, youtube ? "Downloads a temporary copy first" : "Original quality, no conversion");
        if (IsCapture)
        {
            ModePicker.IsOpen = false;
        }
        else if (!CanChooseMode)
        {
            ModePicker.IsOpen = false;
            ModeTitle.Text = video!.IsPage ? "Web video" : "Direct link";
            ModeDetail.Text = video.IsPage ? "Downloads a temporary copy first" : "The TV opens the video link";
            ModeIcon.Data = (Geometry)FindResource("LinkOutline");
        }
        else
        {
            var selected = SelectedMode;
            foreach (Button option in ModeOptions.Children)
                AutomationProperties.SetItemStatus(option, option == selected ? "Selected" : "");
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
        ModeDetail.Visibility = mode == PlaybackMode.Direct && CanChooseMode ? Visibility.Collapsed : Visibility.Visible;
        ModeButton.Focusable = ModeButton.IsTabStop = CanChooseMode;
        ModeArrow.Visibility = CanChooseMode ? Visibility.Visible : Visibility.Collapsed;
        Options.IsHitTestVisible = CanChooseMode;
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

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var allowed = !Busy && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        DropOutline.BorderBrush = allowed ? (Brush)FindResource("Accent") : Brushes.Transparent;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOutline.BorderBrush = Brushes.Transparent;
    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOutline.BorderBrush = Brushes.Transparent;
        if (!Busy && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (files.Length == 1) OpenFile(files[0]);
            else Warn("Drop one video at a time.");
        }
        e.Handled = true;
    }

    // Let modal input fields own all editing shortcuts, including paste in Ctrl+G.
    internal bool OwnsShortcut(DependencyObject? source) =>
        source is not TextBoxBase && source != null && Window.GetWindow(source) == this &&
        !OwnedWindows.OfType<Window>().Any(dialog => dialog.IsVisible);

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || !IsActive || !OwnsShortcut(e.OriginalSource as DependencyObject)) return;
        if ((e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control && SoundButton.Visibility == Visibility.Visible)
            || (e.Key == Key.Escape && SoundOpen))
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleSound(this, e);
            return;
        }
        if (SoundOpen || (e.Key == Key.Space && SoundButton.IsKeyboardFocused)) return;
        if (!Busy && e.Key == Key.F1 && !e.IsRepeat)
        {
            e.Handled = true;
            ShowHelp(this, e);
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && !Busy)
        {
            if (e.IsRepeat) return;
            if (e.Key == Key.O) { e.Handled = true; Browse(this, e); }
            if (e.Key == Key.S) { e.Handled = true; ChooseScreen(this, e); }
            if (e.Key == Key.V) { e.Handled = true; Link(this, e); }
            if (e.Key == Key.G && video?.FilePath != null)
            {
                e.Handled = true;
                var input = new Prompt(this, "Start at",
                    "Enter minutes and seconds or hours, minutes and seconds. Use 0:00 to start over.",
                    "Set time", FormatTime(resumePosition ?? TimeSpan.Zero)).Ask();
                if (input != null) SetStartTime(input);
            }
        }
        else if (e.Key == Key.Space && Busy && Transport.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) PauseClicked(this, e);
        }
        else if (e.Key == Key.Escape && Busy) { e.Handled = true; StopClicked(this, e); }
    }

    internal void SetStartTime(string input)
    {
        string[] formats = [@"m\:ss", @"mm\:ss", @"h\:mm\:ss", @"hh\:mm\:ss"];
        if (!TimeSpan.TryParseExact(input, formats, System.Globalization.CultureInfo.InvariantCulture, out var time)
            || time >= info?.Duration)
        {
            Warn("Choose a time within this video, such as 0:30 or 1:02:13.");
            return;
        }
        ClearNotice();
        resumePosition = time > TimeSpan.Zero ? time : null;
        RefreshPlay();
    }

    private void Warn(string message)
    {
        NoticeText.ToolTip = NoticeText.Text = message;
        Notice.Visibility = Visibility.Visible;
        FrameworkElementAutomationPeer.FromElement(NoticeText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
    private void ClearNotice() => Notice.Visibility = Visibility.Collapsed;
    private void Dismiss(object sender, RoutedEventArgs e) => ClearNotice();

    private void ShowHelp(object sender, RoutedEventArgs e) => new SetupGuide { Owner = this }.ShowDialog();
}
