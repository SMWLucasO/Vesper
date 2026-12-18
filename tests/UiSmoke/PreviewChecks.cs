using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Vesper;
using Vesper.Player;

internal static class PreviewChecks
{
    public static async Task VerifyDisconnectAsync()
    {
        // A non-existent source must shut down without substituting a desktop.
        var missing = new DesktopLayout.Output("missing", "tv", "TV", true, 1920, 0, 1920, 1080);
        var preview = new DesktopPreview(missing, missing.Name) { Left = -30000, Top = -30000, Opacity = 0 };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        preview.Closed += (_, _) => closed.TrySetResult();
        preview.Show();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (preview.Desktop.Source != null || preview.IsVisible)
            throw new InvalidOperationException("The disconnected display retained a visible preview.");
        Console.WriteLine("Passed automatic preview shutdown on disconnect");
    }

    // Use an in-memory source DC. No pixels from the runner's desktop are read.
    public static void Verify(Action<UIElement, int, int, string> save)
    {
        var display = new DesktopLayout.Output("simulated", "tv", "Living room TV", true, -3840, -120, 3840, 2160);
        if (MonitorFrames.Fit(3840, 2160) != (960, 540) || MonitorFrames.Fit(1080, 1920) != (405, 720) ||
            MonitorFrames.Fit(512, 384) != (512, 384))
            throw new InvalidOperationException("The preview is stretched or upscaled.");

        var viewport = new Size(960, 540);
        if (PreviewInteraction.Map(display, viewport, new Point(480, 270)) != new WindowsTouch.Pixel(-1920, 960) ||
            PreviewInteraction.Map(display, viewport, new Point(-12, -16)) != new WindowsTouch.Pixel(-3840, -120) ||
            PreviewInteraction.Map(display, viewport, new Point(1002, 550)) != new WindowsTouch.Pixel(-1, 2039) ||
            PreviewInteraction.Map(display, default, new Point()) != null)
            throw new InvalidOperationException("Preview gestures must stay on the selected screen.");

        var pointer = MonitorFrames.RelativePointer(display, -1920, 960);
        if (pointer is not { X: 0.5, Y: 0.5 } || MonitorFrames.RelativePointer(display, 0, 0) != null ||
            MonitorFrames.RelativePointer(display, -3841, -120) != null)
            throw new InvalidOperationException("The pointer should follow only the extended screen.");

        using var source = new ThumbnailBuffer(0, 1280, 720);
        using var thumbnail = new ThumbnailBuffer(source.Context, 960, 540);
        var pixels = new int[1280 * 720];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = i / 1280 < 360 ? 0x203961 : 0x15233C;
        Marshal.Copy(pixels, 0, source.Pixels, pixels.Length);
        thumbnail.ScaleFrom(source.Context, 1280, 720);
        var preview = new DesktopPreview(display, display.Name, interactive: true);
        preview.SetAudioState(false);
        if (preview.Width < Math.Min(650, SystemParameters.WorkArea.Width * .5) ||
            preview.AudioSwitch.Visibility != Visibility.Visible || preview.AudioSwitch.IsChecked != false ||
            !Equals(preview.AudioSwitch.Content, "Share screen audio"))
            throw new InvalidOperationException("The interactive preview lost its size or live audio switch.");
        var changes = new List<bool>();
        preview.AudioChanged += changes.Add;
        preview.AudioSwitch.IsChecked = true;
        preview.AudioSwitch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        preview.SetAudioState(false);
        if (!changes.SequenceEqual([true]) || preview.AudioSwitch.IsChecked != false)
            throw new InvalidOperationException("A preview click should send one audio change without echoing a sync.");
        preview.Paint(thumbnail, pointer);
        if (Canvas.GetLeft(preview.Pointer) != 480 || Canvas.GetTop(preview.Pointer) != 270 ||
            preview.Pointer.Visibility != Visibility.Visible || !preview.Topmost || preview.ShowActivated)
            throw new InvalidOperationException("Incorrect preview window or pointer placement.");
        var image = (BitmapSource)preview.Desktop.Source;
        var frame = new int[960 * 540];
        image.CopyPixels(frame, 960 * 4, 0);
        if ((frame[0] & 0xFFFFFF) != pixels[0] || (frame[^1] & 0xFFFFFF) != pixels[^1])
            throw new InvalidOperationException("Incorrect preview pixel colors or row orientation.");

        Array.Fill(pixels, 0xFFA16E);
        Marshal.Copy(pixels, 0, source.Pixels, pixels.Length);
        thumbnail.ScaleFrom(source.Context, 1280, 720);
        preview.Paint(thumbnail, null);
        image.CopyPixels(frame, 960 * 4, 0);
        if (!ReferenceEquals(image, preview.Desktop.Source) || (frame[0] & 0xFFFFFF) != pixels[0] ||
            (frame[^1] & 0xFFFFFF) != pixels[^1] || preview.Pointer.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The next frame didn't refresh in place or retained an old pointer.");

        // Render the app's sample artwork as the preview content for visual checks.
        preview.Paint(thumbnail, pointer);
        var sample = new BitmapImage(new Uri("pack://application:,,,/Vesper;component/Assets/Dusk.png"));
        preview.Desktop.Source = sample;
        save((UIElement)preview.Content, (int)preview.Width, (int)preview.Height, "desktop-preview");
        preview.SetAudioState(true);
        preview.SetAudioHint(ShareAudioText.Hint(DisplayAudioState.SharedFirefox));
        save((UIElement)preview.Content, (int)preview.Width, (int)preview.Height, "desktop-preview-firefox");
        preview.SetAudioHint(null);
        if (preview.SourceTitle.Text != display.Name)
            throw new InvalidOperationException("The audio warning outlived its source.");
        preview.Close();
    }
}
