<h1 align="center">
  <img src="docs/images/vesper-banner.png" alt="Vesper" width="100%">
</h1>

<p align="center">
  <strong>Play a movie from your PC on your TV, or share just one window.</strong><br>
  A Windows desktop app for Hisense VIDAA, DLNA and Google Cast.
</p>

<p align="center">
  <a href="https://github.com/SMWLucasO/Vesper/releases/latest"><strong>Download for Windows</strong></a> &nbsp;·&nbsp;
  <a href="#get-started">Get started</a> &nbsp;·&nbsp;
  <a href="#screen-sharing">Screen sharing</a> &nbsp;·&nbsp;
  <a href="#4k-over-wi-fi">4K over Wi-Fi</a> &nbsp;·&nbsp;
  <a href="docs/Playback.md#large-files-and-troubleshooting">Troubleshooting</a> &nbsp;·&nbsp;
  <a href="#design-gallery">Design gallery</a>
</p>

[![Vesper on Windows with a 34 GB movie selected, two receivers and the Play on TV button](docs/images/movie.png)](docs/images/movie.png)

## Get started

**[Download the latest Windows installer](https://github.com/SMWLucasO/Vesper/releases/latest)** and run the `.exe` under **Assets**. Open **Vesper** from Start. Setup installs for your account and includes .NET, FFmpeg, FFprobe, yt-dlp and Node.js. You can install offline.

Requires Windows 11 or Windows 10 version 2004 or later on x64. The v1 installer is unsigned. See the [Code signing policy](docs/Code-signing.md). Each release includes a [SHA-256 checksum](docs/Release.md#verify-a-download).

1. **Connect the TV and PC** to the same trusted home network. On Hisense VIDAA, enable **Content Sharing** under **Settings → Connection → Mobile Device Connection**. Menu names vary by model.
2. **Drop a movie into Vesper.** Select your TV under **Cast to** and leave **Direct play** selected. If you see both your Hisense and a Chromecast, try the Hisense DLNA entry first.
3. **Choose Play on TV.** The TV requests the data it needs while the file stays on your PC. Keep Vesper running. You can minimize it, pause with <kbd>Space</kbd> or stop with <kbd>Esc</kbd>.

Direct play sends the original picture and soundtrack. It works without FFmpeg when the TV supports the file. For a long movie, leave the file selected after stopping and choose **Resume from…** when you're ready.

## Screen sharing

<p align="center">
  <a href="docs/images/picker.png"><img src="docs/images/picker.png" width="38%" alt="Choose a display or an app window and opt in to sharing sound"></a>
  <a href="docs/images/live.png"><img src="docs/images/live.png" width="58%" alt="Live display sharing with encoder frame rate and a send-rate graph"></a>
</p>

Press <kbd>Ctrl</kbd> + <kbd>S</kbd> and pick **Entire screen** or **App window**. Choose whether to include sound, then select **Start sharing**. Vesper targets **1080p at 60 fps** over DLNA and **30 fps** on Google Cast. The receiver can add its own delay.

- **Sound starts off.** Display audio includes notifications. App audio can include other windows of the same app. Neither uses the microphone.
- **Quiet dialogue?** Press <kbd>Ctrl</kbd> + <kbd>M</kbd> to adjust a supported TV's own volume or mute. During a share with sound, try **+6 dB** of PC stream boost. Windows volume stays unchanged.

The installer includes the screen encoder. Sharing audio requires Windows 11 or a compatible build.

**Want a second desktop?** In builds after v1, press <kbd>Ctrl</kbd> + <kbd>S</kbd> and choose [Extend](docs/Playback.md#extend-your-desktop). Connect a compatible wireless display directly through Windows, or stream a separate virtual display through Vesper to a DLNA or Google Cast TV. The latter requires an optional display driver. In the [live preview](docs/Playback.md#watch-the-other-screen-on-your-pc), click and drag to control the extended desktop even if the TV is in another room. Turn on **Share screen audio** to hear apps from that desktop while PC notifications stay local. On Windows 11, [TV-only audio with VB-CABLE](docs/Playback.md#keep-pc-notifications-off-the-tv) can also keep those apps out of your headset.

## 4K over Wi-Fi

A Hisense 50A72NQ played this [4K test clip](https://www.youtube.com/watch?v=xOvu3VaAXPA) over Wi-Fi using its own DLNA player. Vesper served the original VP9 video and Opus audio in a single request.

[![One Hisense test ran for 21 minutes 53 seconds, transferred 2.68 GB and showed no playback clock stalls of five seconds or longer. The PC send rate varied from 10 to 34 Mbps over ten-second intervals.](docs/images/wireless-4k.svg)](docs/Hisense-streaming.md#full-4k-run-on-the-50a72nq)

Across 1,305 position reports, the TV's playback clock never stalled for five seconds. Those readings can't rule out brief stutters or dropped frames. [See the measurements and test conditions.](docs/Hisense-streaming.md#full-4k-run-on-the-50a72nq)

## Choose a playback mode

| If you want to… | Choose |
| --- | --- |
| Keep the original video, HDR and surround audio | **Direct play** on a receiver that supports the codecs |
| Keep up to 4K resolution as Wi-Fi speed changes | **Adaptive 4K** with a DLNA TV and compatible NVIDIA GPU. It adjusts HEVC compression while playing. |
| Get through a very slow connection | **Weak Wi-Fi** for a stream up to 480p |
| Convert a file the TV won't play | **Compatible MP4** up to 1080p, or **Smaller MP4** up to 480p |
| Watch a supported public video link | **Paste link** with <kbd>Ctrl</kbd> + <kbd>V</kbd>. [YouTube playback](docs/Playback.md#youtube-in-the-highest-available-quality) uses yt-dlp and FFmpeg to download first. |

## Design gallery

The orange sun over the lake reappears in the play button, the seek bar and the little dot beside a live stream. These six studies show how the controls fit together. Select a sheet to see it at full size.

<p align="center">
  <a href="docs/design/01-library.png"><img src="docs/design/01-library.png" width="49%" alt="01 · Buttons, fields, switches, focus rings and icons"></a>
  <a href="docs/design/02-receivers.png"><img src="docs/design/02-receivers.png" width="49%" alt="02 · Sources, TV selection and the playback mode menu"></a>
</p>
<p align="center">
  <a href="docs/design/03-playback.png"><img src="docs/design/03-playback.png" width="49%" alt="03 · Movie controls, screen sharing, TV volume and PC boost"></a>
  <a href="docs/design/04-sharing.png"><img src="docs/design/04-sharing.png" width="49%" alt="04 · Display picker, app windows and audio scope"></a>
</p>
<p align="center">
  <a href="docs/design/05-dialogs.png"><img src="docs/design/05-dialogs.png" width="49%" alt="05 · Dialogs, help, shortcuts and feedback"></a>
  <a href="docs/design/06-states.png"><img src="docs/design/06-states.png" width="49%" alt="06 · Adaptive playback, unavailable controls and connection states"></a>
</p>

To try the controls offline, open `docs/design/index.html` in your local copy and choose **Try controls**. The gallery uses simulated data and leaves your TV alone.

<p align="center">
  <a href="docs/design/Style.md">Palette &amp; typography</a> &nbsp;·&nbsp;
  <a href="docs/design/README.md">Component index</a> &nbsp;·&nbsp;
  <a href="docs/design/Prompts.md">ImageGen prompts</a>
</p>

## Explore Vesper

- [Playback guide](docs/Playback.md) covers setup, seeking, audio, links and troubleshooting.
- [Picking up Vesper on a new PC](docs/Handoff.md) covers rebuilding from a fresh clone, restoring optional devices and resuming development.
- The [release guide](docs/Release.md) covers installation, upgrades and version tags.
- [Building and testing](docs/Development.md) describes the streaming pipeline, optional tools and local test suite.
- [Windows CI](https://github.com/SMWLucasO/Vesper/actions/workflows/ci.yml) includes test reports and native previews at three window sizes.
- [Hisense field notes](docs/Hisense-streaming.md) cover Wi-Fi performance, playback status and latency measurements.

<sub>The screenshots show the Windows app with sample devices and a fictional movie. [Artwork credits and prompts](docs/images/Artwork.md) · [Vesper icon and opening illustration](docs/Vesper-artwork.md)</sub>

## License and privacy

Vesper is available under the [MIT License](LICENSE). [Bundled tools](docs/Release.md#bundled-software) keep their own licenses. Read the [privacy policy](docs/Privacy.md) for what leaves your PC when you cast.
