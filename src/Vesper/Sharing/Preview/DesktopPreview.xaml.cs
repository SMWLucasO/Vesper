using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vesper.Player;

namespace Vesper;

public partial class DesktopPreview : Window
{
    private readonly DesktopLayout.Output source;
    private readonly string sourceTitle;
    private readonly WriteableBitmap image;
    private readonly CancellationTokenSource lifetime = new();
    private readonly PreviewInteraction? interaction;
    private volatile bool hovering;
    public event Action<string>? Failed;
    internal event Action<bool>? AudioChanged;

    internal DesktopPreview(DesktopLayout.Output source, string title, bool interactive = false)
    {
        this.source = source;
        InitializeComponent();
        sourceTitle = SourceTitle.Text = title;
        var audio = interactive ? ShareAudioText.Screen : ShareAudioText.Computer;
        AudioSwitch.Content = audio.During;
        string help = interactive ? ShareAudioText.ScreenHelp : audio.Description;
        AudioSwitch.ToolTip = help;
        System.Windows.Automation.AutomationProperties.SetHelpText(AudioSwitch, help);
        Title = $"Preview · {title} – Vesper";
        var (width, height) = MonitorFrames.Fit(source.Width, source.Height);
        image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        Viewport.Width = width;
        Viewport.Height = height;
        Desktop.Source = image;

        var area = SystemParameters.WorkArea;
        double maxWidth = Math.Min(800, area.Width * .6);
        double maxHeight = Math.Min(680, area.Height * .65);
        double scale = Math.Min(maxWidth / width, maxHeight / height);
        Width = Math.Max(MinWidth, Math.Round(width * scale) + 2);
        Height = Math.Max(MinHeight, Math.Round(height * scale) + 38);
        Left = Math.Max(area.Left, area.Right - Width - 20);
        Top = Math.Max(area.Top, area.Bottom - Height - 20);

        if (interactive)
        {
            interaction = new PreviewInteraction(Viewport, source, message => Failed?.Invoke(message));
            Viewport.MouseEnter += (_, _) => hovering = true;
            Viewport.MouseLeave += (_, _) => hovering = false;
            System.Windows.Automation.AutomationProperties.SetHelpText(Desktop, "Click or drag to control the extended screen.");
        }
        StateChanged += (_, _) =>
        {
            bool maximized = WindowState == WindowState.Maximized;
            Frame.Margin = maximized ? new Thickness(8) : default;
            SizeIcon.Data = (Geometry)FindResource(maximized ? "RestoreOutline" : "MaximizeOutline");
        };
    }

    private void ToggleSize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    internal void SetAudioHint(string? hint)
    {
        SourceTitle.Text = hint ?? sourceTitle;
        SourceTitle.ToolTip = hint;
    }

    internal void SetAudioState(bool? enabled)
    {
        AudioSwitch.Visibility = enabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
        AudioSwitch.IsChecked = enabled == true;
    }

    private void OnAudioClick(object sender, RoutedEventArgs e) => AudioChanged?.Invoke(AudioSwitch.IsChecked == true);

    protected override async void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Keep the floating preview out of capture when it crosses the source.
        const uint excludeFromCapture = 0x11;
        SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, excludeFromCapture);

        var token = lifetime.Token;
        try
        {
            await MonitorFrames.RunAsync(source, (frame, cursor) =>
            {
                // Wait for this copy before reusing the DIB. A busy dispatcher
                // slows the preview instead of accumulating queued frames.
                Dispatcher.Invoke(() => Paint(frame, cursor), DispatcherPriority.Background, token);
            }, token, () => hovering);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ExternalException or ArgumentException)
        {
            if (!token.IsCancellationRequested) Failed?.Invoke("Preview unavailable. Check that the display is still connected.");
        }
        finally
        {
            if (!token.IsCancellationRequested) Close();
            lifetime.Dispose();
        }
    }

    internal void Paint(ThumbnailBuffer frame, MonitorFrames.Pointer? cursor)
    {
        if (lifetime.IsCancellationRequested) return;
        image.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels,
            frame.Stride * frame.Height, frame.Stride);
        interaction?.FrameReady();
        Pointer.Visibility = cursor == null ? Visibility.Collapsed : Visibility.Visible;
        if (cursor is { } position)
        {
            Canvas.SetLeft(Pointer, position.X * frame.Width);
            Canvas.SetTop(Pointer, position.Y * frame.Height);
        }
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        interaction?.Dispose();
        lifetime.Cancel();
        Desktop.Source = null;
        base.OnClosed(e);
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
