using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Vesper.Player;
using Pixel = Vesper.WindowsTouch.Pixel;

namespace Vesper;

/// <summary>Maps the displayed image only. The Viewbox removes scaling and letterboxing from local coordinates.</summary>
internal sealed class PreviewInteraction : IDisposable
{
    private readonly FrameworkElement viewport;
    private readonly DesktopLayout.Output source;
    private readonly Action<string> warn;
    private readonly WindowsTouch touch = new();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private long frameTime;
    private Point point;

    internal PreviewInteraction(FrameworkElement viewport, DesktopLayout.Output source, Action<string> warn)
    {
        this.viewport = viewport;
        this.source = source;
        this.warn = warn;
        viewport.MouseLeftButtonDown += Press;
        viewport.MouseMove += Move;
        viewport.MouseLeftButtonUp += Release;
        viewport.LostMouseCapture += LostCapture;
        timer.Tick += Tick;
    }

    internal void FrameReady() => frameTime = Stopwatch.GetTimestamp();

    internal static Pixel? Map(DesktopLayout.Output source, Size size, Point point)
    {
        if (size.Width <= 0 || size.Height <= 0 || source.Width <= 0 || source.Height <= 0 ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y)) return null;
        int x = Math.Clamp((int)(point.X / size.Width * source.Width), 0, source.Width - 1);
        int y = Math.Clamp((int)(point.Y / size.Height * source.Height), 0, source.Height - 1);
        return new(source.X + x, source.Y + y);
    }

    private void Press(object sender, MouseButtonEventArgs e)
    {
        if (touch.Active || frameTime == 0 || e.StylusDevice != null) return;
        point = e.GetPosition(viewport);
        if (!new Rect(viewport.RenderSize).Contains(point) || !viewport.CaptureMouse()) return;
        e.Handled = true;
        if (Forward(touch.Press)) timer.Start();
    }

    private void Move(object sender, MouseEventArgs e)
    {
        if (touch.Active && e.StylusDevice == null) point = e.GetPosition(viewport);
    }

    private void Release(object sender, MouseButtonEventArgs e)
    {
        if (!touch.Active || e.StylusDevice != null) return;
        e.Handled = true;
        point = e.GetPosition(viewport);
        Forward(touch.Release);
        Stop();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!touch.Active || !viewport.IsMouseCaptured || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            Stop();
            return;
        }
        Forward(touch.Move);
    }

    private bool Forward(Action<Pixel> send)
    {
        try
        {
            // A monitor can disappear between the last preview frame and a click.
            if (Stopwatch.GetElapsedTime(frameTime) < TimeSpan.FromMilliseconds(750) &&
                Map(source, viewport.RenderSize, point) is { } pixel &&
                PresentationSource.FromVisual(viewport) is HwndSource window &&
                WindowFromPhysicalPoint(pixel) is var hit && hit != 0 && hit != window.Handle &&
                DesktopLayout.PreviewInputOrigin(source) is { } origin)
            {
                send(new Pixel(pixel.X - origin.X, pixel.Y - origin.Y));
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception) { }
        Stop();
        warn("Preview input unavailable. Keep the preview on a different screen and check the display connection.");
        return false;
    }

    private void LostCapture(object sender, MouseEventArgs e) => Stop();

    private void Stop()
    {
        timer.Stop();
        touch.Cancel();
        if (viewport.IsMouseCaptured) viewport.ReleaseMouseCapture();
    }

    public void Dispose()
    {
        Stop();
        touch.Dispose();
        timer.Tick -= Tick;
        viewport.MouseLeftButtonDown -= Press;
        viewport.MouseMove -= Move;
        viewport.MouseLeftButtonUp -= Release;
        viewport.LostMouseCapture -= LostCapture;
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPhysicalPoint(Pixel point);
}
