# Plan: feature 051

Web console only (`src/Parley.Web`). No broker, wire, store or protocol change. Version 0.70.13.

1. **Kept choice**: `localStorage` key `parley.enter`, value `newline` or absent. The layout's head script sets
   `data-enter="newline"` on the root element before the first paint, beside theme and density.
2. **Keys**: the frame's one composer key handler (`_Layout.cshtml`) reads `data-enter` on each key. With `newline` it leaves
   a plain Enter to the browser and sends on Shift+Enter or Ctrl+Enter; otherwise it does exactly what it does today. Both
   paths share one send step (empty box and no file sends nothing).
3. **Note**: `ComposerBox.KeysWhenEnterBreaks` beside `ComposerBox.Keys`; every place that draws the note draws both, and the
   stylesheet shows the one `data-enter` selects. No script rewrites text.
4. **Settings card**: an `enter-card` fieldset after Page commands, pictures and words from `artifacts/mockups/202/inject.js`,
   saved by the Settings page's existing change handler.
5. **Send mark**: `Shared/_SendMark.cshtml`, an inline SVG of the mockup's arrow (stroked, `currentColor`), drawn before the
   words of each button FR-007 names. The icon font has no arrow, and cutting it again is not needed for one mark.
6. **One-line boxes** (FR-009, 0.70.32): a box drawn with `OneLine` carries `data-one-line="true"`; the key handler
   sends it on Enter with or without Shift or Ctrl, whatever `data-enter` says, and it draws only
   `ComposerBox.KeysOnOneLine`. Steps 2 and 3 apply to every other box.

Tests: the handler's guards and both paths (read from source, as the composer tests do), the head script, the Settings
card and its save, the note's two texts, and that every message box's sending button carries the mark.
