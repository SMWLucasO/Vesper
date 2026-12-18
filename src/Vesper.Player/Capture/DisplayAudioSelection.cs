using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vesper.Player;

/// <summary>Process trees that can be shared without including another display's app windows.</summary>
internal sealed record DisplayAudioSelection(uint[] Roots, bool SharedAppSkipped, bool SharedFirefox = false, uint[]? Outside = null)
{
    internal IReadOnlyDictionary<uint, App>? Processes { get; init; }

    internal uint Owner(uint pid)
    {
        if (Roots.Contains(pid)) return pid;
        if (Processes == null) return 0;
        return Ancestors(pid, Processes).FirstOrDefault(Roots.Contains);
    }

    internal DisplayAudioState State => (Roots.Length, SharedAppSkipped, SharedFirefox) switch
    {
        (0, _, true) => DisplayAudioState.SharedFirefox,
        (0, true, _) => DisplayAudioState.SharedApp,
        (0, _, _) => DisplayAudioState.Waiting,
        (_, _, true) => DisplayAudioState.PartialFirefox,
        (_, true, _) => DisplayAudioState.Partial,
        _ => DisplayAudioState.Active
    };

    internal readonly record struct App(uint Parent, string Image);

    internal static DisplayAudioSelection Read(CaptureTarget target)
    {
        if (target.AudioScope != CaptureAudioScope.ExtendedDisplay || target.Handle == 0)
            throw new InvalidOperationException("The extended display is not connected.");
        target.EnsureAvailable(starting: false);
        var windows = ApplicationWindow.Enumerate();
        if (!windows.Any(w => !w.Minimized && w.Monitor == target.Handle)) return new([], false);
        return Select(target.Handle, windows, ReadProcesses());
    }

    // WASAPI includes descendants. A window on another screen disqualifies its
    // process and every ancestor. Two windows of the same process count once.
    internal static DisplayAudioSelection Select(nint monitor, IReadOnlyList<ApplicationWindow> windows,
        IReadOnlyDictionary<uint, App> processes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(monitor);
        var onScreen = new HashSet<uint>();
        var elsewhere = new HashSet<uint>();
        foreach (var window in windows)
        {
            uint pid = window.ProcessId;
            if (pid == 0 || !processes.TryGetValue(pid, out var app)) continue;
            if (window.Monitor != monitor)
            {
                elsewhere.Add(pid);
                foreach (uint parent in Ancestors(pid, processes)) elsewhere.Add(parent);
            }
            else if (!window.Minimized && !SystemHosts.Contains(app.Image))
                onScreen.Add(pid);
        }

        bool firefox = onScreen.Any(pid => elsewhere.Contains(pid) &&
            processes[pid].Image.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase));
        bool conflict = onScreen.RemoveWhere(elsewhere.Contains) > 0;
        var roots = onScreen.Where(pid => !Ancestors(pid, processes).Any(onScreen.Contains)).ToArray();
        var outside = windows.Where(w => w.Monitor != monitor).Select(w => w.ProcessId).Distinct().ToArray();
        return new(roots, conflict, firefox, outside) { Processes = processes };
    }

    private static IEnumerable<uint> Ancestors(uint pid, IReadOnlyDictionary<uint, App> processes)
    {
        // A parent can exit and its id can be recycled, including in a cycle.
        var seen = new HashSet<uint> { pid };
        while (processes.TryGetValue(pid, out var app) && app.Parent != 0 && seen.Add(app.Parent))
        {
            pid = app.Parent;
            yield return pid;
        }
    }

    // Explorer is also the ancestor of unrelated desktop apps. Never include
    // the shell, system notification hosts or an entire service tree.
    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ShellExperienceHost.exe", "ShellHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "TextInputHost.exe", "ApplicationFrameHost.exe", "RuntimeBroker.exe",
        "sihost.exe", "svchost.exe", "SystemSettings.exe", "Widgets.exe", "WidgetService.exe"
    };

    private static Dictionary<uint, App> ReadProcesses()
    {
        const uint processes = 2;
        const int noMoreFiles = 18;
        using var snapshot = CreateToolhelp32Snapshot(processes, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry))
            throw new IOException("Windows couldn't identify the extended screen's apps.");
        var result = new Dictionary<uint, App>();
        do
        {
            result[entry.Id] = new(entry.Parent, entry.Image);
        } while (Process32NextW(snapshot, ref entry));
        if (Marshal.GetLastPInvokeError() != noMoreFiles)
            throw new IOException("Windows returned an incomplete process list.");
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint DefaultHeap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
}
