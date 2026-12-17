# Vesper design specification

**Dusk on the lake · Edition 1**

Defined before the component studies. Coordinates and measurements use Windows device-independent pixels. The values in this file govern the designs. Colors sampled from the illustrations can vary.

## Composition

Treat the left pane as a film sleeve and the right pane as the controls of a compact receiver. Keep the existing grain of the [Dusk print](../../src/Vesper/Assets/Dusk.png) within the picture. The screen around the image uses solid inks. Carry the sun through the interface as the round playback key, the fine selection mark, the active part of a track and its thumb. A single level horizon connects the bottom action rows across panes.

Use the existing ivory swift and drawn Vesper wordmark. Show the large wordmark once at the upper left over clear sky. When a file or share is selected, move to the small caption mark above the picture. Leave the sun and swift clear at the right. Protect the lowest area for filenames, source actions and timing. Never put live control labels across unknown footage.

## Inks

Use opaque sRGB fills. The names in the first column correspond to intended WPF brush roles.

| Role | Hex | Placement |
| --- | --- | --- |
| Paper | `#0A1121` | Picture surround, timeline bed, inset lists, field fill, bottom of dialogs |
| Panel | `#121D34` | Right pane and dialog body |
| Raised | `#1C2A46` | Secondary controls, menu, tooltip and Sound |
| Hover | `#253756` | Pointer over a row or secondary control |
| Selected | `#2B4063` | Selected row or depressed secondary control |
| Line | `#354666` | Decorative hairlines and seams only |
| Rail | `#8299BF` | Essential outlines, inactive slider track, field underline, thumb on a dark scrollbar |
| Accent | `#FFA16E` | Primary action, checked icon, active underline, active track and live data trace |
| AccentHover | `#FFB78C` | Primary action under the pointer |
| AccentPressed | `#F18B58` | Depressed primary action |
| White | `#FFF7E8` | Warm ivory text, marks, icons, initial Open file fill |
| Muted | `#BCCBE0` | Details, measurements and supporting labels |
| Disabled | `#95A4BA` | Inactive controls on Raised or darker |
| OnAccent | `#21172A` | Text and icons on apricot or ivory |
| Focus | `#A9D9FF` | Keyboard outline on dark surrounds |
| Alert | `#FF8D82` | Warning glyph, explicit sharing dot, error detail |

Calculated from solid sRGB token pairs using the WCAG relative luminance formula. On Panel the ratios for White, Muted and Accent are 15.76, 10.20 and 8.45 to one. On Selected they are 9.78, 6.33 and 5.24. Rail against Selected reaches 3.60. OnAccent against AccentPressed reaches 7.02. Disabled against Raised reaches 5.65. Keep the focus outline on a dark gap around light buttons. The design targets the W3C guidelines for [text](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html) and [essential non-text marks](https://www.w3.org/WAI/WCAG22/Understanding/non-text-contrast.html). These calculations cover the palette, with final contrast subject to rendering.

## Type and drawing

- Reserve the custom high-contrast serif for “Vesper”. Use Segoe UI Variable Display at 22/28 semibold for titles and 20/24 semibold for rates. Use Segoe UI Variable Text at 14/20 regular for controls and prose, 14/20 semibold for titles within rows, 13/18 for details and 12/16 for timecodes. Fall back to Segoe UI. Keep numeric widths stable. Use sentence case and left alignment. [Windows typography guidance](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography) informed the weights, optical sizes and minimum text size.
- Draw icons on a 20-unit square with a 1.5-unit rounded stroke. Use 16 for a quiet tool and 22–24 for a receiver or transport symbol. The playback triangle, stop square, status dot and switch knob use solid ink. Use one consistent outline family for folder, link, screen, TV, Cast, refresh, chevrons, sound, steps, help and close.
- Fit long names to one line with an ellipsis and full text in a tooltip. Let descriptions wrap in dialogs. Retain the source or device name and live state before lower-priority measurements when space tightens.

## Proportions

- Use a 4-unit spacing scale. Typical insets are 24 for the picture and dialogs, 20 for the receiver, 12 within rows and 8 between adjacent controls. Align label baselines. Use responsive widths from 694 × 414 through 896 × 498 and wider. At 896 the picture occupies about 64% of the width.
- Use 6-unit radii on buttons, fields and selected rows, 10 on dialogs and flyouts, and fully rounded ends only on switches, slider tracks and circular buttons. Use a single 1-unit line at seams. Keep the main panels flush. Confine a short shadow to floating layers.
- Prefer 36–40 high text buttons, 32 minimum square step targets, 56 high receiver rows, 36 high tabs with a 3-unit selected underline, and a 52–56 diameter central play key. Tracks are 4 high with a 14–16 thumb and a much larger hit area. Use a 40 × 22 switch with a 14-unit thumb.

## Interaction

| State | Visible behavior |
| --- | --- |
| Ready | One dominant apricot action per active surface. Initial Open file uses ivory. Secondary actions sit on Raised and utility actions are quiet. |
| Hover / down | Change the fill with the matching role. Preserve icon position, label baseline and scale. |
| Keyboard focus | Two-unit Focus outline on dark with a two-unit gap or dark inset. Keep selection visible at the same time. |
| Selected | Selected fill, apricot symbol and trailing check on rows. Use a line under the current tab and a check for a chosen mode. |
| Off / on | Switch uses an outlined dark rail and left thumb when off. Use apricot fill and a right thumb when on. Always state the audio scope. |
| Disabled | Disabled on Raised, with no pointer response. Preserve the label and expose an explanation when a mode cannot run. |
| Reading / pending | Show a short verb and a thin progress indicator for waiting. Keep the space occupied by TV volume stable during reads. Keep Stop available. |
| Playing / sharing | Pair a dot with visible status text. Give audio and screen scope explicit names. Mark unmeasured rates with a dash, and hide seek when unavailable. |
| Failure / empty | Pair the glyph with an explanation and a recovery action. Keep shared gain accessible if TV volume fails. |
| Drag / focus return | Outline the drop region in apricot. When dismissing a menu or panel, restore focus to the invoker. Escape closes the uppermost layer first. |

Change button states immediately. Where motion is useful, use a short 120 ms opacity change. Keep waiting motion subtle and replace it with static status text when animation is disabled. Drive live values from observations. Keep selection, progress, the shared source and mute discernible without color. The sound panel and menus float over the rail and leave Stop accessible.
