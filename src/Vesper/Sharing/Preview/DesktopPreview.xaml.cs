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
    private readonly WriteableBitmap image;
    private readonly CancellationTokenSource lifetime = new();
    public event Action<string>? Failed;

    internal DesktopPreview(DesktopLayout.Output source, string title)
    {
        this.source = source;
        InitializeComponent();
        SourceTitle.Text = title;
        Title = $"Preview · {title} – Vesper";
        var (width, height) = MonitorFrames.Fit(source.Width, source.Height);
        image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        Viewport.Width = width;
        Viewport.Height = height;
        Desktop.Source = image;

        var area = SystemParameters.WorkArea;
        double scale = Math.Min(384d / width, 344d / height);
        Width = Math.Max(MinWidth, Math.Round(width * scale) + 2);
        Height = Math.Max(MinHeight, Math.Round(height * scale) + 38);
        Left = Math.Max(area.Left, area.Right - Width - 20);
        Top = Math.Max(area.Top, area.Bottom - Height - 20);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Keep the floating preview out of capture when it crosses the source.
        const uint excludeFromCapture = 0x11;
        SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, excludeFromCapture);
        StartPreview();
    }

    private async void StartPreview()
    {
        var token = lifetime.Token;
        try
        {
            await Task.Factory.StartNew(() => MonitorFrames.Run(source, (frame, cursor) =>
            {
                // Wait for this copy before reusing the DIB. A busy dispatcher
                // slows the preview instead of accumulating queued frames.
                Dispatcher.Invoke(() => Paint(frame, cursor), DispatcherPriority.Background, token);
            }, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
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
        lifetime.Cancel();
        Desktop.Source = null;
        base.OnClosed(e);
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
