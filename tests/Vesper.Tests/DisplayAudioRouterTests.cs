using Vesper.Player;

namespace Vesper.Tests;

public sealed class DisplayAudioRouterTests : IDisposable
{
    private const string Cable = "tv-output";
    private const string Player = @"C:\Video\player.exe";
    private readonly string folder = Directory.CreateTempSubdirectory("Vesper-Routes-").FullName;
    private readonly Policy policy = new();

    private DisplayAudioRouter Open() => new(policy, Cable, folder);
    private static DisplayAudioSelection OnScreen(params uint[] ids) => new(ids, false);

    [Theory]
    [InlineData("CABLE Input (VB-Audio Virtual C", true)]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)", true)]
    [InlineData("CABLE In 16ch (VB-Audio Virtual Cable)", false)]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", false)]
    [InlineData("CABLE Input (Other Device)", false)]
    public void OnlyTheStereoPlaybackDeviceQualifies(string name, bool expected) =>
        Assert.Equal(expected, TvAudioOutput.IsCable(name));

    [Fact]
    public void FollowsAnOrdinaryPlayerBetweenDisplaysAndRestoresOnMute()
    {
        using (var router = Open())
        {
            var selected = OnScreen(1);
            Assert.Equal(DisplayAudioState.Ready, router.Update(selected).State);
            Assert.Equal(Cable, policy.Get(1, 0));
            Assert.Equal(Cable, policy.Get(1, 1));
            Assert.Null(policy.Get(1, 2));
            policy.Active = [new(1, false)];
            var local = router.Update(selected);
            Assert.Empty(local.Roots);
            Assert.Equal(DisplayAudioState.LocalOutput, local.State);
            policy.Active = [new(1, true)];
            var tv = router.Update(selected);
            Assert.Equal([1u], tv.Roots);
            Assert.Equal(DisplayAudioState.TvOutput, tv.State);
            Assert.Equal(2, policy.Writes);
            Assert.Empty(router.Update(OnScreen()).Roots);
            Assert.Null(policy.Get(1, 0));
            Assert.Null(policy.Get(1, 1));
            router.Update(selected);
        }
        Assert.Null(policy.Get(1, 0));
        Assert.Null(policy.Get(1, 1));
    }

    [Fact]
    public void UnrelatedCableSessionsAndLocalPlaybackAreNeverMixedIn()
    {
        using var router = Open();
        policy.Active = [new(1, true), new(2, false), new(3, true)];
        var result = router.Update(OnScreen(1, 2));
        Assert.Equal([1u], result.Roots);
        Assert.Equal(DisplayAudioState.LocalOutput, result.State);
        Assert.Null(policy.Get(3, 0));
        policy.Active = [new(1, true), new(1, false)];
        Assert.Empty(router.Update(OnScreen(1)).Roots);
        policy.FailRead = true;
        var failed = router.Update(OnScreen(1));
        Assert.Empty(failed.Roots);
        Assert.Equal(DisplayAudioState.Unavailable, failed.State);
        Assert.Null(policy.Get(1, 0));
        Assert.Null(policy.Get(2, 1));
    }

    [Fact]
    public void HelperKeepsItsRouteThroughPausesAndReleasesWithTheWindow()
    {
        using var router = Open();
        var group = OnScreen(1) with
        {
            Processes = new Dictionary<uint, DisplayAudioSelection.App>
            {
                [1] = new(0, "player.exe"),
                [2] = new(1, "renderer.exe")
            }
        };
        policy.Active = [new(2, false)];
        Assert.Empty(router.Update(group).Roots);
        Assert.Equal(Cable, policy.Get(2, 1));
        policy.Active = [new(2, true)];
        Assert.Equal([1u], router.Update(group).Roots);
        policy.Active = [];
        Assert.Empty(router.Update(group).Roots);
        Assert.Equal(Cable, policy.Get(2, 1));
        router.Update(OnScreen());
        Assert.Null(policy.Get(2, 1));
    }

    [Fact]
    public void SameExecutableOnThePcPreventsRedirectionEvenWithDifferentPids()
    {
        using var router = Open();
        policy.Paths[3] = Player.ToUpperInvariant();
        policy.Active = [new(1, false)];
        var both = OnScreen(1) with { Outside = [3] };
        var skipped = router.Update(both);
        Assert.Empty(skipped.Roots);
        Assert.Equal(DisplayAudioState.SharedApp, skipped.State);
        Assert.Equal(0, policy.Writes);
        policy.Paths[3] = @"C:\Another\player.exe";
        router.Update(both);
        Assert.Equal(Cable, policy.Get(1, 1));
        Assert.Null(policy.Get(3, 1));
        policy.Paths[3] = Player;
        router.Update(both);
        Assert.Null(policy.Get(1, 1));
    }

    [Fact]
    public void ASharedBrowserOffersItsSeparateProfileOnlyWhenNeeded()
    {
        using var router = Open();
        policy.Paths[1] = policy.Paths[3] = Path.Combine("apps", "firefox.exe");
        var selection = OnScreen(1) with { Outside = [3] };
        Assert.Equal(DisplayAudioState.SharedFirefox, router.Update(selection).State);
        policy.Paths[1] = Path.Combine("tv", "firefox.exe");
        policy.Active = [new(1, true), new(3, false)];
        Assert.Equal(DisplayAudioState.TvOutput, router.Update(selection).State);
        Assert.Null(policy.Get(3, 0));
    }

    [Fact]
    public void SharedBackgroundRendererPreventsRedirectingItsProcessTree()
    {
        using var router = Open();
        policy.Paths[3] = policy.Paths[2];
        policy.Active = [new(2, false), new(3, false)];
        var group = OnScreen(1) with
        {
            Processes = new Dictionary<uint, DisplayAudioSelection.App> { [2] = new(1, "renderer.exe") }
        };
        Assert.Empty(router.Update(group).Roots);
        Assert.Equal(0, policy.Writes);
    }

    [Fact]
    public void ExistingPreferencesAndChangesDuringPlaybackWin()
    {
        policy.Set(1, 0, "speakers");
        policy.Set(2, 1, Cable);
        using (var router = Open())
        {
            router.Update(OnScreen(1, 2));
            Assert.Null(policy.Get(1, 1));
            Assert.Equal(Cable, policy.Get(2, 0));
            policy.Set(2, 0, "headset");
            router.Update(OnScreen(1, 2));
        }
        Assert.Equal("speakers", policy.Get(1, 0));
        Assert.Equal("headset", policy.Get(2, 0));
        Assert.Equal(Cable, policy.Get(2, 1));
    }

    [Fact]
    public void FailedSecondWriteRollsBackTheFirstAndRetriesAfterSessionStarts()
    {
        using var router = Open();
        policy.RefuseMedia = true;
        router.Update(OnScreen(1));
        Assert.Null(policy.Get(1, 0));
        Assert.Null(policy.Get(1, 1));
        Assert.Empty(Directory.GetFiles(folder));
        policy.RefuseMedia = false;
        router.Update(OnScreen(1));
        Assert.Equal(Cable, policy.Get(1, 0));
        Assert.Equal(Cable, policy.Get(1, 1));
    }

    [Fact]
    public void RecoveryWaitsForTheRightAppAndNeverStealsALiveRoute()
    {
        using var recovery = Open();
        using (var router = Open())
        {
            router.Update(OnScreen(1));
            recovery.Recover([1]);
            Assert.Equal(Cable, policy.Get(1, 1));
            policy.Paths[1] = @"C:\Other\new.exe";
        }
        Assert.Null(policy.Get(1, 1));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        policy.Paths[4] = Player;
        Assert.Equal(Cable, policy.Get(4, 1));
        recovery.Recover([1, 4]);
        Assert.Null(policy.Get(4, 0));
        Assert.Null(policy.Get(4, 1));
    }

    public void Dispose() => Directory.Delete(folder);

    // Mirror Windows' per-executable preferences, including after a PID is recycled.
    private sealed class Policy : IAppAudioPolicy
    {
        private readonly Dictionary<(string Path, int Role), string?> devices = [];
        public Dictionary<uint, string> Paths { get; } = new()
        {
            [1] = Player,
            [2] = @"C:\Video\renderer.exe",
            [3] = @"C:\Radio\app.exe"
        };

        public PlaybackSession[] Active { get; set; } = [];
        public bool RefuseMedia { get; set; }
        public bool FailRead { get; set; }
        public int Writes { get; private set; }

        public PlaybackSession[] Sessions(string endpoint) => FailRead ? throw new IOException() : Active;
        public string? PathFor(uint pid) => Paths.GetValueOrDefault(pid);
        public string? Get(uint pid, int role) => devices.GetValueOrDefault((Paths[pid], role));

        public void Set(uint pid, int role, string? endpoint)
        {
            if (RefuseMedia && role == 1) throw new IOException();
            devices[(Paths[pid], role)] = endpoint;
            Writes++;
        }

        public void Dispose() { }
    }
}
