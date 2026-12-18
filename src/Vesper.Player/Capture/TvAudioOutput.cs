using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Vesper.Player;

/// <summary>Find only the stereo playback end of VB-CABLE. Never use the
/// recording end, an arbitrary device, or the user's default endpoint.</summary>
public static class TvAudioOutput
{
    internal static string RouteFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vesper", "AudioRoutes");

    internal static bool IsRoutingFailure(Exception ex) =>
        ex is COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException
            or IOException or System.ComponentModel.Win32Exception or InvalidCastException or NotSupportedException
            or System.Security.SecurityException;

    public static async Task RecoverAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(RouteFolder) && Directory.EnumerateFiles(RouteFolder, "*.route").Any())
                {
                    using var router = DisplayAudioRouter.TryOpen();
                    router?.Recover();
                }
            }
            catch (Exception ex) when (IsRoutingFailure(ex)) { }
            try { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    public static string? Find()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        return FindCable();
    }

    [SupportedOSPlatform("windows10.0.22000")]
    private static string? FindCable()
    {
        const uint queryFunctionInstanceId = 0x0800 + 17;
        var count = waveOutGetNumDevs();
        for (uint index = 0; index < count; index++)
        {
            if (waveOutGetDevCapsW(index, out var caps, (uint)Marshal.SizeOf<WaveCaps>()) != 0 ||
                !IsCable(caps.Name)) continue;

            var id = new StringBuilder(512);
            if (waveOutMessage(index, queryFunctionInstanceId, id, (nuint)(id.Capacity * sizeof(char))) == 0 &&
                id.ToString().StartsWith("{0.0.0.", StringComparison.Ordinal))
                return AppAudioPolicy.Endpoint(id.ToString());
        }
        return null;
    }

    // winmm truncates device names to 31 characters.
    internal static bool IsCable(string name) =>
        name.StartsWith("CABLE Input (VB-Audio Virtual C", StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveCaps
    {
        public ushort Manufacturer, Product;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats;
        public ushort Channels, Reserved;
        public uint Support;
    }

    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutGetDevCapsW(nuint device, out WaveCaps caps, uint size);
    [DllImport("winmm.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint waveOutMessage(nuint device, uint msg, [Out] StringBuilder output, nuint bytes);
}
