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

    internal static CaptureChoice Display(DisplayMonitor monitor, int fallbackNumber, int mainWidth)
    {
        string device = monitor.Device;
        const string prefix = @"\\.\DISPLAY";
        int number = device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(device.AsSpan(prefix.Length), out int id) ? id : fallbackNumber;
        string label = $"Display {number}";
        // Windows places the origin at the top left of the primary display.
        // The layout helps distinguish two panels with the same resolution.
        string location = monitor.Primary ? "Main display" :
            monitor.Right <= 0 ? "Left of main display" :
            monitor.Left >= mainWidth ? "Right of main display" :
            monitor.Bottom <= 0 ? "Above main display" : "Below main display";
        return new(new(CaptureKind.Monitor, monitor.Handle, 0, label, false), label,
            $"{monitor.Width} × {monitor.Height}   ·   {location}");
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
        var monitors = DisplayMonitor.Enumerate();
        int mainWidth = monitors.FirstOrDefault(m => m.Primary)?.Width ?? 0;
        var choices = new List<CaptureChoice>(monitors.Count);
        foreach (var monitor in monitors)
        {
            var choice = CaptureChoice.Display(monitor, choices.Count + 1, mainWidth);
            if (monitor.Primary) choices.Insert(0, choice);
            else choices.Add(choice);
        }
        return choices;
    }

    private static IReadOnlyList<CaptureChoice> Windows()
    {
        var choices = new List<CaptureChoice>();
        var applications = new Dictionary<uint, string>();
        var text = new StringBuilder(512);
        IReadOnlyList<ApplicationWindow> windows;
        try { windows = ApplicationWindow.Enumerate(); }
        catch (System.IO.IOException) { return choices; }
        foreach (var window in windows)
        {
            if (window.Minimized) continue;
            uint pid = window.ProcessId;
            if (!applications.TryGetValue(pid, out string? app))
                applications[pid] = app = ProcessName(pid);
            int count = GetWindowTextW(window.Handle, text, text.Capacity);
            choices.Add(CaptureChoice.Window(window.Handle, pid, app, count > 0 ? text.ToString() : ""));
        }
        return choices;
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

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetWindowTextW(nint window, StringBuilder title, int capacity);
}
