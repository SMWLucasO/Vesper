using System.Runtime.InteropServices;
using System.Text;

namespace Vesper.Player;

/// <summary>A top-level app window. Audio routing never reads captions or pixels.</summary>
public readonly record struct ApplicationWindow(nint Handle, uint ProcessId, nint Monitor, bool Minimized)
{
    public static IReadOnlyList<ApplicationWindow> Enumerate()
    {
        var windows = new List<ApplicationWindow>();
        var text = new StringBuilder(256);
        var shell = GetShellWindow();
        bool complete = EnumWindows((window, _) =>
        {
            const int extendedStyle = -20, cloaked = 14;
            if (window == shell || !IsWindowVisible(window) ||
                GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0 || pid == Environment.ProcessId ||
                !GetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top ||
                DwmGetWindowAttribute(window, cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0)
                return true;
            if (GetClassNameW(window, text, text.Capacity) == 0) return true;
            if (!IsAppWindow(GetWindowLongW(window, extendedStyle), text.ToString())) return true;
            // Do not assign an off-screen window to the nearest display.
            windows.Add(new(window, pid, MonitorFromWindow(window, 0), IsIconic(window)));
            return true;
        }, 0);
        if (!complete) throw new IOException("Windows couldn't list application windows.");
        return windows;
    }

    // A fullscreen game or video can be borderless and have an empty caption.
    // Do not require a title bar, a particular position or the foreground.
    internal static bool IsAppWindow(int style, string className)
    {
        const int toolWindow = 0x80, appWindow = 0x40000, noActivate = 0x08000000;
        return ((style & (toolWindow | noActivate)) == 0 || (style & appWindow) != 0)
            && className is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "#32768");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool WindowCallback(nint window, nint data);

    [DllImport("user32")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32", ExactSpelling = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
