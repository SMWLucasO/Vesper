# Picking up Vesper on a new PC

[Project overview](../README.md) · [Codex instructions](../AGENTS.md) · [Code map](Development.md) · [Playback guide](Playback.md)

[Private backup](#what-to-keep-privately) · [Build](#build-the-current-app) · [Tests](#verify-the-clone-without-using-the-tv) · [TV setup](#restore-the-tv-setup) · [Next live check](#next-live-check)

**Checkpoint · 18 December 2026**

The last tested application change was [61df205](https://github.com/SMWLucasO/Vesper/commit/61df205983a0baf02d1f0cf68450c32e032d324e). [Windows CI passed](https://github.com/SMWLucasO/Vesper/actions/runs/50338940044). At this point [v1](https://github.com/SMWLucasO/Vesper/releases/tag/v1) was the latest public installer. It predates Extend, interactive preview and isolated screen audio. Use the current `main` branch to resume development. Check [Releases](https://github.com/SMWLucasO/Vesper/releases) for anything newer.

**First task after recovery** — Verify that a real player on the extended desktop is audible on the Hisense alone while a second app and notifications stay on the PC. The last two-player test checked the Windows side. The final listening test on the TV is still open.

## Start a fresh Codex session

Open the cloned repository folder in Codex. The root `AGENTS.md` holds the working conventions. You can paste this message into a fresh session.

> Read AGENTS.md and docs/Handoff.md. Compare this checkout with the checkpoint, build Vesper from source and run the local checks. Tell me which optional devices are missing. Leave my monitor layout and audio defaults alone. Wait for me before a live TV test.

Before contributing from a new machine, check `git remote -v`, `git config user.name` and `git config user.email`. Configure your preferred public commit identity if missing. The repository does not carry local Git configuration or authentication.

## What to keep privately

Before wiping Windows, stop sharing and close TV Firefox. The following items are outside Git.

| Item | Recovery |
| --- | --- |
| Movies, original downloads and other personal media | Save anything you want to keep separately. Test films in `artifacts/films` are ignored too. |
| `%LOCALAPPDATA%\Vesper\Firefox-TV` | Optional TV browser profile. Back it up privately if needed. It may contain cookies, history and credentials. Be prepared to sign in again. |
| `receiver.txt`, `AudioRoutes` and `TV Browser` under `%LOCALAPPDATA%\Vesper` | Rediscover the receiver. Let Vesper recreate local routing state and the browser program copy. Old Windows device IDs can change. |
| `artifacts/`, `dist/`, `bin/`, `obj/` | Rebuild tools and binaries. Raw traces and one-off diagnostics are local. Key measurements are in [Hisense field notes](Hisense-streaming.md). |
| Developer accounts | Retain account recovery access privately. Sign in to GitHub and Codex again on the new machine. A public clone and local build need no signing token. |

## Build the current app

Use Windows 11 x64 for the full setup. Install [Git](https://git-scm.com/downloads/win), [PowerShell 7.2 or newer](https://github.com/PowerShell/PowerShell/releases) and the [stable .NET 10 x64 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). [global.json](../global.json) selects the .NET 10 SDK. The recovery rehearsal used SDK 10.0.302. Run the following in PowerShell 7 from a parent folder. Skip the first two lines if already in the clone.

```powershell
git clone https://github.com/SMWLucasO/Vesper.git
Set-Location Vesper
git status --short --branch
dotnet --version

$build = "artifacts/local-$(Get-Date -Format yyyyMMdd-HHmmss)"
$version = 'v0.0.0-local'
./eng/release/Build-Installer.ps1 -PayloadOnly -Directory $build -Tag $version
./eng/release/Test-Payload.ps1 -Directory "$build/payload" -Tag $version
```

This downloads the pinned media tools, checks their hashes and builds a self-contained app. `-Tag` supplies **local version metadata only**. These commands create no Git tag, GitHub release or installed application. Inno Setup is only needed to compile an installer. Keep the payload directory together.

To launch the new build when ready, run `& "$build/payload/Vesper.exe"` from the same shell. On later visits, open `Vesper.exe` under the corresponding `artifacts/local-…/payload` folder. This avoids launching an older Start menu installation by mistake.

For routine code changes, use `dotnet run --project src/Vesper -c Release` in the shell where the fixture below added the tools to PATH. The smaller [publish script](../publish.ps1) alone does not fetch media tools. The pinned FFmpeg supports `gfxcapture`, `dup_frames` and `scale_aspect`. An old `ffmpeg-screen.exe` beside the app takes precedence for screen capture.

## Verify the clone without using the TV

In the same shell, reuse the downloaded tools. The fixture creates a silent 14-second clip. The UI checks use a simulated receiver and produce local screenshots.

```powershell
./eng/New-TestMedia.ps1 -Directory "$build/media" -ToolsDirectory "$build/payload"
dotnet build Vesper.slnx -c Release -warnaserror
dotnet format whitespace Vesper.slnx --no-restore --verify-no-changes
dotnet test Vesper.slnx -c Release --no-build
dotnet run --project tests/UiSmoke -c Release --no-build -- --verify "$env:VESPER_TEST_CLIP"
dotnet run --project tests/UiSmoke -c Release --no-build -- "$build/ui" 694 414
```

At the checkpoint, **342 passed and two were skipped** by default. A fresh Release-only checkout can give `dotnet format` a WPF design-time warning about `PlaybackMode`. Building once with `dotnet build Vesper.slnx --no-restore` in the default Debug configuration cleared it here. Rerun formatting to confirm.

For the other two tests, use a Windows 11 PC with NVIDIA HEVC NVENC. The first test switches video variants. The second captures only the silent test host. Use a fresh media folder for each run.

```powershell
$env:VESPER_NVENC_TEST_CLIP = Join-Path (Resolve-Path "$build/media") 'nvenc.mp4'
& "$build/payload/ffmpeg.exe" -nostdin -v error -f lavfi -i 'testsrc2=s=1920x1080:r=30:duration=21' -f lavfi -i 'anullsrc=r=48000:cl=stereo' `
    -t 21 -c:v libx264 -preset ultrafast -crf 20 -pix_fmt yuv420p -c:a aac $env:VESPER_NVENC_TEST_CLIP
$env:VESPER_SELF_LOOPBACK_TEST = '1'
dotnet test Vesper.slnx -c Release --no-build
```

**344 passed** with these options on the reference PC. The [CI workflow](../.github/workflows/ci.yml) also renders 896 × 498 and 1180 × 520 and checks the release and signing rules. See [development checks](Development.md#build-and-verification) for loopback capture, latency, seeking beyond 4 GiB and long movies.

## Restore the TV setup

The reference setup used Windows 11 x64, a GeForce RTX 4070 Ti and a Hisense 50A72NQ (2024) on 5 GHz Wi-Fi. These are test conditions. Ordinary file playback works without a virtual display or virtual audio driver.

1. **Receiver.** Put both devices on the same trusted LAN. Enable **Content Sharing** on VIDAA. Choose the Hisense **DLNA** entry in Vesper. A Chromecast on the same TV appears independently. Run `dotnet run -c Release --project tests/ReceiverCheck -- dlna` for discovery only. Do not publish the returned LAN addresses.
2. **Display.** For [Extend over DLNA or Cast](Playback.md#dlna-and-google-cast), install [VirtualDrivers' Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases) separately. The reference adapter was MttVDD 26.12.3.103. Use one virtual screen, keep a physical display primary and extend only the virtual screen in Windows. Start with 1920 × 1080 at 60 Hz to the right of the physical desktop.
3. **Shared monitor.** An earlier display change caused a monitor connected to a second computer to switch inputs. Leave the virtual screen attached between sessions. In **Ctrl+S → Extend → Use DLNA or Google Cast**, use **Select extended screen**. **Use temporary screen** changes display topology and may wake other panels. Windows Cast via **Win+K** is a separate Miracast path with Windows-managed audio.
4. **Audio.** For TV-only playback on Windows 11, install [VB-CABLE](https://vb-audio.com/Cable/) separately. The tested driver was 3.5.2.0. Record the normal playback, recording and communications defaults first. The installer changed defaults during setup here. Check and restore those choices afterward. Keep **CABLE Input** available as a stereo playback device for individual apps. Keep your headset and microphone as usual.
5. **Optional browser.** Install desktop Firefox if you want **Open TV Firefox**. With the cable present, Vesper refreshes a separate local program copy from the installed browser. It took about 380 MB here. A separate profile alone still shared the Windows output preference. Close a previous TV Firefox window if its profile is busy. Other players use the same screen audio rules.

Driver installation can require administrator approval or a restart. Follow the vendor's instructions. Vesper does not bundle these drivers or need changes to Windows driver security.

## Next live check

When the TV is available for testing, start with a blank virtual display. Its entire visible area will be shared.

1. Select the existing extended screen and the native Hisense receiver. Start sharing with sound off. Open the moving clock with `dotnet run -c Release --project tests/CaptureCheck -- --pattern`. Focus the clock and move it with **Win+Shift+Left/Right**. Verify the clock on the TV as well as the preview. Resize the preview and drag the clock by its face. Verify other monitors keep their input.
2. Play distinct, non-private audio in **two different applications**. Keep one on the PC and move the other onto the virtual display. Enable **Share screen audio**. Look for **TV audio isolated · VB-CABLE**. Listen at both ends. Only the TV app should play on the Hisense. The other app and PC notifications should remain on the PC.
3. Move the TV app back, return it, minimize it, then switch audio off and stop sharing. Allow for already-buffered TV sound. Confirm the player returns to its prior output, no unrelated app moves, and the pre-existing display remains connected. Repeat with a browser if useful.
4. If you see **PC audio skipped**, the player may be holding its old device. Restart playback or choose **CABLE Input** inside that app. If an app spans displays, try a separate player or the TV Firefox copy. See [audio troubleshooting](Playback.md#keep-pc-notifications-off-the-tv).

**What was verified.** A moving clock appeared on the Hisense and local preview. A later two-player Windows test used real playback sessions, VB-CABLE and the Vesper mixer with simulated window placement. One player switched away from the headset and back while the other stayed local. All six Windows audio defaults matched their original values afterward. A legacy `PlaySound` stream ignored the requested switch and Vesper excluded it. The hardware experiment used a local test harness. The checked-in [router tests](../tests/Vesper.Tests/DisplayAudioRouterTests.cs) simulate Windows policy.

## Implementation notes worth keeping

- **Display identity.** [DesktopExtension](../src/Vesper.Player/Displays/DesktopExtension.cs) owns temporary attachment. [DesktopLayout](../src/Vesper.Player/Displays/DesktopLayout.cs) handles cloned paths and verifies the selected output. Display numbers, coordinates and handles may be reused. [PreviewInteraction](../src/Vesper/Sharing/Preview/PreviewInteraction.cs) maps the preview image to bounded Windows touch input. It does not forward keys.
- **Audio isolation.** [DisplayAudioSelection](../src/Vesper.Player/Capture/DisplayAudioSelection.cs) selects app trees. [DisplayAudioRouter](../src/Vesper.Player/Capture/DisplayAudioRouter.cs) checks for shared executable paths and [actual active playback devices](../src/Vesper.Player/Capture/PlaybackSessions.cs). Capture stays scoped to process trees. Muting a local session also muted loopback in testing. Without VB-CABLE, filtered audio can still play locally.
- **Windows updates.** [AppAudioPolicy](../src/Vesper.Player/Capture/AppAudioPolicy.cs) uses an internal Windows 11 interface. Recheck it after OS upgrades. A policy write can succeed before a session moves. Windows can group audio sessions, and a helper process may own playback. [RouteClaim](../src/Vesper.Player/Capture/RouteClaim.cs) lets Vesper restore temporary preferences on a later launch if a player exits first.
- **Sound controls.** **Ctrl+M** opens [TV volume and stream boost](Playback.md#adjust-sound). TV mute and volume affect the receiver. Stream boost affects the encoded mix. The live audio switch controls capture. [TvAudioController](../src/Vesper/Audio/TvAudioController.cs) preserves pending writes so an old reading cannot undo a recent slider change. Keep the FFmpeg audio timeline continuous across live switches.
- **Performance.** For long films, favor original-quality Direct play. For live DLNA, keep the short, bounded [transport buffer](../src/Vesper.Server/Delivery/LiveTransport.cs). The measured 60 ms median was local capture-to-decode latency. The [Hisense field notes](Hisense-streaming.md) cover receiver buffering, the Cookie encoding exception, MIME negotiation, qWAVE and actual 4K traces. The [feature-length 4K trace](Hisense-streaming.md#partial-run-with-a-feature-length-4k-file) reached 23:09. A full hour of uninterrupted 4K playback on the TV remains unverified.
- **Releases.** Vesper uses MIT. At this checkpoint, GitHub's `WINDOWS_SIGNING_MODE` was `unsigned`. The SignPath integration is in source. Confirm Foundation approval and repository settings before enabling signing. Use the [release checklist](Release.md#enable-signpath-signing) and [signing policy](Code-signing.md). A normal push runs CI without publishing a new installer.
