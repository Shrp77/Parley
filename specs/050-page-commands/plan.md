# Implementation Plan: Where a page puts its commands

**Branch**: `050-page-commands` | **Date**: 2026-12-08 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/050-page-commands/spec.md`

## Summary

The server keeps drawing every page's commands once, in the side menu's `rail-actions` section, exactly as today. A
script in the layout, run as soon as the page's content is parsed, moves that one section into the page and gives it the
class `page-commands`, placed by the layout the browser chose: Main + More (the default), Toolbar, Pinned bar, With the
filters, or Side menu (left where it is). The choice is read before the first paint, beside the theme and density, and
kept in `localStorage` (`parley.commands`). Settings gains a Page commands card of five tiles. Nothing is drawn twice, so
every command keeps its one form, panel and handler (FR-006). No broker, wire, store or SPEC.md change.

## Technical Context

**Language/Version**: C# on .NET 10 (Razor Pages), plain JavaScript and CSS in the layout and `Brand/components.css`
**Primary Dependencies**: none new
**Storage**: the browser's `localStorage` only (`parley.commands`)
**Testing**: xUnit v3 on Microsoft.Testing.Platform (`Parley.Web.Tests`, server HTML); screens of every page in each
layout at three widths, taken with `tools/Parley.Screens` and playwright, compared with the approved mockups
**Target Platform**: the web console in a current browser; desktop, tablet (the person's Android tablet) and phone
**Project Type**: operator web surface
**Constraints**: no flash of another layout; commands never lost if the script fails; the conversation's own tool
script (`.panel-strip [data-pop]`) keeps working unchanged
**Scale/Scope**: one layout script, one CSS section, one Settings card, ten pages with commands

## Constitution Check

- **I. The specification is the product.** No protocol behaviour changes; SPEC.md is not touched. Pass.
- **Every operator operation on both surfaces.** No operation is added or removed; `DriftTests` unchanged. Pass.
- **Every action has a door.** The server HTML is unchanged apart from the Settings card and the head attribute, so
  `EveryActionHasADoorTests` and `FormBindingTests` read the same forms. Pass.
- **One message view and one text box.** No composer is added or moved out of its form. Pass.
- **No page can be framed.** An embedded page has no rail section today and gets none; the placer does nothing there. Pass.
- **UI work starts with mockups the owner approves.** Approved on #189, #191 and #200. Pass.

## Project Structure

### Documentation (this feature)

```text
specs/050-page-commands/
├── spec.md
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/ui.md
└── tasks.md
```

### Source Code (repository root)

```text
src/Parley.Web/Pages/Shared/_Layout.cshtml   head: data-commands; after main: the placer; menu-close handlers see both homes
src/Parley.Web/Brand/components.css          a "page commands" section: hide before placing, the four layouts, three widths
src/Parley.Web/Pages/Settings.cshtml         the Page commands card (five tiles) and its storage in the appearance script
tests/Parley.Web.Tests/                      the card, the head read, the placer's guards
Directory.Build.props, CLAUDE.md             0.70.12
```

## Design

1. **Before paint** (head script): `parley.commands` read; one of `toolbar`, `pinned`, `filters`, `main-more`, `rail`
   is set as `data-commands` on `<html>`; anything else, or nothing, is `main-more`. Script off: no attribute.
2. **Hidden until placed**: `html[data-commands]:not([data-commands="rail"]) .rail-actions { display: none }`.
3. **The placer** (inline, straight after `</main>`), in `try`: finds `.rail-actions`; none, or the page is embedded,
   does nothing. A section with no command in it stays where it is, loses `rail-actions` and is set `hidden`, so a
   phone leaves no room for it. Otherwise it moves the section, renames its class to `page-commands`, adds `pc-<layout>`, and puts it:
   - a list page: next to the title, found as `main .view-title`, else `main h1` (wrapped in a `pc-title` row);
     Toolbar after the title row, Main + More and Pinned bar inside it, With the filters into `main .filter-bar`
     (else a row of its own after the title);
   - a conversation (`.convo-page`): first in the conversation column, pinned, in every layout but Side menu.
   On any exception it sets `data-commands="rail"`, which shows the section where the server drew it.
4. **Main + More**: the section's main command (`.rail-act-main`; in a conversation, Waiting on you, which shows only
   while something waits, leaving More alone otherwise) stays a button; the rest move into a `details.pc-more` list. Order in a conversation is set with CSS `order`, never by moving
   the buttons apart from that.
5. **Panels**: a command's `.act-panel` opened from the strip or from More is placed `position: fixed` under its button,
   clamped inside the window, left of a pinned graph (which is drawn above it) and never above the header, by one `toggle` listener (the mockup's rule), and placed
   again on every window `resize` (a tablet turned, a phone's address bar hiding). A conversation's popped box sits under the
   pinned strip: `--cmd-h`, set on the body from the strip's height and measured again whenever it changes (a
   `ResizeObserver`), as the side menu's bar sets it on a phone.
6. **Menu behaviour**: the existing outside-tap and Escape handlers match `:is(.rail-actions, .page-commands)`; More closes
   the same way, and picking an item that is a plain button or link closes it.
7. **Settings**: a fieldset like Density, five radio tiles with the approved pictures; the appearance script stores the
   choice, sets `data-commands` at once, and says it was kept (or could not be) in the existing status line.
