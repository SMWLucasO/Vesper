namespace Vesper.Player;

internal interface IAppAudioPolicy : IDisposable
{
    PlaybackSession[] Sessions(string endpoint);
    string? PathFor(uint pid);
    string? Get(uint pid, int role);
    void Set(uint pid, int role, string? endpoint);
}

/// <summary>Windows remembers playback preferences by executable, even when
/// supplied with a PID. Only borrow default routes for unshared apps.</summary>
internal sealed class DisplayAudioRouter(IAppAudioPolicy policy, string endpoint, string folder) : IDisposable
{
    private readonly Dictionary<string, Route> routes = new(StringComparer.OrdinalIgnoreCase);

    internal static DisplayAudioRouter? TryOpen()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        if (TvAudioOutput.Find() is not { } id) return null;
        return new(new AppAudioPolicy(), id, TvAudioOutput.RouteFolder);
    }

    // Only send trees whose active sessions actually reached the TV device.
    // Some players open a specific endpoint and ignore a default-device change.
    internal (uint[] Roots, DisplayAudioState State) Update(DisplayAudioSelection selection)
    {
        if (selection.Roots.Length == 0)
        {
            Apply(new(StringComparer.OrdinalIgnoreCase));
            return ([], selection.State);
        }

        PlaybackSession[] sessions;
        try { sessions = policy.Sessions(endpoint); }
        catch (Exception ex) when (TvAudioOutput.IsRoutingFailure(ex))
        {
            // A device can disappear during enumeration. Do not retain
            // temporary routes for a screen we can no longer verify.
            Apply(new(StringComparer.OrdinalIgnoreCase));
            return ([], DisplayAudioState.Unavailable);
        }

        var owners = sessions.ToLookup(s => selection.Owner(s.Pid));
        var outside = (selection.Outside ?? []).Concat(owners[0].Select(s => s.Pid)).Distinct();
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in outside)
            if (policy.PathFor(pid) is { } path) shared.Add(path);

        var desired = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var verified = new List<uint>();
        bool blocked = false;
        bool conflict = selection.SharedAppSkipped, firefox = selection.SharedFirefox;
        foreach (uint root in selection.Roots)
        {
            if (root == 0) continue;
            var playback = owners[root];
            // Keep a renderer routed through pauses, even if a different child
            // of the same application takes over playback.
            var existing = routes.Values.Where(r => selection.Owner(r.Pid) == root &&
                policy.PathFor(r.Pid) == r.Path).Select(r => r.Pid);
            var pids = existing.Concat(playback.Select(s => s.Pid)).Append(root).Distinct();
            var group = pids.Select(pid => (Pid: pid, Path: policy.PathFor(pid))).ToArray();
            if (group.Any(app => app.Path != null && shared.Contains(app.Path)))
            {
                conflict = true;
                firefox |= group.Any(app => app.Pid == root &&
                    string.Equals(Path.GetFileName(app.Path), "firefox.exe", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            if (group.Any(app => app.Path == null))
            {
                blocked = true;
                continue;
            }

            foreach (var app in group) desired.TryAdd(app.Path!, app.Pid);
            if (!playback.Any()) continue;
            if (playback.All(s => s.OnTv)) verified.Add(root);
            else blocked = true;
        }

        Apply(desired);
        var selected = verified.ToArray();
        if (blocked) return (selected, DisplayAudioState.LocalOutput);
        if (conflict) return (selected, new DisplayAudioSelection(selected, true, firefox).State);
        return (selected, selected.Length > 0 ? DisplayAudioState.TvOutput : DisplayAudioState.Ready);
    }

    private void Apply(Dictionary<string, uint> desired)
    {
        foreach (var (path, route) in routes.ToArray())
        {
            if (desired.TryGetValue(path, out uint pid) && route.Pid == pid) continue;
            Release(route);
            routes.Remove(path);
        }

        foreach (var (path, pid) in desired)
        {
            if (routes.ContainsKey(path)) continue;
            var route = new Route(path, pid);
            try
            {
                if (TryRoute(route)) routes.Add(path, route);
            }
            catch (Exception ex) when (TvAudioOutput.IsRoutingFailure(ex))
            {
                // A window can appear before Windows has registered its first audio session.
                Release(route);
            }
        }
    }

    private bool TryRoute(Route route)
    {
        var console = policy.Get(route.Pid, 0);
        var media = policy.Get(route.Pid, 1);
        // Keep explicit user output choices. Never change communications, the
        // microphone or the default device for the rest of Windows.
        if (console != null && console != endpoint || media != null && media != endpoint) return false;
        for (int role = 0; role < 2; role++)
        {
            var current = role == 0 ? console : media;
            if (current == endpoint && !RouteClaim.Exists(folder, route.Path, role)) continue;
            route.Claims[role] = RouteClaim.Acquire(folder, route.Path, role);
            if (policy.PathFor(route.Pid) != route.Path) throw new IOException("The player closed.");
            if (current != endpoint) policy.Set(route.Pid, role, endpoint);
            if (policy.Get(route.Pid, role) != endpoint) throw new IOException("Windows declined the TV output.");
        }
        return true;
    }

    private void Release(Route route)
    {
        for (int role = 0; role < 2; role++)
        {
            if (route.Claims[role] is not { } claim) continue;
            using (claim) Restore(route.Path, route.Pid, role, claim);
        }
    }

    private void Restore(string path, uint pid, int role, RouteClaim claim)
    {
        try
        {
            if (policy.PathFor(pid) != path) return;
            if (policy.Get(pid, role) == endpoint)
            {
                policy.Set(pid, role, null);
                if (policy.Get(pid, role) == endpoint) return;
            }
            claim.Complete();
        }
        catch (Exception ex) when (TvAudioOutput.IsRoutingFailure(ex)) { }
    }

    // Windows refuses PID-based calls once an app exits. Restore at its next
    // audio session. The exclusive claim prevents touching a live TV route.
    internal void Recover()
    {
        var windows = ApplicationWindow.Enumerate().Select(w => w.ProcessId);
        var renderers = policy.Sessions(endpoint).Select(s => s.Pid);
        Recover(windows.Concat(renderers));
    }

    internal void Recover(IEnumerable<uint> pids)
    {
        foreach (uint pid in pids.Distinct())
        {
            if (policy.PathFor(pid) is not { } path || routes.ContainsKey(path)) continue;
            for (int role = 0; role < 2; role++)
            {
                if (!RouteClaim.Exists(folder, path, role)) continue;
                try
                {
                    using var claim = RouteClaim.Acquire(folder, path, role, reopen: true);
                    Restore(path, pid, role, claim);
                }
                catch (Exception ex) when (TvAudioOutput.IsRoutingFailure(ex)) { }
            }
        }
    }

    private sealed record Route(string Path, uint Pid)
    {
        internal RouteClaim?[] Claims { get; } = new RouteClaim?[2];
    }

    public void Dispose()
    {
        foreach (var route in routes.Values) Release(route);
        routes.Clear();
        policy.Dispose();
    }
}
