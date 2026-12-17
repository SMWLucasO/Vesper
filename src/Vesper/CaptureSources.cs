using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Vesper.Player;

namespace Vesper;

// Captions distinguish windows in this picker only. The selected target never
// contains a document title, and selection does not read pixels or open audio.
internal sealed record CaptureChoice(CaptureTarget Target, string Name, string Detail)
{
    public string AccessibleName => $"{Name}, {Detail}";
    public override string ToString() => Target.Label;

    internal static CaptureChoice Display(nint handle, string device, int fallbackNumber, bool primary,
        int left, int top, int right, int bottom, int mainWidth)
    {
        const string prefix = @"\\.\DISPLAY";
        int number = device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(device.AsSpan(prefix.Length), out int id) ? id : fallbackNumber;
        string label = $"Display {number}";
        // Windows places the origin at the top left of the primary display.
        // The layout helps distinguish two panels with the same resolution.
        string location = primary ? "Main display" :
            right <= 0 ? "Left of main display" :
            left >= mainWidth ? "Right of main display" :
            bottom <= 0 ? "Above main display" : "Below main display";
        return new(new(CaptureKind.Monitor, handle, 0, label, false), label, $"{right - left} × {bottom - top}   ·   {location}");
    }

    internal static CaptureChoice Window(nint handle, uint pid, string app, string caption)
    {
        string title = caption.Replace('\n', ' ').Replace('\r', ' ').Trim();
        string label = string.IsNullOrEmpty(app) ? "App window" : $"{app} window";
        return new(new(CaptureKind.Window, handle, pid, label, false),
            title.Length > 0 ? title : "Untitled window", app.Length > 0 ? app : $"App window · {pid}");
    }
}

internal static class CaptureSources
{
    public static IReadOnlyList<CaptureChoice> List(CaptureKind kind) =>
        kind == CaptureKind.Window ? Windows() : Displays();

    private static IReadOnlyList<CaptureChoice> Displays()
    {
        var choices = new List<CaptureChoice>();
        const int screenWidth = 0;
        int mainWidth = GetSystemMetrics(screenWidth);
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info)) return true;
            var bounds = info.Bounds;
            if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return true;
            bool primary = (info.Flags & 1) != 0;
            var choice = CaptureChoice.Display(monitor, info.Device, choices.Count + 1, primary,
                bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, mainWidth);
            if (primary) choices.Insert(0, choice);
            else choices.Add(choice);
            return true;
        }, 0);
        return choices;
    }

    private static IReadOnlyList<CaptureChoice> Windows()
    {
        var choices = new List<CaptureChoice>();
        var applications = new Dictionary<uint, string>();
        var text = new StringBuilder(512);
        var shell = GetShellWindow();
        EnumWindows((window, _) =>
        {
            const int extendedStyle = -20, cloaked = 14;
            if (window == shell || !IsWindowVisible(window) || IsIconic(window) ||
                GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0 || pid == Environment.ProcessId ||
                !GetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top ||
                DwmGetWindowAttribute(window, cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0)
                return true;
            if (GetClassNameW(window, text, text.Capacity) == 0) return true;
            if (!IsAppWindow(GetWindowLongW(window, extendedStyle), text.ToString())) return true;
            if (!applications.TryGetValue(pid, out string? app))
                applications[pid] = app = ProcessName(pid);
            int count = GetWindowTextW(window, text, text.Capacity);
            choices.Add(CaptureChoice.Window(window, pid, app, count > 0 ? text.ToString() : ""));
            return true;
        }, 0);
        return choices;
    }

    // A fullscreen game or video can be borderless and have an empty caption.
    // Do not require a title bar, a particular position or the foreground.
    internal static bool IsAppWindow(int style, string className)
    {
        const int toolWindow = 0x80, appWindow = 0x40000, noActivate = 0x08000000;
        return ((style & (toolWindow | noActivate)) == 0 || (style & appWindow) != 0)
            && className is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "#32768");
    }

    private static string ProcessName(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);
    private delegate bool WindowCallback(nint window, nint data);

    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32", ExactSpelling = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetWindowTextW(nint window, StringBuilder title, int capacity);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
