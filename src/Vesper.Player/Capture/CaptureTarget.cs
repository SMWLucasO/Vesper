using System.Runtime.InteropServices;

namespace Vesper.Player;

public enum CaptureKind { Monitor, Window, ExtendedDesktop }
public enum CaptureAudioScope { Computer, Application, ExtendedDisplay }

/// <summary>Live gain for playback sound in this selection. Zero leaves PCM unchanged.</summary>
public sealed class CaptureVolume
{
    public const int MaxBoostDb = 24;
    private int _boostDb;

    public int BoostDb
    {
        get => Volatile.Read(ref _boostDb);
        set => Volatile.Write(ref _boostDb, Math.Clamp(value, 0, MaxBoostDb));
    }
}

/// <summary>One explicit Windows selection. The label is for local display only.</summary>
public sealed record CaptureTarget(CaptureKind Kind, nint Handle, uint ProcessId, string Label, bool IncludeAudio)
{
    // Record copies made when toggling IncludeAudio retain the same live control.
    public CaptureVolume Volume { get; } = new();
    public LiveAudio? LiveAudio { get; init; }
    // DesktopExtension resolves the virtual screen to a monitor handle for video.
    // Its audio must retain the narrower scope after that conversion.
    public CaptureAudioScope AudioScope => Kind == CaptureKind.ExtendedDesktop || VirtualDevice != null
        ? CaptureAudioScope.ExtendedDisplay
        : Kind == CaptureKind.Window ? CaptureAudioScope.Application : CaptureAudioScope.Computer;

    internal bool UsesAudioPipe => IncludeAudio || LiveAudio != null;

    internal string? VirtualDevice { get; private init; }
    internal string? VirtualOutputId { get; private init; }

    // The device is resolved only on Start sharing. A pending selection must
    // never reach FFmpeg, where a zero handle could select a physical monitor.
    // A selected active output is read-only. Only a temporary screen can be attached at startup.
    public static CaptureTarget Extend(string device, bool audio, string? outputId = null) =>
        new(CaptureKind.ExtendedDesktop, 0, 0, "Extended desktop", audio)
        {
            VirtualDevice = device,
            VirtualOutputId = outputId
        };

    internal void Validate(bool allowPending = false)
    {
        if (Kind == CaptureKind.ExtendedDesktop)
        {
            if (allowPending && !string.IsNullOrWhiteSpace(VirtualDevice) && Handle == 0 && ProcessId == 0) return;
            throw new ArgumentException("The virtual display is not connected.");
        }
        if (Handle == 0 || !Enum.IsDefined(Kind) || (Kind == CaptureKind.Window) != (ProcessId != 0))
            throw new ArgumentException("Select a screen or window to share.");
    }

    // A window title can change or match several applications. Check the original
    // owner before starting capture, including any software encoder retry.
    internal void EnsureAvailable(bool starting)
    {
        Validate();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            throw new PlatformNotSupportedException("Screen sharing requires a recent version of Windows 10 or Windows 11.");
        if (Kind == CaptureKind.Window)
        {
            if (GetWindowThreadProcessId(Handle, out uint pid) == 0 || pid != ProcessId || !IsWindowVisible(Handle))
                throw new IOException("The selected window is no longer available. Choose a window again.");
            if (starting && IsIconic(Handle))
                throw new IOException("Restore the selected window before sharing it.");
        }
        else
        {
            var monitor = DisplayMonitor.FromHandle(Handle);
            if (monitor == null)
                throw new IOException("That display is no longer connected. Choose a screen again.");
            if (VirtualDevice != null && (monitor.Primary || monitor.Device != VirtualDevice))
                throw new IOException("The virtual display changed. Choose Extend again.");
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
}
