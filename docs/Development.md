# Developing Vesper

[Vesper](../README.md) · [Playback guide](Playback.md) · [Hisense test results](Hisense-streaming.md)

For a fresh checkout, follow the [maintainer handoff](Handoff.md) to build the current app with its media tools and check what still needs hardware testing.

## Where to make a change

| Area | Start here | Responsibility |
| --- | --- | --- |
| Desktop | [App startup](../src/Vesper/App.xaml.cs) and [window](../src/Vesper/Shell/MainWindow.xaml.cs) | Startup supplies the real providers. The window handles user input, WPF lifetime and rendering. |
| Design | [Dusk theme](../src/Vesper/Themes/Dusk.xaml) and [component index](design/README.md) | Shared inks, typography, icons, templates and interaction states. |
| Receivers | [Contracts](../src/Vesper.Core/Contracts.cs) and [discovery](../src/Vesper.Player/Receivers/ReceiverDiscovery.cs) | DLNA and Cast implement the same provider and session contracts. Only providers with the capability implement stream negotiation or recovery. |
| Playback | [Mode rules](../src/Vesper.Player/Playback/PlaybackMode.cs), [session](../src/Vesper.Player/Playback/Playback.cs) and [controller](../src/Vesper.Player/Playback/PlaybackController.cs) | The picker and startup use the same compatibility rules. Startup owns pending resources until it hands the session to the controller. |
| Media | [Tool runner](../src/Vesper.Player/Media/MediaProcess.cs), [capture](../src/Vesper.Player/Capture/CaptureEncoder.cs) and [adaptive encoding](../src/Vesper.Player/Streaming/AdaptiveEncoder.cs) | Encoders choose arguments. The runner owns process lifetime, cancellation and pipes. |
| Extended desktops | [Display layout](../src/Vesper.Player/Displays/DesktopLayout.cs), [virtual display session](../src/Vesper.Player/Displays/DesktopExtension.cs) and [Extend tab](../src/Vesper/Sharing/CapturePicker.Extend.cs) | Windows handles Miracast. DLNA and Cast resolve a virtual output into a monitor handle only at playback startup. |
| Screen audio | [Window selection](../src/Vesper.Player/Capture/DisplayAudioSelection.cs), [playback sessions](../src/Vesper.Player/Capture/PlaybackSessions.cs) and [output routing](../src/Vesper.Player/Capture/DisplayAudioRouter.cs) | On Windows 11 with VB-CABLE, check the actual output of each app tree before including it. Isolate Windows' internal per-app audio settings behind `IAppAudioPolicy`. |
| Delivery | [HTTP server](../src/Vesper.Server/MediaServer.cs) and [transfer tracking](../src/Vesper.Server/Transport/TransferTracker.cs) | A new range request can supersede an earlier one. Only the newest request can trigger interrupted playback recovery. |

## Implementation

- `Vesper` is the WPF desktop client. It saves the selected receiver type and address in `%LOCALAPPDATA%\Vesper\receiver.txt` after the receiver accepts playback. It does not store a file history.
- `Vesper.Player` coordinates single-session playback, cancellation, optional preview and conversion. The server and any temporary conversion or download are disposed on stop or normal exit. An interrupted process or a locked file can leave a `Vesper-*` directory in the Windows temp folder.
- `Vesper.Server` uses Kestrel on the PC interface routed to the receiver. It serves one open file with independent 64-bit byte ranges. Reads go into the response pipe in 128 KiB chunks. Each connection has an 8 MiB write threshold so reads can run ahead of the socket while a stalled client is bounded. The server listens on a temporary port, requires an unpredictable URL and checks the peer IP.
- Adaptive DLNA keeps the response and write thresholds at 128 KiB each so changes reach the TV promptly. The server selects complete segments and maintains the MPEG-TS continuity counter for each packet identifier. The encoder aims to prepare up to two minutes ahead on disk. A new GET starts with a fresh estimator and its own counters.
- On Windows, the app requests [qWAVE video priority](https://learn.microsoft.com/en-us/windows/win32/api/qos2/nf-qos2-qosaddsockettoflow) per authorized media socket. There are no router or firewall configuration changes. If priority is unavailable playback continues normally.
- For supported local MP4 and M4V files with a trailing movie index, Direct play serves the index up front and adjusts chunk offsets in memory. This gives the receiver [fast access to the index](https://ffmpeg.org/ffmpeg-formats.html#Fragmentation) without copying a multi-gigabyte movie. The file stays unchanged. Unknown layouts, fragmented movies, oversized indexes and offset overflows fall back to ordinary file serving.
- Weak Wi-Fi uses FFmpeg to publish two-second MPEG-TS segments. The Hisense gets a continuous stream after two complete parts. Cast gets an HLS EVENT playlist after four published parts, or sooner for a finished short clip. A probing or reconnecting client reuses the same encoder. Temporary files, unrecognized paths and other peers are excluded. Cast may label the stream live. Pause support depends on the receiver.
- For local transport streams the DLNA provider looks up the renderer's advertised HTTP formats. The media server and the playback command use the same type. This adds no capability lookup to direct MP4 or Cast playback.
- `Vesper.Dlna` uses SSDP and AVTransport, plus [VIDAA discovery and descriptor lookup](https://github.com/tombabolewski/vidaa-control/blob/main/vidaa/discovery.py) for devices that ignore multicast. `Vesper.Cast` uses mDNS and [Cast media messages](https://developers.google.com/cast/docs/media/messages). Cast control uses TLS with a device-issued certificate without verifying Google's device identity chain. DLNA control and local HTTP media are unencrypted. Use a trusted LAN and check the receiver name before playback.

## Continuous integration

See [Windows releases](Release.md) for the self-contained installer, tag format and release checks. The local `publish.ps1` build below is a smaller developer build that uses system runtimes.

The [Windows workflow](../.github/workflows/ci.yml) runs on pushes to `main`, pull requests and manual dispatch. It checks formatting, treats compiler warnings as errors, exercises playback over loopback and publishes a framework-dependent x64 app to the runner. The [run artifacts](https://github.com/SMWLucasO/Vesper/actions/workflows/ci.yml) retain test reports and synthetic WPF previews for seven days. The runner skips hardware encoding and Windows process audio capture. The audio gain test uses generated samples.

To reproduce the media checks in PowerShell 7, run the following from the repository root. The [fixture script](../eng/New-TestMedia.ps1) downloads the same pinned FFmpeg, FFprobe, yt-dlp and Node.js builds as the installer, checks their SHA-256 digests and creates a 14-second clip. It changes PATH only for the current process. The fixture directory is ignored by Git.

```powershell
dotnet build Vesper.slnx -c Release -warnaserror
dotnet format whitespace Vesper.slnx --no-restore --verify-no-changes
./eng/New-TestMedia.ps1 -Directory artifacts/ci-media
dotnet test Vesper.slnx -c Release --no-build
dotnet run --project tests/UiSmoke -c Release --no-build -- --verify "$env:VESPER_TEST_CLIP"
dotnet run --project tests/UiSmoke -c Release --no-build -- artifacts/ui/default 896 498
```

## Build and verification

For a developer build, clone the repository and run the commands below from its root on a Windows x64 PC with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The framework-dependent executable needs .NET 10 Desktop and ASP.NET Core runtimes on the PC. FFmpeg, ffprobe and yt-dlp are optional executables on PATH or next to the player. They enable conversion, thumbnail extraction, video metadata and page links. Use a recent FFmpeg build with libx264, HLS, `-readrate_initial_burst`, `-readrate_catchup` and the scale filter's `reset_sar` option for Weak Wi-Fi.

For screen sharing, check `ffmpeg -hide_banner -h filter=gfxcapture` for `hwnd`, `hmonitor` and `dup_frames`. Repeating frames keeps the live stream running while a window is static. A separate compatible [Windows FFmpeg build](https://ffmpeg.org/download.html#build-windows) can be supplied with `./publish.ps1 -ScreenEncoderPath 'C:\path\to\ffmpeg.exe'`. The script copies it beside the player as `ffmpeg-screen.exe`, used only for screen sharing. Keep that file with the app.

```powershell
dotnet build Vesper.slnx -c Release -warnaserror
dotnet test Vesper.slnx -c Release
./publish.ps1
.\dist\Vesper.exe
```

The test suite uses loopback receivers. To exercise the external tools and desktop controls with a short synthetic clip, run the following in PowerShell.

```powershell
New-Item -ItemType Directory -Force artifacts | Out-Null
ffmpeg -v error -f lavfi -i "testsrc2=s=1280x720:r=30:duration=14" -f lavfi -i "anullsrc=r=48000:cl=stereo" -t 14 -c:v libx264 -preset veryfast -crf 18 -g 30 -pix_fmt yuv420p -c:a aac -movflags +faststart artifacts/TV-check.mp4
$env:VESPER_TEST_CLIP = (Resolve-Path artifacts/TV-check.mp4).Path
if (Test-Path dist/ffmpeg-screen.exe) { $env:VESPER_SCREEN_FFMPEG = (Resolve-Path dist/ffmpeg-screen.exe).Path }
dotnet test Vesper.slnx -c Release
dotnet run -c Release --project tests/UiSmoke -- --verify artifacts/TV-check.mp4
dotnet run -c Release --project tests/UiSmoke -- artifacts/preview
```

The display audio tests simulate window placement, shared browser processes, application exits and changes to a stereo mix. They use generated samples and do not capture desktop audio. The live audio switch keeps the same encoder and receiver connection while app windows move.

Setting `VESPER_SCREEN_FFMPEG` enables an audio test that sends generated stereo tones through the screen encoder and decodes the resulting AAC from MPEG-TS in memory. It checks gain and limiting without using any sound devices. To read a DLNA TV's volume and mute state without starting or interrupting playback, run `dotnet run -c Release --project tests/ReceiverCheck -- dlna <receiver-ip> --audio`.

The optional Windows capture check opens its own small test window. It sends only that window through the local media server to an FFmpeg decoder on loopback. Use a compatible FFmpeg on PATH or put `ffmpeg-screen.exe` next to the test executable. The test checks decoded colors, motion, frame cadence, audio samples and timestamp drift. The timing starts when WPF requests a color change and ends when the decoder returns the changed pixels. The TV can add its own delay. The sound checks capture only the silent test process tree. Use `--toggle-sound` to switch capture four times while checking the same continuous stream. Use `--pattern` alone to open a three-minute test clock for manual selection in the player.

```powershell
dotnet run -c Release --project tests/CaptureCheck -- --static
dotnet run -c Release --project tests/CaptureCheck -- --long --app-sound --close
dotnet run -c Release --project tests/CaptureCheck -- --cast --app-sound
dotnet run -c Release --project tests/CaptureCheck -- --toggle-sound
```

The optional throughput check creates a real 5 GiB file in the temp directory, stalls the client, performs a second seek beyond 4 GiB, verifies the full transfer and removes the file. The result measures this PC and excludes Wi-Fi, Ethernet and receiver performance.

```powershell
dotnet run -c Release --project tests/StreamingBench -- --5gb
```

To check a specific video, run the direct playback benchmark with its path. It compares three decoded frames after seeking and checks the full encoded video and first audio track against the local file. The result measures loopback speed only.

```powershell
dotnet run -c Release --project tests/StreamingBench -- --direct artifacts/TV-check.mp4
```

For the optional GPU test, set `VESPER_NVENC_TEST_CLIP` to an SDR video longer than 15 seconds with audio before running the test suite. It exercises all three encoders and decodes a stream that changes variant at every boundary. For a real TV comparison, append `--adaptive` or `--direct` to the DLNA ReceiverCheck command. These flags start a three-minute test on the selected TV and check whether the reported playhead keeps pace. Use a clip at least three minutes long. This command interrupts existing playback.

```powershell
dotnet run -c Release --project tests/ReceiverCheck -- dlna <receiver-ip> <file-path> --adaptive
```

### Long movie test

The test paths below refer to local files. A fresh clone contains no films. Use your own authorized copy or substitute a suitable long movie and adjust the paths.

The local fixture in `artifacts/films` comes from [Wikimedia Commons’ public-domain edition of Nosferatu](https://commons.wikimedia.org/wiki/File%3ANosferatu_%281922%2C_English_titles_1947%29.webm). F. W. Murnau directed the 1922 film. This 1:24:20 edition has English intertitles from 1947 and no soundtrack. The downloaded WebM matches the source SHA-1 `4d78cee99f7e9b1576e4d72bd28af58875251e12`. The MP4 uses H.264 and a silent AAC track to exercise both decoders. Neither file is part of the executable.

The following checks run on loopback. The movie check compares frame hashes after four seeks, decodes the entire movie through the local media server, resumes after the one-hour mark, and decodes the final 405 seconds over DLNA and 135 seconds over Cast HLS. Each path includes 45 seconds of paced delivery after the initial burst. The check leaves the physical TV alone.

```powershell
dotnet run -c Release --project tests/StreamingBench -- --movie artifacts/films/Nosferatu-1922.mp4
dotnet run -c Release --project tests/StreamingBench -- --progressive artifacts/films/Nosferatu-1922.mp4
```

`tests/ReceiverCheck` is a developer diagnostic for live hardware. Running it with just `dlna` or `cast` lists receivers. Passing a local IP and a short clip path as additional arguments starts playback on that device and may interrupt an existing session. The helper is separate from the desktop app and may trigger its own firewall prompt.

For long sessions use the desktop app's [one-shot playback trace](Hisense-streaming.md#monitor-one-session) and `tests/Watch-Playback.ps1`. The watcher reads the log locally without sending extra commands to the TV.
