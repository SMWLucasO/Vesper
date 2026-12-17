using System.Diagnostics;

namespace Vesper.Player;

/// <summary>Runs a media tool and owns all process pipes, cancellation and exit handling.</summary>
internal static class MediaProcess
{
    // Never search a video's folder or the shell's working directory for executables.
    internal static string? Locate(string tool)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Prepend(AppContext.BaseDirectory))
        {
            var root = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(root)) continue;
            var path = Path.Combine(root, tool + ".exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    internal static Task RunLinesAsync(string tool, IEnumerable<string> args, Action<string> stdout, CancellationToken ct) =>
        RunAsync(tool, args, async output =>
        {
            while (await output.ReadLineAsync(ct).ConfigureAwait(false) is { } line) stdout(line);
        }, ct);

    internal static async Task RunAsync(string tool, IEnumerable<string> args, Func<StreamReader, Task> read,
        CancellationToken ct, CaptureTarget? capture = null, Action<string>? captureProgress = null)
    {
        ct.ThrowIfCancellationRequested();
        // A newer build may be bundled specifically for Windows Graphics Capture.
        // Keep file playback and conversions on the user's existing FFmpeg build.
        string captureExe = Path.Combine(AppContext.BaseDirectory, "ffmpeg-screen.exe");
        var exe = capture != null && File.Exists(captureExe) ? captureExe :
            Locate(tool) ?? throw new FileNotFoundException($"Install {tool} or place {tool}.exe next to Vesper.exe to use this option.");
        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = capture?.IncludeAudio == true,
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);

        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {tool}.");
        void StopProcess()
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancellation = ct.Register(StopProcess);
        // Drain both streams concurrently so a long-running conversion never blocks on a full pipe.
        var errors = LastErrorAsync(child.StandardError, captureProgress);
        using var audioStop = start.RedirectStandardInput ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        Task? audio = null;
        Task? output = null;
        string lastError;
        try
        {
            using var job = capture == null ? null : CaptureJob.Attach(child);
            output = read(child.StandardOutput);
            if (audioStop != null)
            {
                audio = CaptureAudio.PumpAsync(capture!.ProcessId, child.StandardInput.BaseStream, audioStop.Token, capture.Volume);
                if (await Task.WhenAny(audio, output).ConfigureAwait(false) == audio && !child.HasExited)
                {
                    await audio.ConfigureAwait(false);
                    throw new IOException("Sound capture ended unexpectedly. Try sharing with sound off.");
                }
            }
            await output.ConfigureAwait(false);
            await child.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // Read cancellation can win the race with the process callback. Reap
            // the child before the caller tries to remove its open scratch files.
            if (!child.HasExited)
            {
                StopProcess();
                await child.WaitForExitAsync().ConfigureAwait(false);
            }
            // Either pipe can fail first. Reap both after killing the child so
            // a pending write to stdin cannot keep a stopped capture alive.
            if (audioStop != null) await audioStop.CancelAsync().ConfigureAwait(false);
            if (audio != null) await audio.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (output != null) await output.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lastError = await errors.ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        if (child.ExitCode != 0)
        {
            if (tool == "yt-dlp")
                throw new IOException("Couldn’t extract a public video from this page. Try a direct video link or a local file.");
            throw new IOException($"{tool} couldn’t read or convert this video. {lastError}");
        }
    }

    private static async Task<string> LastErrorAsync(StreamReader stream, Action<string>? progress)
    {
        string last = "";
        while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            // Screen capture reserves binary stdout for MPEG-TS. FFmpeg progress
            // records on stderr are key=value lines, distinct from diagnostics.
            if (progress != null && line.IndexOf('=') is > 0 and var split &&
                line.AsSpan(0, split).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789_") < 0)
            {
                progress(line);
                continue;
            }
            if (!string.IsNullOrWhiteSpace(line)) last = line[..Math.Min(160, line.Length)];
        }
        return last;
    }
}
