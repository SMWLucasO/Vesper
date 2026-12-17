# Vesper component studies

[Open the interactive gallery](index.html) · [Read the preselected palette and rules](Style.md) · [Review the exact ImageGen prompts](Prompts.md)

A small apricot disc connects the Vesper landscape to the transport button, the seek thumb and the active end of a control. The illustration stays on the left. The right pane keeps the controls in a stable position while a source changes, a receiver connects or a volume reading arrives.

These studies explore the desktop interface. Open the PNGs at full size to inspect the drawings. Each plate measures 1536 × 1024.

To try the controls, clone or download the repository, open `docs/design/index.html` locally and choose **Try controls**. Switch between the six studies with the navigation links. The gallery uses simulated data and works offline. Its controls leave files, windows, speakers and receivers alone.

[![Vesper source selection, receiving devices and playback modes](02-receivers.png)](02-receivers.png)

## Component index

| Plate | Components and variations | Native reference |
| --- | --- | --- |
| [01 · Controls](01-library.png) | Primary, secondary and quiet buttons across rest, hover, pressed, keyboard focus and disabled states. Input caret and selection, switch pair, tabs, active underline, slider, steppers, shortcut tooltip and outline symbols. | [Shared resources](../../src/Vesper/Themes/Dusk.xaml) |
| [02 · Sources and receivers](02-receivers.png) | Main window, caption keys, cover and large wordmark, drop target, open file, paste link and share actions. TV and Cast rows, address and protocol, checked selection, refresh, manual discovery and help. Mode trigger and five menu entries. Link quality, play, resume and start over. | [Main window](../../src/Vesper/Shell/MainWindow.xaml) · [Discovery](../../src/Vesper/Shell/MainWindow.Discovery.cs) |
| [03 · Playback and sound](03-playback.png) | File heading and metadata, timecodes, seek thumb, unavailable timeline, pause, resume, ten-second jumps and Stop. Live activity, sharing indicator, encoder and rate, transfer history, waiting line and Stop sharing. Sound flyout, device title, close, mute, unmute, TV volume and separate stream boost with step keys. | [Playback](../../src/Vesper/Shell/MainWindow.Playback.cs) · [Live measurements](../../src/Vesper/Shell/MainWindow.Readout.cs) · [Sound](../../src/Vesper/Shell/MainWindow.Sound.cs) |
| [04 · Screen and app sharing](04-sharing.png) | Screen and app tabs, refresh, nested selection list, monitor position, resolution, app identity, truncated title, check, scrollbar, empty list, disabled confirmation, PC or app sound scope, cancel, source summary and share action. | [Capture picker](../../src/Vesper/Sharing/CapturePicker.xaml) |
| [05 · Dialogs and feedback](05-dialogs.png) | Receiver IP, link and start time prompts with focused input, default action and cancel. Help tabs for TV setup, playback, screen sharing and shortcuts, instructional topic and keyboard rows. Scanning, no results, rescan, dismissible warning and close. | [Prompts](../../src/Vesper/Dialogs/Prompt.xaml) · [Setup and shortcuts](../../src/Vesper/Dialogs/SetupGuide.xaml) |
| [06 · Playback states](06-states.png) | Compact caption mark, film preview, source replacement, link summary, Sound plus gain, unavailable TV controls, prepared duration, adaptive target rate and disabled seeking. Distinct states for waiting, buffering, paused, stalled, unavailable status and unconfirmed playback. | [Source details](../../src/Vesper/Shell/MainWindow.xaml.cs) · [Playback reporting](../../src/Vesper/Shell/MainWindow.Playback.cs) |

[![Adaptive movie preview with six receiver states and a fallback sound panel](06-states.png)](06-states.png)

## Reading the drawings

- The numbered headers and fine lake drawings belong to the book. Keep them outside the application. The paper grain stays in the opening art.
- Read grouped samples independently. On plate 02 the closed mode trigger shows Direct play, while the separate expanded menu demonstrates a selected Adaptive 4K row. On plate 03 the three columns show two playback contexts and a floating control.
- Preserve the native vector wordmark, icons and [app icon source](../../src/Vesper/Assets/Swift.png). The small swift, stroke weights, number glyphs and muted fills vary slightly across the generated illustrations. Use the specified colors and a dark knob on the active switch. A dark gap around the focus ring keeps it visible over the apricot primary action.
- The drawn sliders and time rails indicate states. Compute the thumb position from the actual value. Keep TV volume on its 0–100 scale and stream boost on its independent 0–24 dB scale. During TV reads, reserve the space above boost. If the read fails, show the available controls and the failure message.
- The prompt specimens abbreviate advice to compare the fields and actions. Retain the native guidance and source privacy text in full. Direct links and video pages use the same two-line source treatment with different descriptions. The help topic specimen applies to all prose tabs.
- The lighthouse, device names, network addresses, transfer rates and file details are illustrative. No live screen or user media was used. The charcoal track in plate 06 shows a non-seekable mode. Its numeric progress remains available. A waiting indicator shows activity without promising a percentage.
