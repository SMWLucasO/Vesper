using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vesper.Player;

internal readonly record struct PlaybackSession(uint Pid, bool OnTv);

/// <summary>Inspect active render sessions without opening a microphone, reading
/// samples or relying on an app's requested playback preference.</summary>
[SupportedOSPlatform("windows10.0.22000")]
internal static class PlaybackSessions
{
    internal static PlaybackSession[] Read(string endpoint)
    {
        var result = new HashSet<PlaybackSession>();
        var enumerator = (IDeviceEnumerator)Activator.CreateInstance(EnumeratorType)!;
        try
        {
            enumerator.EnumAudioEndpoints(0, 1, out var devices); // eRender, DEVICE_STATE_ACTIVE
            try
            {
                devices.GetCount(out uint count);
                for (uint index = 0; index < count; index++)
                {
                    devices.Item(index, out var device);
                    try
                    {
                        device.GetId(out string id);
                        ReadDevice(device, StringComparer.OrdinalIgnoreCase.Equals(AppAudioPolicy.Endpoint(id), endpoint), result);
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(devices); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return result.ToArray();
    }

    private static void ReadDevice(IDevice device, bool onTv, HashSet<PlaybackSession> result)
    {
        device.Activate(typeof(ISessionManager).GUID, 23, 0, out var manager);
        try
        {
            manager.GetSessionEnumerator(out var sessions);
            try
            {
                sessions.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    sessions.GetSession(i, out var session);
                    try
                    {
                        session.GetState(out int state);
                        if (state != 1) continue; // AudioSessionStateActive
                        int hr = session.GetProcessId(out uint pid);
                        Marshal.ThrowExceptionForHR(hr);
                        // AUDCLNT_S_NO_SINGLE_PROCESS still identifies the creator.
                        // Never capture the whole session. WASAPI filters the actual
                        // samples by the selected process tree, even for grouped audio.
                        if (pid != 0) result.Add(new(pid, onTv));
                    }
                    finally { Marshal.ReleaseComObject(session); }
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    private static readonly Type EnumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(in Guid id, uint context, nint args, out ISessionManager manager);
        void OpenPropertyStore();
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        void GetSessionEnumerator(out ISessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out ISession session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISession
    {
        void GetState(out int state);
        void GetDisplayName(); void SetDisplayName();
        void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam();
        void RegisterAudioSessionNotification(); void UnregisterAudioSessionNotification();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint pid);
    }
}
