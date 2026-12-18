using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Vesper.Core;
using Vesper.Player;

namespace CaptureCheck;

// This opt-in integration test shares only its own synthetic window and uses
// loopback for the receiver. It never requests a desktop or system audio.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        bool patternOnly = args is ["--pattern"];
        var label = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 17,
            Text = "Vesper window test",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var window = new Window
        {
            Width = 320,
            Height = 180,
            Title = patternOnly ? "Vesper test pattern" : "Vesper loopback check",
            Background = Brushes.DarkSlateBlue,
            ShowActivated = false,
            ShowInTaskbar = patternOnly,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize
        };
        // A standalone source for testing the desktop picker. This mode never
        // captures or connects to anything and closes itself after three minutes.
        if (patternOnly)
        {
            application.ShutdownMode = ShutdownMode.OnLastWindowClose;
            window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
            window.MouseLeftButtonDown += (_, _) => window.DragMove();
            window.Width = 640;
            window.Height = 360;
            window.Background = new LinearGradientBrush(Color.FromRgb(15, 22, 42), Color.FromRgb(40, 37, 89), 24);
            var accent = new SolidColorBrush(Color.FromRgb(102, 237, 215));
            var brand = new TextBlock
            {
                Text = "Vesper",
                Foreground = accent,
                FontFamily = new FontFamily("Segoe UI Semibold"),
                FontSize = 32,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 60, 0, 0)
            };
            label.FontFamily = new FontFamily("Consolas");
            label.FontSize = 78;
            label.Text = "00:00.000";
            var track = new Border
            {
                Height = 4,
                Background = new SolidColorBrush(Color.FromRgb(70, 77, 117)),
                Margin = new Thickness(64, 0, 64, 80),
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Bottom
            };
            var movement = new TranslateTransform();
            var dot = new Border
            {
                Height = 20,
                Width = 20,
                Background = accent,
                RenderTransform = movement,
                Margin = new Thickness(54, 0, 0, 72),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            window.Content = new Grid { Children = { brand, label, track, dot } };
            var elapsed = Stopwatch.StartNew();
            void Animate(object? sender, EventArgs e)
            {
                var now = elapsed.Elapsed;
                label.Text = $@"{now:mm\:ss\.fff}";
                movement.X = 256 * (1 - Math.Cos(Math.PI * now.TotalSeconds / 2));
            }
            CompositionTarget.Rendering += Animate;
            var expiry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
            expiry.Tick += (_, _) => window.Close();
            window.Closed += (_, _) => { expiry.Stop(); CompositionTarget.Rendering -= Animate; };
            expiry.Start();
            return application.Run(window);
        }
        var marker = new SolidColorBrush(Colors.Coral);
        window.Content = new Grid
        {
            Children = { label, new Border
        {
            Width = 24, Height = 14, Margin = new Thickness(68, 23, 0, 0), Background = marker,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        } }
        };
        bool moving = !args.Contains("--static");
        window.ContentRendered += async (_, _) =>
        {
            var clock = Stopwatch.StartNew();
            int frame = 0;
            void Render(object? sender, EventArgs e)
            {
                double phase = frame++ * Math.PI / 14;
                marker.Color = Color.FromRgb((byte)(135 + 100 * Math.Cos(phase)), (byte)(135 + 100 * Math.Sin(phase)), 142);
                label.Text = $"Vesper · {clock.Elapsed.TotalSeconds:F2} s";
            }
            if (moving) CompositionTarget.Rendering += Render;
            try
            {
                var kind = args.Contains("--cast") ? ReceiverKind.Cast : ReceiverKind.Dlna;
                await VerifyAsync(window, new ReceiverStub(kind), args.Contains("--app-sound"),
                    args.Contains("--toggle-sound"), args.Contains("--close"), args.Contains("--long") ? 45 : 8, moving);
                application.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                application.Shutdown(1);
            }
            finally { CompositionTarget.Rendering -= Render; }
        };
        return application.Run(window);
    }

    private static async Task VerifyAsync(Window window, ReceiverStub receiver, bool audio,
        bool toggleAudio, bool closeSource, int seconds, bool moving)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 35));
        var ct = timeout.Token;
        var target = new CaptureTarget(CaptureKind.Window, new WindowInteropHelper(window).Handle,
            (uint)Environment.ProcessId, window.Title, audio)
        {
            LiveAudio = toggleAudio ? new LiveAudio(audio) : null
        };
        var source = Video.FromCapture(target);
        var clock = Stopwatch.StartNew();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        PlayerUpdate? update = null;
        var controller = new PlaybackController { Updated = state => update = state, Warning = Console.WriteLine };
        var run = controller.RunAsync(receiver, receiver.Device, source, PlaybackMode.Direct,
            new Progress<string>(Console.WriteLine), request.Token);
        try
        {
            if (await Task.WhenAny(run, receiver.Loaded.Task) == run) await run;
            var live = await receiver.Loaded.Task.WaitAsync(ct);
            Console.WriteLine($"Ready in {clock.Elapsed.TotalSeconds:F2}s, {live.ContentType}, app sound {audio}");
            if (live is not { IsProgressive: true, IsLive: true, Title: "Shared window", Duration: null })
                throw new InvalidDataException("Incorrect live metadata.");
            int fps = receiver.Kind == ReceiverKind.Cast ? 30 : 60;
            var decoding = DecodedStream.VerifyAsync(live.Url, window, clock, seconds, fps, moving, ct);
            if (target.LiveAudio is { } control)
            {
                foreach (bool enabled in new[] { !audio, audio, !audio, audio })
                {
                    if (await Task.WhenAny(decoding, Task.Delay(1000, ct)) == decoding)
                    {
                        await decoding;
                        throw new InvalidOperationException("The stream ended during a sound change.");
                    }
                    ct.ThrowIfCancellationRequested();
                    if (control.Failed) throw new InvalidOperationException("Live app sound failed.");
                    control.Enabled = enabled;
                    Console.WriteLine($"Switched app playback capture {(enabled ? "on" : "off")}.");
                }
            }
            await decoding;
            if (target.LiveAudio?.Failed == true) throw new InvalidOperationException("Live app sound failed.");
            if (update is not { BytesSent: > 0, IsLive: true, IsStarting: false, PreparedThrough: null })
                throw new InvalidDataException("A live receiver with a zero clock should still show progress.");
            Console.WriteLine($"Delivered {update.BytesSent} bytes in {clock.Elapsed.TotalSeconds:F2}s.");
            if (closeSource)
            {
                window.Close();
                try
                {
                    await run.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    throw new InvalidOperationException("Closing the window did not report the missing source.");
                }
                catch (IOException) { Console.WriteLine("Capture stopped when the window closed."); }
            }
        }
        finally
        {
            if (!run.IsCompleted)
            {
                request.Cancel();
                try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        if (!receiver.Disposed || (!closeSource && !receiver.Stopped))
            throw new InvalidOperationException("The capture session did not shut down cleanly.");
    }

    private sealed class ReceiverStub(ReceiverKind kind) : IReceiverProvider, IPlaybackSession
    {
        public ReceiverKind Kind => kind;
        public Receiver Device { get; } = new("Loopback", IPAddress.Loopback, kind, new Uri("http://127.0.0.1/"));
        public TaskCompletionSource<MediaSource> Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Stopped { get; private set; }
        public bool Disposed { get; private set; }
        public Task<IPlaybackSession> PlayAsync(Receiver device, MediaSource source, CancellationToken ct)
        {
            Loaded.SetResult(source);
            return Task.FromResult<IPlaybackSession>(this);
        }
        public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) => throw new NotSupportedException();
        public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task ResumeAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SeekAsync(TimeSpan position, CancellationToken ct) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken ct) { Stopped = true; return Task.CompletedTask; }
        public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct) =>
            Task.FromResult(new PlaybackStatus(PlaybackState.Playing, TimeSpan.Zero));
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
