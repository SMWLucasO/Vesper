# Vesper privacy policy

Vesper runs on your Windows PC. It does not require an account or send analytics, media or crash reports to the developer. SignPath is part of the release process and has no role in playback.

## On your network

Vesper sends local discovery requests and can contact the last receiver you used. Other devices on that network can see discovery traffic. Vesper saves the receiver type and address in `%LOCALAPPDATA%\Vesper\receiver.txt`. Close Vesper and delete that file to forget the receiver. Vesper keeps no playback history.

When you start playback, your receiver gets playback commands, media information and access to the stream. The local media server restricts requests to the selected receiver's address and a temporary URL. Local HTTP streams are unencrypted. Use a trusted network and check the receiver name before casting.

Screen sharing sends the selected display or window. A display can include notifications and private messages. Optional PC audio can include sounds from other apps. App audio can include other windows of that app. Press **Esc** to stop sharing.

The [Extend tab](Playback.md#extend-your-desktop) can also open Windows Cast. Windows manages that connection independently and can duplicate your current screen and send PC audio as soon as you connect. Vesper checks the local display layout while the tab is open. Disconnect a Windows wireless display with **Win+K**.

The optional desktop preview shows the selected display and pointer locally. It stays visible above other apps even when the main window is minimized. Vesper keeps the preview in memory without saving images or sending a second stream. Close it with **×** to hide it from people near your PC.

## Internet services

Opening a video link can contact the site, its media hosts and redirects. They can receive the URL, including any access tokens, and the connecting device's IP address. Vesper can use yt-dlp, Node.js and FFmpeg on the PC to fetch and prepare a temporary copy. Avoid sharing private links. The site's own privacy policy applies, including [Google's privacy policy](https://policies.google.com/privacy) for YouTube.

TVs and casting devices may connect to their manufacturers' services independently. Check your receiver's privacy settings and its manufacturer's policy, including [Google's device privacy information](https://support.google.com/googlenest/answer/7072285) for Chromecast.

## Diagnostics and support

The optional [playback trace](Hisense-streaming.md) writes timing and network performance counters to a local CSV file. You decide whether to share it. Remove personal details from screenshots or logs before posting them in [public GitHub issues](https://github.com/SMWLucasO/Vesper/issues). [GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) applies to downloads and issue reports.
