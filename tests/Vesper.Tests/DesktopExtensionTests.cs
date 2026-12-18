using Vesper.Player;
using Output = Vesper.Player.DesktopLayout.Output;

namespace Vesper.Tests;

public sealed class DesktopExtensionTests
{
    private const string Device = @"\\.\DISPLAY3";
    private static readonly Output Main = new("main", "pc", "PC", false, 0, 0, 1920, 1080);
    private static readonly Output Second = new("side", "local", "Side", false, 1920, -180, 2560, 1440);
    private static readonly Output Virtual = new(Device, "virtual", "VDD", false, 4480, -180, 1920, 1080);
    private static readonly Output Tv = new("wireless", "tv", "Living room TV", true, 0, 0, 1920, 1080);

    [Fact]
    public void WirelessExtensionRequiresOneKnownMirroredReceiver()
    {
        var clone = new DesktopLayout([Main, Tv], []);
        Assert.False(clone.Wireless!.Extended);
        clone.ValidateWirelessChange("tv");
        Assert.Throws<IOException>(() => clone.ValidateWirelessChange("other"));
        var extended = new DesktopLayout([Main, Second, Tv with { X = -1920 }], []);
        Assert.True(extended.Wireless!.Extended);
        Assert.Throws<IOException>(() => extended.ValidateWirelessChange("tv"));
        var multiple = new DesktopLayout([Main, Tv, Tv with { Id = "other" }], []);
        Assert.True(multiple.MultipleWireless);
        Assert.Null(multiple.Wireless);
        Assert.Throws<IOException>(() => multiple.ValidateWirelessChange("tv"));
        var physicalClone = new DesktopLayout([Main, Second with { X = 0, Y = 0 }, Tv], []);
        Assert.Throws<IOException>(() => physicalClone.ValidateWirelessChange("tv"));
    }

    [Fact]
    public void WirelessExtensionDoesNotApplyAGlobalLayoutWithOtherMonitors()
    {
        var layout = new DesktopLayout([Main, Second, Tv], []);
        Assert.Throws<IOException>(() => layout.ValidateWirelessChange(Tv.Id));
    }

    [Fact]
    public void PendingDesktopCannotBePassedToEncoder()
    {
        var request = CaptureTarget.Extend(Device, false);
        Assert.Same(request, Video.FromCapture(request).Capture);
        Assert.Throws<ArgumentException>(() => MediaTools.CaptureArguments(request, null, true));
        Assert.Throws<ArgumentException>(() => Video.FromCapture(CaptureTarget.Extend("", false)));
    }

    [Fact]
    public async Task AttachesAtTheRightEdgeAndCapturesOnlyTheNewMonitor()
    {
        var displays = new Displays();
        var request = CaptureTarget.Extend(Device, true);
        request.Volume.BoostDb = 6;
        using var session = await DesktopExtension.OpenAsync(displays, request, CancellationToken.None);
        Assert.Equal((4480, -180), displays.Position);
        Assert.Equal(CaptureKind.Monitor, session.Target.Kind);
        Assert.True(session.Target.IncludeAudio);
        Assert.Equal(CaptureAudioScope.ExtendedDisplay, request.AudioScope);
        Assert.Equal(request.AudioScope, session.Target.AudioScope);
        Assert.Same(request.Volume, session.Target.Volume);
        Assert.Contains(MediaTools.CaptureArguments(session.Target, null, true), a => a.Contains("hmonitor=2345:"));
        session.CheckHealth();
        session.Dispose();
        session.Dispose();
        Assert.Equal(1, displays.DetachCount);
    }

    [Fact]
    public async Task PreservesExistingVirtualDisplay()
    {
        var displays = new Displays { Connected = Virtual };
        var selection = CaptureTarget.Extend(Device, false, Virtual.Id);
        using (var session = await DesktopExtension.OpenAsync(displays, selection, CancellationToken.None))
        {
            session.CheckHealth();
            Assert.Null(displays.Position);
        }
        Assert.Equal(0, displays.DetachCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingSelectionCannotReconfigureOrSwitchDisplays(bool replaced)
    {
        var selection = CaptureTarget.Extend(Device, false, Virtual.Id);
        var displays = new Displays { Connected = replaced ? Virtual with { Id = "other" } : null };
        Assert.Null(displays.Read().PreviewFor(selection));
        await Assert.ThrowsAsync<IOException>(() => DesktopExtension.OpenAsync(displays, selection, CancellationToken.None));
        Assert.Null(displays.Position);
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public async Task CancelAfterAttachRollsBackBeforePlaybackStarts()
    {
        using var stop = new CancellationTokenSource();
        var displays = new Displays { OnAttach = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false), stop.Token));
        Assert.Equal(1, displays.DetachCount);
    }

    [Fact]
    public async Task RejectsPhysicalPrimaryAndMirroredSelections()
    {
        var displays = new Displays();
        await Assert.ThrowsAsync<IOException>(() => DesktopExtension.OpenAsync(displays,
            CaptureTarget.Extend(Main.Device, false), CancellationToken.None));
        foreach (var panel in new[] { Main, Second })
        {
            displays.Connected = Virtual with { X = panel.X, Y = panel.Y };
            Assert.True(displays.Read().VirtualNeedsSetup);
            await Assert.ThrowsAsync<IOException>(() => DesktopExtension.OpenAsync(displays,
                CaptureTarget.Extend(Device, false), CancellationToken.None));
        }
        Assert.Null(displays.Position);
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public async Task HotPlugStopsCaptureAndNeverDetachesTheReplacement()
    {
        var displays = new Displays();
        using (var session = await DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false),
                   CancellationToken.None))
        {
            displays.Connected = Virtual with { Id = "replacement" };
            Assert.Throws<IOException>(session.CheckHealth);
        }
        Assert.Equal(0, displays.DetachCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CannotSwitchOutputsWhileWaitingForMonitorHandle(bool alreadyAttached)
    {
        var displays = new Displays { Connected = alreadyAttached ? Virtual : null };
        displays.Resolve = output =>
        {
            if (output.Id != Virtual.Id) return 5678;
            displays.Connected = Virtual with { Id = "replacement" };
            return 0;
        };

        await Assert.ThrowsAsync<IOException>(() =>
            DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false), CancellationToken.None));
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public async Task RejectsAHandleReturnedAfterOutputReplacement()
    {
        var displays = new Displays();
        displays.Resolve = _ =>
        {
            displays.Connected = Virtual with { Id = "replacement" };
            return 2345;
        };

        await Assert.ThrowsAsync<IOException>(() =>
            DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false), CancellationToken.None));
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public async Task CancelDuringMonitorLookupPreservesReplacement()
    {
        using var stop = new CancellationTokenSource();
        var displays = new Displays();
        displays.Resolve = _ =>
        {
            displays.Connected = Virtual with { Id = "replacement" };
            stop.Cancel();
            return 0;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false), stop.Token));
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public async Task BecomingPrimaryStopsCaptureWithoutDisconnectingTheMainScreen()
    {
        var displays = new Displays();
        using (var session = await DesktopExtension.OpenAsync(displays, CaptureTarget.Extend(Device, false), CancellationToken.None))
        {
            displays.Connected = Virtual with { X = 0, Y = 0 };
            Assert.Throws<IOException>(session.CheckHealth);
        }
        Assert.Equal(0, displays.DetachCount);
    }

    [Fact]
    public void WirelessPreviewIsBoundToOneExtendedDisplay()
    {
        var receiver = Tv with { X = -1920 };
        var layout = new DesktopLayout([Main, receiver], []);
        var selection = layout.Wireless!;
        Assert.Equal(receiver, layout.PreviewFor(selection));
        Assert.True(layout.CanPreview(receiver));
        Assert.Null(new DesktopLayout([Main, Tv], []).PreviewFor(selection));
        Assert.False(new DesktopLayout([Main], []).CanPreview(receiver));
        Assert.False(new DesktopLayout([Main, receiver with { Id = "other" }], []).CanPreview(receiver));
        Assert.False(new DesktopLayout([Main, receiver, receiver with { Id = "clone" }], []).CanPreview(receiver));
    }

    [Fact]
    public void PreviewInputUsesTheCurrentVirtualDesktopOrigin()
    {
        var left = Second with { X = -2560 };
        var above = Tv with { Y = -1080 };
        Assert.Equal((-2560, -1080), DesktopLayout.PreviewInputOrigin([Main, above, left, Virtual], Virtual));
        Assert.Equal((0, -180), DesktopLayout.PreviewInputOrigin([Main, Virtual], Virtual));
        Assert.Null(DesktopLayout.PreviewInputOrigin([Main, left], Virtual));
        Assert.Null(DesktopLayout.PreviewInputOrigin([Main, Virtual with { Id = "changed" }], Virtual));
        Assert.Null(DesktopLayout.PreviewInputOrigin([Main, Virtual, Virtual with { Id = "clone" }], Virtual));
    }

    [Fact]
    public void VirtualPreviewNeverFallsBackToAnotherScreenOrWindow()
    {
        var extension = CaptureTarget.Extend(Device, false);
        var layout = new DesktopLayout([Main, Virtual], [Device]);
        Assert.Equal(Virtual, layout.PreviewFor(extension));
        Assert.Null(new DesktopLayout([Main], [Device]).PreviewFor(extension));
        Assert.Null(new DesktopLayout([Main, Virtual], ["other"]).PreviewFor(extension));
        Assert.Null(new DesktopLayout([Main, Virtual with { X = 0, Y = 0 }], [Device]).PreviewFor(extension));
        Assert.Null(layout.PreviewFor(new CaptureTarget(CaptureKind.Window, 12, 34, "App", false)));
    }

    private sealed class Displays : IDesktopDisplays
    {
        public Output? Connected { get; set; }
        public Action? OnAttach { get; init; }
        public (int X, int Y)? Position { get; private set; }
        public int DetachCount { get; private set; }
        public DesktopLayout Read() => new(Connected is { } v ? [Main, Second, v] : [Main, Second], [Device]);
        public void Attach(string device, int x, int y)
        {
            Assert.Equal(Device, device);
            Position = (x, y);
            Connected = Virtual;
            OnAttach?.Invoke();
        }

        public Func<Output, nint> Resolve { get; set; } = output => output == Virtual ? 2345 : 0;
        public nint Monitor(Output output) => Resolve(output);

        public void Detach(string device)
        {
            Assert.Equal(Device, device);
            DetachCount++;
            Connected = null;
        }
    }
}
