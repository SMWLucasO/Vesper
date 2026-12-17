# Vesper

Vesper is a Windows app for playing movies and sharing a window or display on a Hisense VIDAA TV over DLNA or on a Google Cast receiver. It uses the receiver's own player. The [opening artwork and app icon](docs/Vesper-artwork.md) are bundled locally.

## Play a file

1. Put the receiver and PC on the same trusted home network. On the [Hisense 50A72NQ](https://be.hisense.com/producten/televisies/hi-qled-tv/TV-SET-50A72NQ-HSN/p/000000000020013327), turn on **Content Sharing** (**Content delen**). Look in **Settings → Connection → Mobile Device Connection**. The [VIDAA manual](https://www.hisense.com.my/wp-content/uploads/2025/08/A-91730_9618VIDAA_U85_eng_2024.07%E5%AE%8C%E6%95%B4%E6%9F%A5%E7%9C%8B%E7%89%88-1.pdf#page=50) describes this setting. The menu can vary by firmware.
2. Run `dist\Vesper.exe`. Drop a video into the window, use **Open file**, or drag a video onto the executable in Explorer.
3. Choose your TV under **Cast to**. Keep **Direct play** selected and press **Play on TV**. Accept any playback prompt on the TV. You can minimize the app. Keep the PC connected and the player running.
4. Use **Space** to pause or resume, **Esc** to stop and the timeline to seek. When the timeline has keyboard focus, the arrow keys skip 10 seconds. Device support varies.
5. After stopping or losing the connection, leave the same file open. **Resume from…** uses the last time reported by the receiver. **Start over** plays from the beginning. You can change receiver or playback mode before resuming. Opening another video, finishing the movie or closing the app clears the bookmark. With a local file open and playback idle, **Ctrl+G** lets you enter a position such as `4:34` or `1:02:13`. Enter `0:00` to clear it.

On the **50A72NQ**, start with **Direct play** for the original soundtrack and picture. If the connection can't sustain the bitrate, use **Adaptive 4K** on an NVIDIA PC for 4K SDR video. The [Hisense playback notes](docs/Hisense-streaming.md) explain receiver tests, status indicators and Wi-Fi measurements.

## Adjust sound

Select your Hisense's **DLNA** entry and choose **Sound** or press **Ctrl+M**. You can do this before playback or while watching. Press **Esc** to close the panel.

- **TV volume** and **Mute** control the television itself. These settings can carry over to other things you watch. Opening the panel reads the TV's current settings without changing them. Reopen it after using the remote to refresh the reading. If the receiver doesn't offer these controls, use the remote.
- **PC stream boost** appears when sharing a screen or window with audio enabled. If the TV volume is comfortable for movies but the shared app is quiet, start at **+6 dB** and adjust while listening. The boost applies only to the shared audio and leaves Windows volume unchanged. A new selection starts at **0 dB**. A stereo limiter protects loud peaks when boost is on.

## Share a screen or window

1. Select **Screen or app** (**Ctrl+S**). Choose **Entire screen** to send one display, or **App window** to share a single window. Display numbers, resolution and placement help identify the right screen. Use **Refresh** after opening a new app or connecting another display.
2. Sound starts off. **Include app audio** captures playback from that process and its children, which can include other tabs or windows. **Include PC audio** includes other apps and notifications. Neither option uses the microphone. [Windows process loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) requires Windows 11 or a compatible build.
3. Confirm the source and check the receiver under **Cast to**. Capture starts only when you press **Start sharing**. Keep the shared window open and restored. You can put it in fullscreen after starting. If an exclusive fullscreen game minimizes when switching apps, select the entire display and then return to the game. Everything visible on that display will be shared. Protected content can appear black.
4. Choose **Stop sharing** or press **Esc** in Vesper. The receiver can show already buffered frames for a few more seconds.

For the lowest delay on the Hisense, choose its **DLNA** entry. Vesper fits the picture into 1920 × 1080 at a target of **60 fps** and sends a continuous H.264 stream with 48 kHz stereo AAC. Google Cast uses a 30 fps HLS stream for compatibility. Vesper tries NVIDIA hardware encoding first and can fall back to software. The activity panel reports the encoder's average fps and local send rate. A TV can buffer additional video before displaying it. For movies saved on the PC, **Direct play** preserves the original picture and audio and allows seeking.

Sharing uses [FFmpeg's Windows Graphics Capture source](https://ffmpeg.org/ffmpeg-filters.html#gfxcapture) with an explicit window or monitor handle. Window titles stay in the picker. Live DLNA uses an in-memory buffer with a 500 ms read limit and a new keyframe every quarter second. A new connection joins at the most recent keyframe. Cast uses a rolling set of temporary files removed when sharing ends normally. An unexpected exit can leave a few seconds of Cast video and any enabled audio in the temp folder. Both use the same receiver address restrictions and temporary URL as movie playback. Use a trusted network.

### Choose the playback mode

Select **Direct play** below the receiver list to open the menu.

| Mode | When to use it | Startup and controls |
|---|---|---|
| Direct play | Best quality and lowest CPU use | Original audio and video. Starts immediately and supports receiver seeking. |
| Adaptive 4K | Full resolution up to 3840 × 2160 on a fluctuating connection | Requires DLNA, NVIDIA CUDA decoding and HEVC NVENC. Re-encodes while playing. Pause and stop are available. For local files, stop and use Ctrl+G to move to a new position. |
| Weak Wi-Fi | Stutters, dropouts, or a TV that refuses a resume seek | Prepares the first few seconds at up to 480p and keeps encoding during playback. Pause and stop are available. Resume starts a fresh stream at the bookmark. |
| Smaller MP4 | The TV needs a fixed length or you want low bitrate and seeking | Converts the entire file first at up to 480p. |
| Compatible MP4 | Unsupported codec or audio format | Converts the entire file first at up to 1080p. |

**Adaptive 4K** uses FFmpeg and the NVIDIA GPU to prepare three HEVC versions at the same resolution. It starts at a 2 Mbps video target and can move to 4.5 or 10 Mbps as delivery improves. The player chooses a version for the next two seconds based on the transfer speed and packet retries. It does not upscale small sources. The **HEVC target** excludes audio and container overhead. Allow for peaks. The first audio track becomes 128 kbps stereo AAC. Use Direct play to retain HDR, original surround audio and full picture detail. A two-hour movie may use around 16 GB of temporary space for the three versions, plus the source download for a YouTube link. Stop releases the temporary files.

Weak Wi-Fi uses H.264 with a 500 kbps video rate cap and 80 kbps stereo AAC when audio is present. Allow extra bandwidth for peaks and transport overhead. Once the first segments are ready, the PC keeps preparing up to six minutes ahead for DLNA or 90 seconds for Cast, then paces the conversion. **Prepared through** shows encoder progress on this PC. The receiver chooses its own buffer size. Conversion uses temporary disk space until you stop, including while paused. A two-hour movie in Weak Wi-Fi mode can need around 600 MB of free space.

**Ctrl+O** opens a file. **Ctrl+V** opens the link dialog. A direct HTTP or HTTPS video link goes to the receiver, including any query string. The receiver needs access to that URL. For supported web pages, [yt-dlp](https://github.com/yt-dlp/yt-dlp) attempts to fetch one public video into a temporary directory on this PC before sending it. This takes time and disk space. Private, DRM-protected, live and multi-video pages are outside the intended use case. Only use trusted links you have permission to play.

### YouTube in the highest available quality

Paste a YouTube watch or share link. **Highest quality** selects [yt-dlp's best video and audio](https://github.com/yt-dlp/yt-dlp#format-selection) with no 1080p cap. FFmpeg combines the tracks without re-encoding. The actual resolution depends on what the publisher made available and which formats yt-dlp can access. The TV needs to support the selected codecs. Install yt-dlp and FFmpeg on the PC. The app can use Node.js if installed for YouTube extraction.

When ffprobe is installed, the player shows the resolution, size and average bitrate of the downloaded file during playback. For repeat viewing, open a saved file with **Direct play**. The app streams its original video and audio on the local network. At 4K, check that the network can sustain more than the displayed average bitrate. **Weak Wi-Fi** reduces resolution and is unsuitable for a full-quality test.

## Large files and troubleshooting

- **Slow playback.** Direct play leaves the original audio and video intact. The size of a movie mainly affects how long the transfer lasts. The connection must sustain the bitrate, including peaks. The Mbps figure under the video is the file average. Use Ethernet or strong 5 GHz Wi-Fi and avoid saturating the network. A PC and TV on the same Wi-Fi may share airtime for both hops. The TV decides how much data to request ahead of playback.
- **Unstable Wi-Fi.** The app flags repeated timeouts with substantial retransmissions. On DLNA, try **Direct play → Adaptive 4K**. The same option is available under **Highest quality** for YouTube pages after pasting a link. Both link modes download first. For a very weak signal, **Weak Wi-Fi** drops to 480p. A long enough interruption can exhaust the TV's buffer in any mode.
- **Waiting for TV** means the player is still waiting for a video transfer. **Loading video** means playback hasn't been confirmed. **TV status unavailable** means the status check failed and the picture may still be moving. **Playback stalled** means the TV reported the same positive position repeatedly for at least five seconds while claiming to play.
- **No TV listed.** Turn on the TV, check Content Sharing, then select **Rescan**. Avoid guest networks with device isolation. Use **Add by IP** with the address in the receiver’s network settings if multicast is unavailable. The app searches for DLNA renderers and Google Cast video receivers on IPv4, and checks its last saved DLNA address directly. The Hisense may identify itself as **Living Room TV**. A Chromecast may need internet access to start its default receiver.
- **No file request reaches the PC.** Check [Windows Firewall](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/rules) for the executable you launched and the active network profile. Windows can ask separately about the renamed Vesper executable. A public profile can be more restrictive. Use only a trusted home network. A rule can be scoped to this program, inbound TCP and the receiver’s IP. Keep the firewall enabled. An earlier explicit block rule may override an allow rule. The app never edits firewall rules.
- **Unsupported format or no audio.** Try the other receiver first. [Google Cast codec support](https://developers.google.com/cast/docs/media) depends on the device. Click **Direct play** to switch to **Compatible MP4**. FFmpeg prepares a temporary H.264 video at up to 1080p and 30 fps with stereo AAC when audio is present. This re-encodes before playing, needs space on the PC and can take minutes or longer. It uses the first video and audio tracks. HDR, multi-channel audio and subtitles are not preserved by conversion. The original stays untouched.
- **Seeking or status unavailable.** Some receivers do not report position, duration or changes made by the TV remote. The byte counter shows video read into the local server's send queue, including repeated reads after a seek. It does not measure the TV’s buffer. The diagnostic helper reports separate Windows [TCP socket counters](https://learn.microsoft.com/en-us/windows/win32/api/mstcpip/ns-mstcpip-tcp_info_v0) while a media connection is active.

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

## Build and verification

Windows x64 with .NET 10 SDK. The framework-dependent executable needs .NET 10 Desktop and ASP.NET Core runtimes on the PC. FFmpeg, ffprobe and yt-dlp are optional executables on PATH or next to the player. They enable conversion, thumbnail extraction, video metadata and page links. Use a recent FFmpeg build with libx264, HLS, `-readrate_initial_burst`, `-readrate_catchup` and the scale filter's `reset_sar` option for Weak Wi-Fi.

For screen sharing, check `ffmpeg -hide_banner -h filter=gfxcapture` for `hwnd`, `hmonitor` and `dup_frames`. Repeating frames keeps the live stream running while a window is static. A separate compatible [Windows FFmpeg build](https://ffmpeg.org/download.html#build-windows) can be supplied with `./publish.ps1 -ScreenEncoderPath 'C:\path\to\ffmpeg.exe'`. The script copies it beside the player as `ffmpeg-screen.exe`, used only for screen sharing. Keep that file with the app.

```powershell
dotnet build Vesper.slnx -c Release -warnaserror
dotnet test Vesper.slnx -c Release
./publish.ps1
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

Setting `VESPER_SCREEN_FFMPEG` enables an audio test that sends generated stereo tones through the screen encoder and decodes the resulting AAC from MPEG-TS in memory. It checks gain and limiting without using any sound devices. To read a DLNA TV's volume and mute state without starting or interrupting playback, run `dotnet run -c Release --project tests/ReceiverCheck -- dlna <receiver-ip> --audio`.

The optional Windows capture check opens its own small test window. It sends only that window through the local media server to an FFmpeg decoder on loopback. Use a compatible FFmpeg on PATH or put `ffmpeg-screen.exe` next to the test executable. The test checks decoded colors, motion, frame cadence, audio samples and timestamp drift. The timing starts when WPF requests a color change and ends when the decoder returns the changed pixels. The TV can add its own delay. The sound checks capture only the silent test process tree. Use `--pattern` alone to open a three-minute test clock for manual selection in the player.

```powershell
dotnet run -c Release --project tests/CaptureCheck -- --static
dotnet run -c Release --project tests/CaptureCheck -- --long --app-sound --close
dotnet run -c Release --project tests/CaptureCheck -- --cast --app-sound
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

The local fixture in `artifacts/films` comes from [Wikimedia Commons’ public-domain edition of Nosferatu](https://commons.wikimedia.org/wiki/File%3ANosferatu_%281922%2C_English_titles_1947%29.webm). F. W. Murnau directed the 1922 film. This 1:24:20 edition has English intertitles from 1947 and no soundtrack. The downloaded WebM matches the source SHA-1 `4d78cee99f7e9b1576e4d72bd28af58875251e12`. The MP4 uses H.264 and a silent AAC track to exercise both decoders. Neither file is part of the executable.

The following checks run on loopback. The movie check compares frame hashes after four seeks, decodes the entire movie through the local media server, resumes after the one-hour mark, and decodes the final 405 seconds over DLNA and 135 seconds over Cast HLS. Each path includes 45 seconds of paced delivery after the initial burst. The check leaves the physical TV alone.

```powershell
dotnet run -c Release --project tests/StreamingBench -- --movie artifacts/films/Nosferatu-1922.mp4
dotnet run -c Release --project tests/StreamingBench -- --progressive artifacts/films/Nosferatu-1922.mp4
```

`tests/ReceiverCheck` is a developer diagnostic for live hardware. Running it with just `dlna` or `cast` lists receivers. Passing a local IP and a short clip path as additional arguments starts playback on that device and may interrupt an existing session. The helper is separate from the desktop app and may trigger its own firewall prompt.

For long sessions use the desktop app's [one-shot playback trace](docs/Hisense-streaming.md#monitor-one-session) and `tests/Watch-Playback.ps1`. The watcher reads the log locally without sending extra commands to the TV.
