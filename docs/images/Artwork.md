# README artwork

Both illustrations were created with the built-in ImageGen tool and the imagegen skill. The art follows the [Vesper design guide](../design/Style.md). The screen in the panorama is part of the drawing. The lighthouse image is a fictional film still used inside a native app preview. No personal screen, file or camera content was used.

## Vesper banner

The [finished banner](vesper-banner.png) measures 2073 × 758. Display it at its intrinsic proportions to keep the swift and the full sun reflection in frame. The inputs were the local `ready.png` preview from `tests/UiSmoke` and the [Dusk print](../../src/Vesper/Assets/Dusk.png). The [opening artwork notes](../Vesper-artwork.md) document the original assets.

```text
Use case: logo-brand
Asset type: A premium ultra-wide illustrated masthead for the Vesper project. Full bleed panoramic horizontal canvas about 3.5:1 aspect ratio, ideally 2800 × 800. One single artwork extending edge to edge, no external margins or letterboxing.
Input image 1: reference for the exact “Vesper” typography only. Ignore all interface elements. Input image 2: original Vesper Dusk landscape art to extend and reinterpret in the same graphic idiom.
Primary request: A poetic cinematic illusion on a broad twilight lake. The right-hand section of the layered mountain panorama flows perfectly through an elegantly thin, front-facing 16:9 television. The TV screen is the same uninterrupted landscape, with a matching horizon at either side, subtly richer vivid ultramarine print ink within. A large glowing flat vermilion apricot sun hangs inside the screen at 76% of banner width, directly above a beautifully chiseled rhythmic vertical path of orange reflections extending across water below the bezel. A single tiny ivory fork-tailed swift flies toward the sun, its graceful swept wing just crossing above the top LEFT corner of the TV frame, uniting image and landscape. The TV is identified by its deep ink rectangular rim, an extremely fine pale blue hairline catching its edge, and two neat tiny splayed dark feet at water level. Keep the complete rectangle visible in the right half, with dramatic scale. No stand furniture, no room. A bold optical idea with impeccable simplicity.
Typography and layout: On the LEFT half, a beautifully crafted, very large ivory serif wordmark, exactly “Vesper” (capital V, lowercase esper), prominent high-contrast cut strokes and elegant tightly kerned proportions as in supplied logo. Only one word. Start around 7% from the left and end near the midpoint, vertically centered in quiet dark navy sky above a low black-blue headland. Provide generous breathing room on all sides. Wordmark must hold up at a phone's width. Quiet connected horizon line roughly 70% down the page. A slim cloud streak leads the eye right.
Style: A masterfully restrained Japanese-inspired travel silkscreen for an independent cinema house, sharp graphic silhouette, rich pigment grain over hand-printed large planes, ultramarine and cobalt mountains receding into periwinkle, midnight blue water and sky, #0A1121 ink, #FFF7E8 ivory, #FFA16E apricot. Confident book-jacket composition. Keep the scene flat and beautifully printed. No UI, captions, logos on bezel, arrows, icons, play glyphs, hardware mockup, photoreal rendering, slogan, frame around the whole art, additional birds or second sun. The ONLY text in the whole panorama is “Vesper”.
```

## Iceland still

The generated movie frame measures 1672 × 941. Its visual reference was the small lighthouse study in [Playback states](../design/06-states.png). The standalone input was kept locally at `artifacts/gallery-check/iceland.png` for the preview renderer.

```text
Use case: photorealistic-natural
Asset type: Entire 16:9 horizontal landscape frame from an imaginary film, highest photographic detail.
Input image 1: purely a color and location reference for the tiny Icelandic lighthouse photo in the upper-left section. Extract the idea of that image alone into a NEW, full, photoreal picture. No interface, no lettering or graphics of any kind.
Primary request: A breathtaking yet credible blue-hour film photograph of a solitary warm white Icelandic lighthouse standing on a low cliff of black volcanic basalt over a rippling fjord. The amber beacon and one small glowing window of its adjoining keeper's house catch the eye. Far away, across dark water, serrated blue mountains with streaks of late snow. A dark rolling band of clouds overhead parts for a narrow line of lavender dusk. A broken golden reflection stretches toward the lens through inky cobalt waves.
Composition: Low distant camera from water height, full-bleed wide panoramic 16:9. The lighthouse group at 33% of frame width, including its white tapering tower, detailed black lantern gallery and tiny cottage. The light is about 32% down from the top, stone foundation at 54% height, with visible glow on the water just below the cliff. Keep the entire scene legible when reduced to 480 pixels wide. Naturalistic 50mm lens, motion in the sea caught at 1/100 s, fine 35mm grain, subtle highlight bloom, restrained Nordic blues with a single warm amber beacon.
Avoid: all text, UI, logos, mockup, frame, black bars, titles, credits, watermarks, sun, starbursts, fantasy skies, light beams, people, birds, boats or extra buildings. Output one unobstructed film photograph only.
```
