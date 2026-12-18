using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vesper.Player;

[SupportedOSPlatform("windows10.0.22000")]
internal sealed class AppAudioPolicy : IAppAudioPolicy
{
    private readonly IPolicy factory;

    internal AppAudioPolicy()
    {
        const string name = "Windows.Media.Internal.AudioPolicyConfig";
        var id = typeof(IPolicy).GUID;
        var text = ToNative(name);
        try { Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, id, out factory)); }
        finally { WindowsDeleteString(text); }
    }

    internal static string Endpoint(string id) =>
        @"\\?\SWD#MMDEVAPI#" + id + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    public PlaybackSession[] Sessions(string endpoint) => PlaybackSessions.Read(endpoint);

    public string? Get(uint pid, int role)
    {
        int hr = factory.Get(pid, 0, role, out var value);
        try
        {
            Marshal.ThrowExceptionForHR(hr);
            if (value == 0) return null;
            var ptr = WindowsGetStringRawBuffer(value, out uint length);
            return length == 0 ? null : Marshal.PtrToStringUni(ptr, checked((int)length));
        }
        finally { WindowsDeleteString(value); }
    }

    public void Set(uint pid, int role, string? endpoint)
    {
        var value = endpoint == null ? 0 : ToNative(endpoint);
        try { Marshal.ThrowExceptionForHR(factory.Set(pid, 0, role, value)); }
        finally { WindowsDeleteString(value); }
    }

    public void Dispose() => Marshal.ReleaseComObject(factory);

    public string? PathFor(uint pid)
    {
        if (pid == 0 || pid > int.MaxValue) return null;
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) return null;
        int length = 1024;
        var path = new StringBuilder(length);
        return QueryFullProcessImageNameW(process, 0, path, ref length) ? path.ToString() : null;
    }

    [DllImport("kernel32.dll")]
    private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        uint flags, StringBuilder name, ref int length);

    private static nint ToNative(string text)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(text, (uint)text.Length, out nint value));
        return value;
    }

    // Windows 11 AudioPolicyConfig. The first three slots after IUnknown
    // are IInspectable, followed by 19 unrelated policy methods.
    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicy
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void Reserved01(); void Reserved02(); void Reserved03(); void Reserved04(); void Reserved05();
        void Reserved06(); void Reserved07(); void Reserved08(); void Reserved09(); void Reserved10();
        void Reserved11(); void Reserved12(); void Reserved13(); void Reserved14(); void Reserved15();
        void Reserved16(); void Reserved17(); void Reserved18(); void Reserved19();
        [PreserveSig] int Set(uint pid, int flow, int role, nint id);
        [PreserveSig] int Get(uint pid, int flow, int role, out nint id);
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out IPolicy factory);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, uint length, out nint value);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern nint WindowsGetStringRawBuffer(nint value, out uint length);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint value);
}
