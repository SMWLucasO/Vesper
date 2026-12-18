# Playing videos with Vesper

[Vesper](../README.md) · [Build and verification](Development.md) · [Hisense test results](Hisense-streaming.md)

## Play a file

1. Put the receiver and PC on the same trusted home network. On the [Hisense 50A72NQ](https://be.hisense.com/producten/televisies/hi-qled-tv/TV-SET-50A72NQ-HSN/p/000000000020013327), turn on **Content Sharing** (**Content delen**). Look in **Settings → Connection → Mobile Device Connection**. The [VIDAA manual](https://www.hisense.com.my/wp-content/uploads/2025/08/A-91730_9618VIDAA_U85_eng_2024.07%E5%AE%8C%E6%95%B4%E6%9F%A5%E7%9C%8B%E7%89%88-1.pdf#page=50) describes this setting. The menu can vary by firmware.
2. Open **Vesper** from Start. Drop a video into the window, use **Open file**, or drag a video onto the executable in Explorer.
3. Choose your TV under **Cast to**. Keep **Direct play** selected and press **Play on TV**. Accept any playback prompt on the TV. You can minimize the app. Keep the PC connected and the player running.
4. Use **Space** to pause or resume, **Esc** to stop and the timeline to seek. When the timeline has keyboard focus, the arrow keys skip 10 seconds. Device support varies.
5. After stopping or losing the connection, leave the same file open. **Resume from…** uses the last time reported by the receiver. **Start over** plays from the beginning. You can change receiver or playback mode before resuming. Opening another video, finishing the movie or closing the app clears the bookmark. With a local file open and playback idle, **Ctrl+G** lets you enter a position such as `4:34` or `1:02:13`. Enter `0:00` to clear it.

On the **50A72NQ**, start with **Direct play** for the original soundtrack and picture. If the connection can't sustain the bitrate, use **Adaptive 4K** on an NVIDIA PC for 4K SDR video. The [Hisense playback notes](Hisense-streaming.md) explain receiver tests, status indicators and Wi-Fi measurements.

## Adjust sound

Select your Hisense's **DLNA** entry and choose **Sound** or press **Ctrl+M**. You can do this before playback or while watching. Press **Esc** to close the panel.

- **TV volume** and **Mute** control the television itself. These settings can carry over to other things you watch. Opening the panel reads the TV's current settings without changing them. Reopen it after using the remote to refresh the reading. If the receiver doesn't offer these controls, use the remote.
- **PC stream boost** appears when sharing a screen or window with audio enabled. If the TV volume is comfortable for movies but the shared app is quiet, start at **+6 dB** and adjust while listening. The boost applies only to the shared audio and leaves Windows volume unchanged. A new selection starts at **0 dB**. A stereo limiter protects loud peaks when boost is on.

## Extend your desktop

Press **Ctrl+S → Extend**. Both routes give you desktop space where you can drag windows or move the active app with **Win+Shift+Left/Right**. Open **Display settings** to arrange the TV relative to your physical screens.

### Watch the other screen on your PC

A small **Preview** window opens when Vesper starts sharing an extended desktop or finishes extending a new Windows wireless connection. It shows the screen and pointer on this PC, so you can move a window onto a TV in another room. The TV can be behind the preview. The image comes from Windows and cannot confirm the TV has displayed a frame.

Drag the title bar to move it and use the edges to resize it. The preview stays on top even when you minimize Vesper. **×** or **Esc** in the preview closes just that window. To reopen it, use **Preview** next to **Stop sharing** for a Vesper stream, or **Ctrl+S → Extend → Show preview** for an existing Windows wireless connection. The preview closes if its display disconnects or changes identity.

### Windows wireless display

1. Turn on Wi-Fi. On your TV, open **Screen Sharing** or its Miracast input. This can be separate from DLNA Content Sharing.
2. Choose **Open Windows Cast** (or press **Win+K**) and select the TV in Windows. Approve the connection on the TV if prompted. Windows may start by duplicating your current desktop and routing PC sound to the TV.
3. Return to the **Extend** tab. If the screen is mirrored, choose **Extend desktop**. Windows applies its Extend layout for all connected displays. If Vesper cannot identify the wireless display, press **Win+P → Extend** or choose the specific screen in **Display settings**.
4. Windows controls this connection and its audio. Closing Vesper leaves it running. To stop, press **Win+K** and disconnect the display.

### DLNA and Google Cast

Use this route if the TV appears in Vesper but not in Windows Cast, or you want Vesper's audio switch and stream controls.

1. Select **Use DLNA or Google Cast**. This route needs the optional [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver). Its Virtual Driver Control app installs a Windows display adapter that can add a screen without a monitor cable. Review the project's setup and graphics driver update instructions first. Installation requires administrator permission and may rearrange your desktop. Vesper does not install drivers or change Windows trust settings.
2. Configure one virtual screen, keep a physical monitor as your main display and choose **Refresh** in Vesper. For several virtual screens, extend the intended one in Windows and select its number under **Entire screen**.
3. Choose **Select extended screen**. Pick the receiver in Vesper, optionally enable **Include PC audio**, then choose **Start sharing**. Everything on that display is visible to the receiver. The stream uses the same encoder and receiver limits as regular screen sharing.
4. A disconnected virtual display is attached to the right of your desktop when possible. Vesper requests 1080p at 60 Hz and removes the display it attached when you stop sharing. A virtual display that was already extended stays active. If Windows cannot attach it automatically, use **Display settings** to extend that screen and retry.

## Share a screen or window

1. Select **Screen or app** (**Ctrl+S**). Choose **Entire screen** to send one display, or **App window** to share a single window. Display numbers, resolution and placement help identify the right screen. Use **Refresh** after opening a new app or connecting another display.
2. Sound starts off. **Include app audio** captures playback from that process and its children, which can include other tabs or windows. **Include PC audio** includes other apps and notifications. Neither option uses the microphone. [Windows process loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) requires Windows 11 or a compatible build.
3. Confirm the source and check the receiver under **Cast to**. Capture starts only when you press **Start sharing**. Keep the shared window open and restored. You can put it in fullscreen after starting. If an exclusive fullscreen game minimizes when switching apps, select the entire display and then return to the game. Everything visible on that display will be shared. Protected content can appear black.
4. While sharing an entire screen, use **Preview** beside **Stop sharing** to check it locally. A single-app share never previews the rest of the screen. Choose **Stop sharing** or press **Esc** in the main window. The receiver can show already buffered frames for a few more seconds.

For the lowest delay on the Hisense, choose its **DLNA** entry. Vesper fits the picture into 1920 × 1080 at a target of **60 fps** and sends a continuous H.264 stream with 48 kHz stereo AAC. Google Cast uses a 30 fps HLS stream for compatibility. Vesper tries NVIDIA hardware encoding first and can fall back to software. The activity panel reports the encoder's average fps and local send rate. A TV can buffer additional video before displaying it. For movies saved on the PC, **Direct play** preserves the original picture and audio and allows seeking.

Sharing uses [FFmpeg's Windows Graphics Capture source](https://ffmpeg.org/ffmpeg-filters.html#gfxcapture) with an explicit window or monitor handle. Window titles stay in the picker. Live DLNA uses an in-memory buffer with a 500 ms read limit and a new keyframe every quarter second. A new connection joins at the most recent keyframe. Cast uses a rolling set of temporary files removed when sharing ends normally. An unexpected exit can leave a few seconds of Cast video and any enabled audio in the temp folder. Both use the same receiver address restrictions and temporary URL as movie playback. Use a trusted network.

## Choose the playback mode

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

## YouTube in the highest available quality

Paste a YouTube watch or share link. **Highest quality** selects [yt-dlp's best video and audio](https://github.com/yt-dlp/yt-dlp#format-selection) with no 1080p cap. FFmpeg combines the tracks without re-encoding. The actual resolution depends on what the publisher made available and which formats yt-dlp can access. The TV needs to support the selected codecs. The Windows installer includes yt-dlp, FFmpeg and the Node.js runtime for YouTube extraction.

When ffprobe is installed, the player shows the resolution, size and average bitrate of the downloaded file during playback. For repeat viewing, open a saved file with **Direct play**. The app streams its original video and audio on the local network. At 4K, check that the network can sustain more than the displayed average bitrate. **Weak Wi-Fi** reduces resolution and is unsuitable for a full-quality test.

## Large files and troubleshooting

- **Slow playback.** Direct play leaves the original audio and video intact. The size of a movie mainly affects how long the transfer lasts. The connection must sustain the bitrate, including peaks. The Mbps figure under the video is the file average. Use Ethernet or strong 5 GHz Wi-Fi and avoid saturating the network. A PC and TV on the same Wi-Fi may share airtime for both hops. The TV decides how much data to request ahead of playback.
- **Unstable Wi-Fi.** The app flags repeated timeouts with substantial retransmissions. On DLNA, try **Direct play → Adaptive 4K**. The same option is available under **Highest quality** for YouTube pages after pasting a link. Both link modes download first. For a very weak signal, **Weak Wi-Fi** drops to 480p. A long enough interruption can exhaust the TV's buffer in any mode.
- **Waiting for TV** means the player is still waiting for a video transfer. **Loading video** means playback hasn't been confirmed. **TV status unavailable** means the status check failed and the picture may still be moving. **Playback stalled** means the TV reported the same positive position repeatedly for at least five seconds while claiming to play.
- **No TV listed.** Turn on the TV, check Content Sharing, then select **Rescan**. Avoid guest networks with device isolation. Use **Add by IP** with the address in the receiver’s network settings if multicast is unavailable. The app searches for DLNA renderers and Google Cast video receivers on IPv4, and checks its last saved DLNA address directly. The Hisense may identify itself as **Living Room TV**. A Chromecast may need internet access to start its default receiver.
- **No file request reaches the PC.** Check [Windows Firewall](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/rules) for the executable you launched and the active network profile. Windows can ask separately about the renamed Vesper executable. A public profile can be more restrictive. Use only a trusted home network. A rule can be scoped to this program, inbound TCP and the receiver’s IP. Keep the firewall enabled. An earlier explicit block rule may override an allow rule. The app never edits firewall rules.
- **Unsupported format or no audio.** Try the other receiver first. [Google Cast codec support](https://developers.google.com/cast/docs/media) depends on the device. Click **Direct play** to switch to **Compatible MP4**. FFmpeg prepares a temporary H.264 video at up to 1080p and 30 fps with stereo AAC when audio is present. This re-encodes before playing, needs space on the PC and can take minutes or longer. It uses the first video and audio tracks. HDR, multi-channel audio and subtitles are not preserved by conversion. The original stays untouched.
- **Seeking or status unavailable.** Some receivers do not report position, duration or changes made by the TV remote. The byte counter shows video read into the local server's send queue, including repeated reads after a seek. It does not measure the TV’s buffer. The diagnostic helper reports separate Windows [TCP socket counters](https://learn.microsoft.com/en-us/windows/win32/api/mstcpip/ns-mstcpip-tcp_info_v0) while a media connection is active.
