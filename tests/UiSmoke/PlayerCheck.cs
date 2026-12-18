using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Vesper;
using Vesper.Core;

internal sealed class PlayerCheck : IReceiverProvider, IPlaybackSession
{
    private bool disposed;
    private bool stopped;
    private bool paused;
    private bool readFile;
    private bool progressive;
    private bool acknowledgeWithoutReading;
    private bool reportFailure;
    private TimeSpan position;
    private TimeSpan? seekTarget;
    public ReceiverKind Kind => ReceiverKind.Dlna;

    public static async Task VerifyAsync(string path)
    {
        await PreviewChecks.VerifyDisconnectAsync();
        var receiver = new PlayerCheck();
        var window = new MainWindow([receiver]);
        var settings = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(settings, "Dlna/192.168.1.30");
            var storedWindow = new MainWindow([new PlayerCheck { fallbackOnly = true }], settings);
            await storedWindow.ScanAsync();
            if (storedWindow.Devices.SelectedItem is not Receiver { Name: "Saved TV" })
                throw new Exception("Saved receiver was not recovered after an empty multicast scan.");
            storedWindow.Close();
        }
        finally { File.Delete(settings); }
        using var cts = new CancellationTokenSource(45000);
        async Task UntilAsync(Func<bool> done, string description)
        {
            while (!done())
            {
                if (cts.IsCancellationRequested)
                    throw new Exception($"Timeout waiting for {description}. {window.NoticeText.Text}");
                await Task.Delay(50);
            }
            Console.WriteLine($"Passed {description}");
        }
        void Click(Button button)
        {
            if (!button.IsEnabled) throw new Exception($"Disabled button {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        await window.ScanAsync();
        if (window.Play.IsEnabled || window.Devices.Items.Count != 1) throw new Exception("Invalid receiver selection");
        window.OpenFile(path);
        window.SetStartTime("1:02:13");
        if (window.PlayLabel.Text != "Resume from 1:02:13") throw new Exception("Hour timestamp was parsed incorrectly.");
        window.SetStartTime("0:07");
        if (window.PlayLabel.Text != "Resume from 0:07") throw new Exception("Minute timestamp was parsed incorrectly.");
        window.SetStartTime("0:00");
        if (window.PlayLabel.Text != "Play on TV") throw new Exception("Zero timestamp did not clear the bookmark.");
        await UntilAsync(() => window.VideoFrame.Source != null && window.Play.IsEnabled, "local video preview and receiver selection");
        Click(window.LowBandwidthOption);
        if (window.ModeTitle.Text != "Weak Wi-Fi") throw new Exception("Low bandwidth mode was not selected.");
        Click(window.CompatibleOption);
        if (window.ModeTitle.Text != "Compatible MP4") throw new Exception("Compatible mode was not selected.");
        Click(window.DirectOption);
        if (window.ModeTitle.Text != "Direct play") throw new Exception("Direct play was not selected.");
        receiver.acknowledgeWithoutReading = true;
        Click(window.Play);
        await UntilAsync(() => window.PlayState.Text == "Waiting for TV…" && receiver.reportedPlaying,
            "a PLAYING response with no media GET stays in the waiting state");
        if (window.Elapsed.Text != "0:00" || !window.Pause.IsEnabled || !window.Stop.IsEnabled)
            throw new InvalidOperationException("Startup showed stale progress or disabled the remote.");
        Click(window.Stop);
        await UntilAsync(() => receiver.stopped && receiver.disposed && window.Play.Visibility == Visibility.Visible,
            "cancel before the TV requests the video");
        if (window.PlayLabel.Text != "Play on TV") throw new InvalidOperationException("Startup created a false bookmark.");
        receiver.acknowledgeWithoutReading = false;
        Click(window.Play);
        await UntilAsync(() => receiver.readFile && window.PlayState.Text == "Playing on TV", "file sent through actual HTTP server");
        Click(window.Pause);
        await UntilAsync(() => receiver.paused && window.PlayState.Text == "Paused", "pause");
        Click(window.Pause);
        await UntilAsync(() => !receiver.paused, "resume");
        Click(window.Stop);
        await UntilAsync(() => receiver.stopped && receiver.disposed && window.Play.Visibility == Visibility.Visible, "stop and return");
        if (window.PlayLabel.Text != "Resume from 0:02") throw new Exception("Stop did not offer to resume this video.");

        Click(window.Play);
        await UntilAsync(() => receiver.seekTarget == TimeSpan.FromSeconds(2) && window.PlayState.Text == "Playing on TV",
            "direct resume uses receiver seek");
        Click(window.Stop);
        await UntilAsync(() => window.Play.Visibility == Visibility.Visible, "second stop");

        Click(window.LowBandwidthOption);
        Click(window.Play);
        if (window.Elapsed.Text != "0:02") throw new Exception("Timestamp reset during progressive startup.");
        Click(window.Stop);
        await UntilAsync(() => window.Play.Visibility == Visibility.Visible && window.PlayLabel.Text == "Resume from 0:02",
            "cancelled startup preserves position");
        Click(window.Play);
        await UntilAsync(() => receiver.progressive && receiver.seekTarget == null && window.Elapsed.Text == "0:04" &&
            window.PlayState.Text == "Playing on TV" && !window.Timeline.IsEnabled,
            "progressive resume adds the offset to receiver time without seeking");
        Click(window.Stop);
        await UntilAsync(() => window.Play.Visibility == Visibility.Visible && window.PlayLabel.Text == "Resume from 0:04",
            "absolute position retained after progressive stop");

        Click(window.DirectOption);
        Click(window.PlayFromStart);
        if (window.Elapsed.Text != "0:00") throw new Exception("Start over did not reset the timestamp.");
        await UntilAsync(() => !receiver.progressive && receiver.seekTarget == null && window.Elapsed.Text == "0:02" &&
            window.PlayState.Text == "Playing on TV", "start over ignores the previous bookmark");
        receiver.reportFailure = true;
        await UntilAsync(() => window.Play.Visibility == Visibility.Visible && window.Play.IsEnabled &&
            window.Notice.Visibility == Visibility.Visible && window.PlayLabel.Text == "Resume from 0:02",
            "receiver failure preserves the latest position");
        receiver.reportFailure = false;
        Click(window.Play);
        await UntilAsync(() => receiver.seekTarget == TimeSpan.FromSeconds(2) && window.PlayState.Text == "Playing on TV",
            "retry resumes at the saved position");
        Click(window.Stop);
        await UntilAsync(() => receiver.stopped && receiver.disposed && window.Play.Visibility == Visibility.Visible, "final stop");
        window.Close();
    }

    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct)
    {
        if (fallbackOnly) return Task.CompletedTask;
        var tv = new Receiver("Loopback", IPAddress.Loopback, Kind, new Uri("http://127.0.0.1/"));
        found(tv);
        found(tv);
        return Task.CompletedTask;
    }

    public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
    {
        disposed = stopped = paused = readFile = reportedPlaying = false;
        progressive = source.IsProgressive;
        seekTarget = null;
        position = TimeSpan.FromSeconds(2);
        if (acknowledgeWithoutReading) return this;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var result = await client.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        result.EnsureSuccessStatusCode();
        await using var stream = await result.Content.ReadAsStreamAsync(ct);
        if (progressive)
            await stream.ReadExactlyAsync(new byte[188], ct);
        else
            await stream.CopyToAsync(Stream.Null, ct);
        readFile = true;
        return this;
    }

    private bool fallbackOnly;
    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) =>
        Task.FromResult<Receiver?>(fallbackOnly && address.ToString() == "192.168.1.30" ?
            new Receiver("Saved TV", address, Kind, new Uri("http://192.168.1.30/")) : null);
    public ValueTask DisposeAsync() { disposed = true; return ValueTask.CompletedTask; }
    public Task PauseAsync(CancellationToken ct) { paused = true; return Task.CompletedTask; }
    public Task ResumeAsync(CancellationToken ct) { paused = false; return Task.CompletedTask; }
    public Task SeekAsync(TimeSpan target, CancellationToken ct) { seekTarget = position = target; return Task.CompletedTask; }
    public Task StopAsync(CancellationToken ct) { stopped = true; return Task.CompletedTask; }
    private bool reportedPlaying;
    public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
    {
        reportedPlaying = !reportFailure && !paused;
        return Task.FromResult(reportFailure ? new PlaybackStatus(PlaybackState.Error, Message: "Mock interruption") :
            new PlaybackStatus(paused ? PlaybackState.Paused : PlaybackState.Playing, position, TimeSpan.FromSeconds(14)));
    }
}
