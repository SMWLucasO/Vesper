using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vesper.Player;

internal static partial class CaptureAudio
{
    [SupportedOSPlatform("windows")]
    private static IAudioClient Activate(uint processId, CancellationToken ct)
    {
        var completion = new Completion(new Activation(processId));
        var args = new PropVariant
        {
            Type = 65, // VT_BLOB
            Size = (uint)completion.Blob.Length,
            Data = Marshal.UnsafeAddrOfPinnedArrayElement(completion.Blob, 0)
        };
        Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",
            typeof(IAudioClient).GUID, args, completion, out var operation));
        try
        {
            if (!completion.Ready.Task.Wait(TimeSpan.FromSeconds(8), ct))
                throw new TimeoutException("Windows took too long to start playback audio. Try sharing with sound off.");
            operation.GetActivateResult(out int result, out object audio);
            Marshal.ThrowExceptionForHR(result);
            return (IAudioClient)audio;
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            GC.KeepAlive(completion);
        }
    }

    // AUDIOCLIENT_ACTIVATION_PARAMS. Only monitor capture (PID zero) uses
    // EXCLUDE_TARGET_PROCESS_TREE. A selected window always uses INCLUDE.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Activation(uint processId)
    {
        public readonly uint Type = 1; // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
        public readonly uint Target = processId == 0 ? (uint)Environment.ProcessId : processId;
        public readonly uint Mode = processId == 0 ? 1u : 0u;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        private ushort _reserved1, _reserved2, _reserved3;
        public uint Size;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal readonly struct WaveFormat
    {
        public readonly ushort FormatTag = 1, Channels = 2;
        public readonly uint SampleRate = FramesPerSecond, BytesPerSecond = FramesPerSecond * FrameBytes;
        public readonly ushort BlockAlign = FrameBytes, BitsPerSample = 16, ExtraSize = 0;
        public WaveFormat() { }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
    [DllImport("mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string path, in Guid iid, in PropVariant args,
        ICompletion handler, out IActivationOperation operation);

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompletion
    {
        [PreserveSig] int ActivateCompleted(nint operation);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Completion : ICompletion
    {
        // The native callback may arrive after cancellation. Its COM reference
        // keeps the pinned activation data and notification alive until then.
        public readonly byte[] Blob = GC.AllocateArray<byte>(Marshal.SizeOf<Activation>(), pinned: true);
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Completion(Activation activation) => MemoryMarshal.Write(Blob, activation);
        public int ActivateCompleted(nint operation)
        {
            Ready.TrySetResult();
            return 0;
        }
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object audio);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int mode, uint flags, long duration, long period, in WaveFormat format, nint session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int mode, nint format, out nint closest);
        void GetMixFormat(out nint format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(in Guid iid, out IAudioCaptureClient capture);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong timestamp);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }
}
