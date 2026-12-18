# Vesper on the Hisense 50A72NQ

## Live screen sharing

The DLNA capture path sends a continuous MPEG transport stream from FFmpeg directly into the HTTP server. The first client waits for the program tables and a random-access video packet. New clients join at the latest such point. Vesper retains a bounded ring in memory and skips stale packets when a client falls behind. The server flushes each batch of complete packets to the receiver. This removes the old one-second file publication delay. The TV can still buffer the HTTP response internally.

On this PC the encoder takes D3D11 frames from Windows Graphics Capture. It uses [NVENC's ultra-low-latency tuning](https://docs.nvidia.com/video-technologies/video-codec-sdk/13.0/nvenc-video-encoder-api-prog-guide/index.html) with no B-frames or lookahead. Both hardware and software paths target 1920 × 1080 at 60 fps, request an independent frame every 15 frames and send a 48 kHz stereo AAC track. When sound is off, the audio track is silent. Cast uses a separate 30 fps HLS profile.

### Measuring latency

On 17 December 2026 the test PC ran the same WPF test window and local FFmpeg decoder with optional app sound enabled. The test process produced no audible sound. Color changes were requested at varying intervals to avoid synchronizing with segment boundaries. The test measured time to the first decoded pixels with the requested color. This includes Windows rendering, capture, encoding, local HTTP delivery and decoding. It excludes the Wi-Fi link to the TV, audio output and the TV's own player and panel.

| Loopback measurement | Previous segmented DLNA | Continuous DLNA |
|---|---:|---:|
| Video | 1080p30 | 1080p60 |
| First decoded frame from startup | 1,491 ms | 395 ms |
| Median time from WPF change to decoded color | 590 ms | 60 ms |
| Observed range | 286–788 ms | 42–74 ms |
| Color transitions sampled | 7 | 81 |
| Length of run | 8 s | 45 s |

The continuous-stream run decoded 2,700 frames and 2,160,000 stereo sample frames. The timestamp ranges for both tracks matched within the precision of the report. The largest observed gap between returned video frames was 22 ms. A repeated picture can count as a frame, so the test also checks a moving patch in the source window. Decoder output frequency and the visible refresh rate of a particular display can differ.

Run `dotnet run -c Release --project tests/CaptureCheck -- --long --app-sound --close` to repeat the local check. The separate `--pattern` option opens a clock for comparing the PC and TV. A phone video showing both clocks at once can measure the extra TV delay. A one-second DLNA playhead cannot resolve differences of tens of milliseconds.

## Choose a stream

- Start with **Direct play** on a reliable network. Video and audio stay at their original quality. Large files can start without a full read or conversion. The player moves a compatible trailing MP4 index to the front of the HTTP response and supports byte-range seeks. See [FFmpeg on MP4 indexes](https://ffmpeg.org/ffmpeg-formats.html#Fragmentation) and [HTTP partial responses](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.3.7).
- If the connection can't keep up with a 4K SDR file, choose **Adaptive 4K** on an NVIDIA PC. The encoder prepares three synchronized HEVC streams, all at source resolution up to 3840 × 2160. It can start sending after two complete two-second segments. The PC keeps preparing up to two minutes ahead. The receiver gets one continuous transport stream. Each new GET starts at a 2 Mbps video target and can increase to 4.5 or 10 Mbps. The targets exclude audio and packet overhead.
- For a much weaker connection, **Weak Wi-Fi** reduces resolution to 480p or lower. Resume uses the PC to start a new stream at the saved point. The PC prepares up to six minutes ahead for DLNA and 90 seconds for Cast. See [FFmpeg's read rate controls](https://ffmpeg.org/ffmpeg.html#Advanced-options) and [segment publishing](https://ffmpeg.org/ffmpeg-formats.html#hls-2).
- For a receiver that needs a known file size or for frequent seeking, **Smaller MP4** trades a longer initial conversion for a lower bitrate and normal byte ranges.

A PC can prepare several minutes of a movie, yet the TV can still run out of video. The TV decides how much to download and retain. Local network access, a 5 GHz connection and a fast SSD each leave open the possibility of long interruptions between the two devices.

## Why this TV needed a change

The 50A72NQ occasionally sent a non-UTF-8 Cookie in a valid media GET. Kestrel rejected that request before the routing code ran. The DLNA listener uses [a header value encoding selector](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.server.kestrel.core.kestrelserveroptions.requestheaderencodingselector) to read just this field as Latin-1. The application ignores its value. The receiver address, randomized URL and range checks are unchanged. The regression test sends synthetic non-UTF-8 values to confirm that unknown paths and invalid unrelated fields still fail.

The PC now requests [Windows audio/video priority](https://learn.microsoft.com/en-us/windows/win32/api/qos2/nf-qos2-qosaddsockettoflow) once per authorized media socket on a background task. The flow ends when the connection closes. A return code of zero means Windows accepted it. The access point decides how to handle the packets. No router, desktop Wi-Fi or firewall settings need to change.

For Adaptive 4K, a small write queue lets the app change compression before committing many seconds of video to a slow link. A new rate takes effect only at a common keyframe after all versions of that segment are on disk. A sustained margin for three segments allows an increase. A slow or lossy transfer can lower the target in one step. The estimator excludes retransmitted bytes and discounts time spent waiting for the TV's receive window. The encoder keeps timestamps aligned, and the server maintains independent [transport packet continuity counters](https://www.itu.int/rec/T-REC-H.222.0/en) for each packet identifier.

### Wireless 4K comparison

The same 50A72NQ and PC played a 3840 × 2160, 29.97 fps VP9 and Opus WebM with an average bitrate of 16.32 Mbps. The first run before the changes reached 0:58 after 246 seconds, including a deliberate pause of about 43 seconds. The socket reported 154 timeout episodes and 7.71 MB of retransmissions.

| Three-minute test | Time between first and last positive TV reports | TV clock advanced | Observed stalls of five seconds or longer |
|---|---:|---:|---:|
| Adaptive 4K | 174.22 s | 174 s | 0 |
| Direct play | 177.80 s | 178 s | 0 |

Both runs reported video priority accepted. Direct play retransmitted 20,272 bytes in approximately 414 MB, and one status request timed out. Wi-Fi conditions can change between runs. This comparison does not isolate the effect of traffic priority. The TV clock cannot establish that every frame appeared.

### Full 4K run on the 50A72NQ

On 17 December 2026 the published desktop player sent the saved [Black Forest video](https://www.youtube.com/watch?v=xOvu3VaAXPA) to the native Hisense DLNA renderer. Direct play delivered the original VP9 and Opus tracks over Wi-Fi. The player received the first positive clock at 5.243 seconds, reached 21:53 and then observed two STOPPED reports. The local trace is `dist/playback-20261217-170528762.csv`.

| Measurement | Result |
|---|---:|
| File bytes served in a single GET | 2,679,250,586 |
| Positive playback reports | 1,305 |
| Missed status checks | 0 |
| Repeated clock stalls lasting at least five seconds | 0 |
| Reconnects or backward clock changes | 0 |
| Longest gap between positive reports | 4.388 s |
| Longest interval with repeated identical timestamps | 1.239 s |

This run covers the whole 21:53 clip. It includes a one-second interval near 15:58 with approximately 42 Mbps of source data. The result is evidence for this file, receiver and connection. The app cannot detect every dropped frame or guarantee performance under different radio conditions.

The [README chart](images/wireless-4k.svg) uses 129 complete ten-second intervals from the PC's TCP sender. For each interval, the change in `tcp_sent_bytes` is multiplied by eight and divided by elapsed seconds and one million. The plotted rates span 10.11 to 34.09 Mbps. The clock on this chart starts at the first available socket sample, roughly two seconds after launch. The final partial interval is omitted. Transfers can finish ahead of the TV clock. These rates describe data sent by the PC, including retransmissions. They cannot tell us the size of the TV's buffer.

### Partial run with a feature-length 4K file

On 17 December 2026 a second trace covered part of an 87 minute 26.6 second MP4. FFprobe reported 3840 × 2160 HEVC at 25 fps, AAC audio and 23.73 Mbps average bitrate. The file was 15,562,142,334 bytes. The local trace `playback-20261217-184607824.csv` recorded one GET from byte zero for that length.

The last reported playback position was **23:09**. The [trace watcher](../tests/Watch-Playback.ps1) found 717 playing reports, 73 missed reports, a longest gap of 21.182 seconds and no repeated clock lasting five seconds or more. Stalls could have occurred during the gaps. The trace ended before the film did. A continuous hour on the physical TV remains to be verified.

For a repeat run, use an authorized 4K movie longer than an hour, record the playback mode and [start a new trace](#monitor-one-session). Check at least an hour of actual playback from the start, excluding pauses and seeks. Save the last clock, missed reports, gaps, reconnects and any visible or audible interruptions alongside the result. The original source files and raw traces are outside Git.

### Transport format negotiation

[Hisense's specifications](https://it.hisense.com/prodotti/tv/tv-qled/TV-SET-50A72NQ-HSN/p/000000000020013327) list TS as a playback format. That alone doesn't tell a PC which HTTP type the remote player accepts. The [UPnP ConnectionManager specification, pages 12–13](https://openconnectivity.org/wp-content/uploads/2015/11/UPnP-av-ConnectionManager-v1-Service-20020625.pdf#page=12) describes matching the receiver's transport and content format. [Jellyfin's DLNA implementation](https://github.com/jellyfin/jellyfin-plugin-dlna/blob/master/src/Jellyfin.Plugin.Dlna/Profiles/Xml/LG%20Smart%20TV.xml#L79-L86) illustrates why the same TS container can require different MIME types on different TVs.

The tested 50A72NQ advertised `http-get:*:video/mp2ts:*` without the usual `video/mp2t`. A previous attempt received a Play acknowledgement but zero requests for the stream. The player now checks the selected renderer's own ConnectionManager when serving local transport streams, with a 1.5-second limit. It uses the same MIME type in DIDL-Lite metadata and HTTP responses. The standard type wins if both are offered. If no useful reply arrives, the tested VIDAA control path uses the alternate spelling. A direct MP4 skips this lookup. Google Cast HLS segments keep their normal MIME type.

During the next hardware test the TV requested the stream and its playback clock advanced. The connection also changed between tests, so a single successful start cannot isolate the effect of the format change.

On the 90-second setting, consecutive gaps of roughly 80 seconds in new data delivery exhausted the playable video at 18:45 and 19:58 in the test movie. The socket recovered both times. The six-minute head start gives a receiver that reads ahead more chances to fill its buffer between gaps. This does not delay the first segment or require the entire file to be converted.

## Read the evidence

| Observation | Interpretation |
|---|---|
| Play acknowledged, no video bytes | A play command can succeed before the TV requests a video. Check format negotiation, the access prompt and the network path. |
| Video sent, playback time stays at zero | The TV may still be starting. The player waits for progress before showing confirmed playback. |
| Missing playback report | The control request timed out or failed. The media connection can still be healthy. |
| Repeated positive position while the TV says it is playing | At least three matching reports spanning five seconds trigger a stall indication. A deliberate pause clears the timer. |
| Rising retransmissions and congestion time, no new data | Transport delivery is impaired. This cannot identify the exact radio, router, driver or TV component at fault. |
| Rising receiver-limited time | The receiver is limiting the send window. It may have buffered enough or be paused. |
| Rising sender-limited time | The PC has no new data to send. This is expected between segments during paced encoding. |

In a subsequent test, the TV kept playing for nearly four minutes after the media socket vanished at the end of a two-minute retry window. On Windows the player now requests up to ten minutes of retries on individual DLNA sockets and adjusts the initial handshake retry parameters where supported. These [socket options](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-tcp-socket-options) and [handshake hints](https://learn.microsoft.com/en-us/windows/win32/winsock/sio-tcp-initial-rto) cannot prevent the TV from closing a connection. Stop remains available. The app leaves system and firewall settings alone.

After a broken transfer the player lets the TV use its cached video. If the playhead then stays frozen for ten seconds, it checks that the same URL is still playing at that exact point. A pause, a different track or a missing position prevents recovery. A fixed-length file gets one request to seek to the same position. For continuous TS, the app verifies that the TV hasn't already reconnected and requests Stop. Only after the TV acknowledges Stop can a new stream start at the last confirmed position. A failed recovery may require a manual stop and resume.

For recurring stalls even with a small copy, compare the same file and position with the TV temporarily on Ethernet. Keep the PC, playback mode and selected file unchanged. The [VIDAA troubleshooting guide, pages 102–103](https://www.hisense.com.my/wp-content/uploads/2025/08/A-91730_9618VIDAA_U85_eng_2024.07%E5%AE%8C%E6%95%B4%E6%9F%A5%E7%9C%8B%E7%89%88-1.pdf#page=102) covers interference, access point placement and a wired connection.

## Monitor one session

Playback logging is off by default. Place an empty marker next to the executable you launched before pressing Play. The example uses a developer build in `dist`. For the [fresh clone build](Handoff.md#build-the-current-app), replace `dist` in both commands with the corresponding payload directory.

```powershell
New-Item -ItemType File -Path dist/monitor-next-playback
```

The app consumes the marker once and writes a timestamped CSV in `dist`. It omits file names, URLs, network addresses and content. To follow the current trace in PowerShell, run the following after playback starts.

```powershell
$trace = Get-ChildItem dist/playback-*.csv | Sort-Object Name | Select-Object -Last 1
./tests/Watch-Playback.ps1 -Path $trace.FullName -Follow
```

Omit `-Follow` for a summary. Each `StreamStart` row records the offset used to convert the TV's new clock to movie time. Older traces without these rows can take `-OffsetSeconds 274` for a Weak Wi-Fi resume at 4:34. Direct play already reports movie time. `-StopOnStall` exits the watcher when it detects a stall. The watcher never controls the TV.

Each `Transfer` row samples the newest media GET independently of control requests. `NoReport` marks a failed status request. Disk bytes can include repeated reads after seeking. TCP counters are per connection, can include retransmissions and reset with a new connection. See [Microsoft's TCP_INFO_v1 reference](https://learn.microsoft.com/en-us/windows/win32/api/mstcpip/ns-mstcpip-tcp_info_v1). A positive clock is a useful indicator of progress. Short hitches, frame drops and problems during missing reports can escape detection.

The `video_qos_result` column records Windows' response to the priority request. A blank indicates no result yet or unsupported telemetry. The `video_kbps` column is the current Adaptive 4K target, which can run ahead of the frames displayed on the TV. Direct play leaves this column empty. Compare the longest gap between reports with the longest repeated clock to distinguish incomplete observations from a TV reporting a stationary position.
