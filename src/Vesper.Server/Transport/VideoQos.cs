using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Win32.SafeHandles;

namespace Vesper.Server;

/// <summary>One best-effort Windows qWAVE video flow for an authorized HTTP/1 media socket.</summary>
internal sealed class VideoQos
{
    private int _result = -1;

    // Starting the service can take time. Neither startup nor Stop should wait for it.
    private VideoQos(Socket socket, CancellationToken closed) =>
        Completion = Task.Run(() => RegisterAsync(socket, closed));

    internal Task Completion { get; }
    internal int? Result
    {
        get
        {
            int value = Volatile.Read(ref _result);
            return value < 0 ? null : value;
        }
    }

    internal static VideoQos? TryAttach(HttpContext context, Socket? socket)
    {
        if (!OperatingSystem.IsWindows() || socket is null ||
            context.Features.Get<IConnectionLifetimeFeature>()?.ConnectionClosed is not { CanBeCanceled: true } closed ||
            context.Features.Get<IConnectionItemsFeature>()?.Items is not { } items)
            return null;

        // HTTP/1 requests are sequential. A seek or another HLS segment can reuse this socket.
        if (items.TryGetValue(typeof(VideoQos), out var existing)) return (VideoQos?)existing;
        var qos = new VideoQos(socket, closed);
        items[typeof(VideoQos)] = qos;
        return qos;
    }

    private async Task RegisterAsync(Socket socket, CancellationToken closed)
    {
        if (closed.IsCancellationRequested) return;
        try
        {
            var version = new QosVersion { Major = 1, Minor = 0 };
            const int audioVideo = 3; // QOSTrafficTypeAudioVideo, qos2.h
            const uint nonAdaptive = 2; // No LLTD peer discovery or bandwidth estimation.
            uint flow = 0;
            bool created = QOSCreateHandle(ref version, out var handle);
            using (handle)
            {
                if (closed.IsCancellationRequested) return;
                if (!created || !QOSAddSocketToFlow(handle, socket.SafeHandle, 0, audioVideo, nonAdaptive, ref flow))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error > 0) Volatile.Write(ref _result, error);
                    return;
                }

                // Acceptance is a hint. Windows policy and the access point decide how to mark traffic.
                Volatile.Write(ref _result, 0);
                // Kestrel may still be draining queued bytes after the last HTTP response completes.
                await Task.Delay(Timeout.Infinite, closed).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or PlatformNotSupportedException or ObjectDisposedException or SocketException)
        {
            // Optional Windows component missing or the socket closed during setup.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QosVersion
    {
        internal ushort Major, Minor;
    }

    // One handle per connection. QOSCloseHandle removes every flow on this handle, even after
    // Kestrel closes its socket. Never retain or reuse a raw SOCKET value for cleanup.
    private sealed class QosHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => QOSCloseHandle(handle);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("qwave.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QOSCreateHandle(ref QosVersion version, out QosHandle handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("qwave.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QOSAddSocketToFlow(QosHandle handle, SafeSocketHandle socket,
        nint destination, int trafficType, uint flags, ref uint flow);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("qwave.dll", ExactSpelling = true)]
    private static extern bool QOSCloseHandle(nint handle);
}
