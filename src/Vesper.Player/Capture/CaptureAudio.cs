using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vesper.Player;

/// <summary>Windows playback audio for FFmpeg's s16le, 48 kHz, stereo input.</summary>
internal static partial class CaptureAudio
{
    private const int FramesPerSecond = 48_000;
    private const int FrameBytes = 4;

    public static Task PumpAsync(uint processId, Stream destination, CancellationToken ct, CaptureVolume? volume = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return PumpAsync(processId, destination.WriteAsync, ct, volume);
    }

    internal delegate ValueTask WritePcm(ReadOnlyMemory<byte> packet, CancellationToken ct);

    private static Task PumpAsync(uint processId, WritePcm destination, CancellationToken ct, CaptureVolume? volume)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);

        // WASAPI requires acquisition, packet access and release on the same thread.
        return Task.Factory.StartNew(() => Pump(processId, destination, ct, volume), ct,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    private static void Pump(uint processId, WritePcm destination, CancellationToken ct, CaptureVolume? volume)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new PlatformNotSupportedException("Sharing sound requires Windows 11. Turn off sound to share just the picture.");

        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0)); // MTA
        try
        {
            using var ready = new AutoResetEvent(false);
            var client = Activate(processId, ct);
            try { Capture(client, ready, destination, ct, volume); }
            finally { Marshal.ReleaseComObject(client); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"Windows couldn't capture playback audio (0x{ex.HResult:X8}). Try sharing with sound off.", ex);
        }
        finally { CoUninitialize(); }
    }

    [SupportedOSPlatform("windows")]
    private static void Capture(IAudioClient client, AutoResetEvent ready, WritePcm destination, CancellationToken ct,
        CaptureVolume? volume)
    {
        const uint loopback = 0x20000, eventCallback = 0x40000, autoConvertPcm = 0x80000000;
        client.Initialize(0, loopback | eventCallback | autoConvertPcm, 0, 0, new WaveFormat(), 0);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        client.GetBufferSize(out uint frames);
        var pcm = new PcmOutput(destination, frames, ct, volume);
        client.GetService(typeof(IAudioCaptureClient).GUID, out var capture);
        try
        {
            ct.ThrowIfCancellationRequested();
            client.Start();
            try { Drain(capture, ready, pcm, ct); }
            finally { client.Stop(); }
        }
        finally { Marshal.ReleaseComObject(capture); }
    }

    private static void Drain(IAudioCaptureClient capture, AutoResetEvent ready, PcmOutput pcm, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        WaitHandle[] handles = [ct.WaitHandle, ready];
        while (true)
        {
            WaitHandle.WaitAny(handles, 10);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                capture.GetNextPacketSize(out uint pending);
                if (pending == 0) break;
                capture.GetBuffer(out var data, out uint frames, out uint flags, out _, out _);
                if (frames == 0) break;
                const uint silent = 2;
                try { pcm.CopyPacket(data, frames, (flags & silent) != 0); }
                finally { capture.ReleaseBuffer(frames); }
                // Never hold the native buffer during a potentially blocking pipe write.
                pcm.WritePacket(frames);
            }
            pcm.FillSilence(clock.Elapsed);
        }
    }

    internal sealed class PcmOutput(WritePcm destination, uint capacity, CancellationToken ct, CaptureVolume? volume = null)
    {
        internal PcmOutput(Stream destination, uint capacity, CancellationToken ct, CaptureVolume? volume = null)
            : this(destination.WriteAsync, capacity, ct, volume) { }

        private const int TenMs = FramesPerSecond / 100;
        private readonly Limiter _limiter = new();
        private readonly byte[] _buffer = capacity is > 0 and <= FramesPerSecond
            ? new byte[Math.Max(capacity, TenMs) * FrameBytes]
            : throw new InvalidOperationException("Windows returned an invalid audio buffer size.");
        private long _frames;

        public void CopyPacket(nint data, uint frames, bool silent)
        {
            if (frames > capacity || (!silent && data == 0))
                throw new InvalidOperationException("Windows returned an invalid audio packet.");
            int bytes = (int)frames * FrameBytes;
            if (silent)
                _buffer.AsSpan(0, bytes).Clear();
            else
                Marshal.Copy(data, _buffer, 0, bytes);
        }

        public void WritePacket(uint frames)
        {
            ct.ThrowIfCancellationRequested();
            var packet = _buffer.AsMemory(0, (int)frames * FrameBytes);
            _limiter.Apply(MemoryMarshal.Cast<byte, short>(packet.Span), volume?.BoostDb ?? 0);
            var write = destination(packet, ct);
            if (write.IsCompletedSuccessfully)
                write.GetAwaiter().GetResult();
            else
                write.AsTask().WaitAsync(ct).GetAwaiter().GetResult();
            _frames += frames;
        }

        public void FillSilence(TimeSpan elapsed)
        {
            // Idle apps can produce no WASAPI events. Keep FFmpeg moving, allowing
            // two packet periods for jitter and dropping long sleep/resume gaps.
            long due = elapsed.Ticks / (10 * TimeSpan.TicksPerMillisecond) * TenMs - 2 * TenMs;
            if (due - _frames < TenMs) return;
            _frames = Math.Max(_frames, due - 10 * TenMs);
            _buffer.AsSpan(0, TenMs * FrameBytes).Clear();
            while (due - _frames >= TenMs)
                WritePacket(TenMs);
        }
    }
}
