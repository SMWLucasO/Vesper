# Working on Vesper

Start with the [maintainer handoff](docs/Handoff.md) when resuming on a new PC or in a fresh Codex session. It includes a tested clean build, the reference setup, the last hardware results and the next checks. Check `git status --short --branch` and recent commits first. The handoff describes a particular revision. Use the current code, workflows and release history for anything that has changed.

## What matters

Vesper is a Windows x64 WPF app for sending a local movie, a window or a desktop to a TV without a TV browser. The primary test receiver is the Hisense 50A72NQ over native DLNA on 5 GHz Wi-Fi. Google Cast is a separate receiver path.

- Preserve original media quality and fast startup for large files. Keep memory bounded, support 64-bit seeks and measure playback on the receiver. An encoder's fps, a successful Play call and a moving local preview each tell you something different.
- For live sharing, prioritize low latency, continuous playback and 48 kHz stereo. DLNA targets 1080p60. Cast uses 30 fps HLS. Keep the two delivery paths distinct.
- **Extend** should behave like an independent screen. A physical monitor may be serving another computer. Reuse an existing virtual display, validate its identity, and release only an output attached by the current session. Avoid global display changes and waking physical panels.
- Audio starts off. **Share screen audio** follows eligible apps on the extended display across players, browsers and games. Keep other displays, system alerts and microphones out of that stream. Never fall back to whole-PC capture for Extend. Preserve user-selected audio devices and restore temporary routes.
- Keep the preview resizable, legible from a distance and usable for clicks and dragging. Preserve input bounds and disconnect checks. Ordinary monitor previews are view-only.
- Keep the existing Dusk artwork, typography and native controls consistent with the [design sheets](docs/design/README.md) and [style guide](docs/design/Style.md). Inspect actual WPF renders at compact, default and wide sizes for UI changes.

## How to work

Use the [code map and test commands](docs/Development.md). Keep WPF orchestration in `src/Vesper`, session and capture logic in `Vesper.Player`, delivery in `Vesper.Server`, and receiver protocols in `Vesper.Dlna` and `Vesper.Cast`. Shared receiver contracts live in `Vesper.Core`.

- Follow the existing C# conventions. Keep native interop behind small, testable interfaces. Give background work a clear owner, cancellation path and cleanup on failure or disconnect.
- For parallel work requested by the maintainer, keep the team to four agents or fewer. UI, media performance and integration are useful areas to split. Give each change an owner and verify the combined result.
- Add a regression test for behavior changes. For full verification, follow [Windows CI](.github/workflows/ci.yml), including the media fixture, warnings-as-errors build, formatting, loopback and UI checks. Record any skipped hardware checks separately.
- Use synthetic media and simulated receivers for routine tests. A real share can interrupt the TV or expose a desktop and audio. Confirm the current target and scope before live tests. Earlier hardware tests are historical context.
- Keep receiver addresses, browser data, recordings, local logs, test films, credentials and generated binaries out of this public repo. Preserve per-receiver HTTP access checks and the narrow Hisense compatibility exceptions.
- A push to `main` runs CI. A version tag can publish an installer. Follow the [release guide](docs/Release.md) for a requested release. Keep signing approvals and credentials outside the repository.

Update the handoff when setup, measured results or outstanding work changes. Capture decisions and reproducible evidence, leaving private conversations out.
