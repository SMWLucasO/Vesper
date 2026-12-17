using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private CancellationTokenSource? playbackToken;
    private PlaybackController? controller;
    private Task? running;
    private bool paused;
    private bool dragging;
    private bool commandPending;
    private TimeSpan? length;
    private TimeSpan lastPosition;
    private TimeSpan? resumePosition;
    private bool hasProgress;
    private bool receivedUpdate;
    private readonly Stopwatch captureClock = new();

    // Keep the PC awake while streaming. Only screen sharing needs the display awake.
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 1;
    private const uint DisplayRequired = 2;

    private static string FormatTime(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.##} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.#} MB",
        >= 1000 => $"{bytes / 1000d:0.#} KB",
        _ => $"{bytes} B"
    };

    private async void PlayClicked(object sender, RoutedEventArgs e)
    {
        if (video == null || Devices.SelectedItem is not Receiver tv || Busy) return;
        if (ReceiverMismatch || (mode == PlaybackMode.Adaptive4K && !CanChooseMode))
        {
            Warn("Adaptive 4K requires a DLNA TV and either a local file or a YouTube video. Select another mode to continue.");
            return;
        }
        running = PlayAsync(tv, video, restart: sender == PlayFromStart);
        await running;
        running = null;
    }

    private async Task PlayAsync(Receiver tv, Video item, bool restart)
    {
        using var request = new CancellationTokenSource();
        playbackToken = request;
        ClearNotice();
        var startPosition = BeginPlayback(restart);
        PlayingOn.Text = tv.Name;
        var progress = new Progress<string>(message =>
        {
            if (request == playbackToken && !request.IsCancellationRequested && !receivedUpdate)
                PlayState.Text = message;
        });
        using var trace = PlaybackTrace.OpenOnce();
        controller = new PlaybackController
        {
            Updated = UpdateStatus,
            Warning = ShowPlaybackWarning,
            WarningResolved = message => { if (NoticeText.Text == message) ClearNotice(); },
            ServerStarted = trace == null ? null : trace.ObserveServer,
            Sampled = trace == null ? null : trace.Record
        };
        SetThreadExecutionState(Continuous | SystemRequired | (IsCapture ? DisplayRequired : 0));
        try
        {
            var provider = providers.Single(p => p.Kind == tv.Kind);
            await controller.RunAsync(provider, tv, item, mode, progress, request.Token, length, startPosition);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { Warn(ex.Message); }
        finally
        {
            SetThreadExecutionState(Continuous);
            playbackToken = null;
            FinishPlayback(controller.Completed);
            controller = null;
        }
    }

    internal TimeSpan? BeginPlayback(bool restart)
    {
        SetPlayingView(true);
        receivedUpdate = false;
        if (IsCapture)
        {
            ResetReadout();
            captureClock.Restart();
        }
        var startPosition = restart || IsCapture ? null : resumePosition;
        SetPlaybackState(startPosition.HasValue ? "Resuming…" : "Starting…", loading: true);
        StopText.Text = IsCapture ? "Stop sharing" : "Cancel";
        Stop.ToolTip = IsCapture ? "Stop sharing (Esc)" : "End playback (Esc)";
        Transfer.Text = "";
        TargetRate.Visibility = Visibility.Collapsed;
        length = IsCapture ? null : info?.Duration;
        hasProgress = false;
        lastPosition = startPosition ?? TimeSpan.Zero;
        Timeline.Visibility = length.HasValue ? Visibility.Visible : Visibility.Hidden;
        Timeline.Maximum = length?.TotalSeconds ?? 1;
        Timeline.Value = lastPosition.TotalSeconds;
        Elapsed.Text = FormatTime(lastPosition);
        Total.Text = length == null ? "–:––" : FormatTime(length.Value);
        return startPosition;
    }

    internal void FinishPlayback(bool completed)
    {
        captureClock.Stop();
        LiveReadout.Visibility = Visibility.Collapsed;
        if (video?.IsPage == true)
        {
            // A replay fetches a fresh copy. The available formats may have changed.
            info = null;
            RefreshDetails();
        }
        // A cancelled or failed startup must leave the previous position intact.
        if (completed || video?.FilePath == null)
            resumePosition = null;
        else if (hasProgress)
            resumePosition = lastPosition.TotalSeconds >= 1 && (length == null || (length.Value - lastPosition).TotalSeconds > 3)
                ? lastPosition : null;
        SetPlayingView(false);
    }

    private void SetPlayingView(bool playing)
    {
        CloseSound();
        var idle = playing ? Visibility.Collapsed : Visibility.Visible;
        var active = playing ? Visibility.Visible : Visibility.Collapsed;
        SourceActions.Visibility = Play.Visibility = Selection.Visibility = idle;
        Options.Visibility = IsCapture ? Visibility.Collapsed : idle;
        if (IsCapture)
        {
            ShareDetails.Visibility = idle;
            ShareDetails.IsEnabled = !playing;
            string sound = video!.Capture! switch
            {
                { IncludeAudio: false } => "Audio off",
                { Kind: CaptureKind.Window } => "App audio on",
                _ => "All PC audio on"
            };
            VideoDetail.Text = playing ? $"{ShareFormat}   ·   {sound}" : ShareFormat;
            ShareStage.Visibility = idle;
        }
        PlayState.Visibility = Controls.Visibility = NowPlaying.Visibility = active;
        TimelinePanel.Visibility = IsCapture ? Visibility.Collapsed : active;
        Transport.Visibility = IsCapture ? Visibility.Collapsed : Visibility.Visible;
        Sharing.Visibility = IsCapture ? active : Visibility.Collapsed;
        Title = playing && IsCapture ? SharingText.Text + " – Vesper" : "Vesper";
        StatusProgress.Visibility = Visibility.Collapsed;
        Stop.IsEnabled = true;
        Transport.IsEnabled = Timeline.IsEnabled = false;
        SkipBack.IsEnabled = SkipForward.IsEnabled = !IsProgressive;
        NoSeek.Text = $"{ModeTitle.Text} · seeking unavailable";
        NoSeek.Visibility = playing && IsProgressive ? Visibility.Visible : Visibility.Collapsed;
        dragging = commandPending = false;
        SetPaused(false);
        RefreshPlay();
    }

    private void UpdateStatus(PlayerUpdate update)
    {
        if (playbackToken is not { IsCancellationRequested: false }) return;
        if (!receivedUpdate && Devices.SelectedItem is Receiver device) Remember(device);
        ShowPlaybackStatus(update);
    }

    private void SetPlaybackState(string message, bool loading = false, bool warning = false)
    {
        StatusProgress.Visibility = loading && SystemParameters.ClientAreaAnimation ? Visibility.Visible : Visibility.Collapsed;
        if (message == PlayState.Text) return;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, warning || IsCapture ? "Alert" : "Accent");
        PlayState.SetResourceReference(ForegroundProperty, warning ? "White" : "Accent");
        PlayState.Text = message;
        FrameworkElementAutomationPeer.FromElement(PlayState)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal void ShowPlaybackWarning(string message)
    {
        if (message != PlaybackController.NoStatus)
        {
            Warn(message);
            return;
        }

        if (playbackToken?.IsCancellationRequested == true) return;
        SetPlaybackState("TV status unavailable", warning: true);
        if (IsCapture) ResetReadout();
        Transfer.Text = IsCapture ? "Capture is still active" :
            hasProgress ? $"Last reported at {FormatTime(lastPosition)}" : "Playback not confirmed";
        TargetRate.Visibility = Visibility.Collapsed;
    }

    internal void ShowPlaybackStatus(PlayerUpdate update)
    {
        receivedUpdate = true;
        if (IsCapture)
        {
            // Live receivers need not report a position. A GET confirms video
            // transfer, but does not establish that a TV has displayed a frame.
            long sent = update.BytesSent ?? 0;
            bool pending = update.WaitingForRequest || sent == 0;
            SetPlaybackState(pending ? "Waiting for TV…" : "Sending live video", loading: pending);
            Transfer.Text = pending ? "No video data sent yet" : $"{FormatSize(sent)} sent";
            UpdateReadout(update, captureClock.Elapsed);
            return;
        }
        if (update.DownloadInfo != null && video?.IsPage == true)
        {
            info = update.DownloadInfo;
            RefreshDetails();
        }
        StopText.Text = "Stop";
        Transport.IsEnabled = true;
        var status = update.Status;
        // A metadata request or even an early PLAYING response doesn't establish that
        // the TV has read a frame. Only claim playback after a positive receiver clock.
        bool waiting = update.WaitingForRequest || update.BytesSent == 0;
        bool confirmed = !waiting && !update.IsStarting && !update.IsStalled &&
            (status.State == PlaybackState.Paused ||
             status.State == PlaybackState.Playing && status.Position > TimeSpan.Zero);
        Transfer.Text = update switch
        {
            { WaitingForRequest: true } => "No video request yet",
            { BytesSent: 0 } => "No video data sent yet",
            { IsStalled: true, Status.Position: TimeSpan stopped } => $"Position unchanged at {FormatTime(stopped)}",
            { PreparedThrough: TimeSpan ready } when IsProgressive => $"Prepared through {FormatTime(ready)}",
            { BytesSent: long bytes } => FormatSize(bytes) + " read on this PC",
            _ => "Direct link"
        };
        if (mode == PlaybackMode.Adaptive4K && update.VideoKbps is int rate && rate > 0)
        {
            TargetRate.Text = rate >= 1000 ? $"HEVC target  ·  {rate / 1000d:0.##} Mbps" : $"HEVC target  ·  {rate} kbps";
            TargetRate.Visibility = Visibility.Visible;
        }
        else TargetRate.Visibility = Visibility.Collapsed;
        if (waiting)
            SetPlaybackState("Waiting for TV…", loading: true);
        else if (update.IsStalled)
            SetPlaybackState("Playback stalled", warning: true);
        else if (confirmed)
        {
            SetPaused(status.State == PlaybackState.Paused);
            SetPlaybackState(paused ? "Paused" : "Playing on TV");
        }
        else if (status.State == PlaybackState.Unknown)
            ShowPlaybackWarning(PlaybackController.NoStatus);
        else if (status.State == PlaybackState.Playing && status.Position == null)
            SetPlaybackState("Playback unconfirmed", warning: true);
        else
            SetPlaybackState(hasProgress ? "Buffering…" : "Loading video…", loading: true);

        bool canSeek = !IsProgressive && (confirmed || hasProgress);
        SkipBack.IsEnabled = SkipForward.IsEnabled = canSeek;
        // A growing stream may report only the duration of its prepared prefix.
        length = IsProgressive
            ? info?.Duration ?? status.Duration ?? length
            : status.Duration ?? length ?? info?.Duration;
        if (dragging || commandPending) return;
        if (length is { TotalSeconds: > 0 } duration)
        {
            Total.Text = FormatTime(duration);
            Timeline.Visibility = Visibility.Visible;
            Timeline.Maximum = duration.TotalSeconds;
            Timeline.IsEnabled = canSeek;
        }
        if (confirmed && status.Position is TimeSpan position && position >= TimeSpan.Zero)
        {
            // Renderers can briefly report zero before they apply a resume request.
            if (position == TimeSpan.Zero && lastPosition > TimeSpan.Zero) return;
            hasProgress |= position > TimeSpan.Zero;
            lastPosition = position;
            Timeline.Value = position.TotalSeconds;
            Elapsed.Text = FormatTime(position);
        }
    }

    private void SetPaused(bool value)
    {
        if (paused == value) return;
        paused = value;
        PauseIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, value ? "PlayOutline" : "PauseOutline");
    }

    private void StopClicked(object sender, RoutedEventArgs e)
    {
        Stop.IsEnabled = Transport.IsEnabled = Timeline.IsEnabled = false;
        SetPlaybackState("Stopping…");
        LiveReadout.Visibility = Visibility.Collapsed;
        playbackToken?.Cancel();
    }

    private async Task ControlAsync(Func<IPlaybackSession, CancellationToken, Task> action, Action onSuccess)
    {
        if (IsCapture || controller == null || commandPending || playbackToken is not { IsCancellationRequested: false } request) return;
        commandPending = true;
        try
        {
            await controller.ControlAsync(action, request.Token);
            if (request == playbackToken && !request.IsCancellationRequested) onSuccess();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { Warn(ex.Message); }
        finally { if (playbackToken == request) commandPending = false; }
    }

    private async void PauseClicked(object sender, RoutedEventArgs e)
    {
        bool resume = paused;
        await ControlAsync((session, ct) => resume ? session.ResumeAsync(ct) : session.PauseAsync(ct), () => SetPaused(!resume));
    }

    private async Task SeekAsync(double seconds)
    {
        if (IsProgressive) return;
        var position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, length?.TotalSeconds ?? TimeSpan.FromDays(7).TotalSeconds));
        await ControlAsync((session, ct) => session.SeekAsync(position, ct), () =>
        {
            hasProgress = true;
            lastPosition = position;
            Timeline.Value = position.TotalSeconds;
            Elapsed.Text = FormatTime(position);
        });
    }

    private async void Back(object sender, RoutedEventArgs e) => await SeekAsync(lastPosition.TotalSeconds - 10);
    private async void Forward(object sender, RoutedEventArgs e) => await SeekAsync(lastPosition.TotalSeconds + 10);
    private void SeekStart(object sender, MouseButtonEventArgs e) => dragging = true;
    private async void SeekEnd(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        await SeekAsync(Timeline.Value);
    }

    private void SeekPreview(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (dragging) Elapsed.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));
    }

    private async void SeekKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End)
        {
            e.Handled = true;
            await SeekAsync(e.Key switch
            {
                Key.Home => 0,
                Key.End => Timeline.Maximum,
                Key.Left => Timeline.Value - 10,
                _ => Timeline.Value + 10
            });
        }
    }
}
