using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private CancellationTokenSource? probe;
    private Video? video;
    private VideoInfo? info;
    private bool IsCapture => video?.Capture != null;
    private string ShareFormat => $"Up to 1080p   ·   {MediaTools.CaptureFrameRate((Devices.SelectedItem as Receiver)?.Kind ?? ReceiverKind.Dlna)} fps target";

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
        else if (picker.WirelessPreview is { } display) ShowWirelessPreview(display);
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
            var audio = ShareAudioText.For(capture.AudioScope);
            AudioStatus.Text = audio.Before;
            Privacy.Text = audio.Description;
            ShareDetails.ToolTip = capture.AudioScope == CaptureAudioScope.ExtendedDisplay
                ? ShareAudioText.ScreenHelp : audio.Description;
            bool extended = capture.Kind == CaptureKind.ExtendedDesktop;
            ShareStage.Text = extended ? "Drag windows to the new screen." :
                window ? "Only this window will be visible." : "Everything on this display will be visible.";
            VideoDetail.Text = ShareFormat;
            SharingText.Text = extended ? "Extending desktop" : window ? "Sharing one window" : "Sharing entire screen";
            return;
        }
        VideoDetail.Text = PlaybackText.Describe(video, info, mode);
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
}
