# Feature Specification: Where a page puts its commands

**Feature Branch**: `050-page-commands`
**Created**: 2026-12-08
**Status**: Draft
**Input**: The person, exchanges #189, #191 and #200: "Buttons under the project tab. They are a bit hidden. Can you
mock up a few designs where the navigation remains in the sidebar but the actions get a horizontal strip in the content
area that makes it relevant to the content?" After four mockups (A to D): "These are all so great - can you make it an
option that can be toggled in the Settings? With a representative image / icon that shows what the options look like?"
After the Settings mockup: "Yes, and make the default the main + more option."

## Background

Every page of the web console that has commands (New conversation, Start a conversation, a conversation's tools, and
the like) draws them today in the side menu, under the places to go. On a tablet the side menu is narrow: the project's
places fold into the project's initial, and the commands' labels are cut off ("Start a c...", "Open th..."). The person
found them hidden.

The mockups are in the git-ignored `artifacts/mockups/189/` (the four layouts, with a README) and
`artifacts/mockups/191/` (the Settings card). The person approved all of them.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Commands beside what they act on, by default (Priority: P1)

A person opens a project's Conversations page on their tablet. The page's main command, New conversation, is a button at
the end of the title line. Every other command for the page is in a More menu beside it. The side menu holds only places
to go, so nothing in it is cut off.

**Why this priority**: It is the default every person sees, and it fixes what the person reported.

**Independent Test**: With nothing chosen in Settings, open each page that has commands, at desktop, tablet and phone
widths, and check that the main command is beside the title, the rest are under More, and the side menu holds no
command.

**Acceptance Scenarios**:

1. **Given** a browser that has never chosen a layout, **When** the person opens a page with commands, **Then** the page's
   main command is a button at the end of its title line and every other command is in a More menu beside it.
2. **Given** that layout, **When** the person picks a command from More that has a panel (such as the Inbox's Ask which
   are still open),
   **Then** the same panel opens as opens today, fully inside the window.
3. **Given** a conversation page, **When** the person scrolls through its messages, **Then** its main command and More stay
   in view at the top, and the strip of dates beside the messages is not covered.
4. **Given** a page with only one command, **When** it is drawn, **Then** there is no More menu.

---

### User Story 2 - Choosing a layout in Settings (Priority: P1)

The person opens Settings. Under Appearance, a card named Page commands offers five tiles, each with a small picture of a
page showing where the buttons sit: Toolbar, Pinned bar, With the filters, Main + More, and Side menu. Main + More is
chosen. The person picks another, and every page uses it from then on, in this browser.

**Why this priority**: The person asked for the choice itself.

**Independent Test**: Pick each tile in turn and open a page with commands after each; the page uses the picked layout.
Open the console in another browser; it still uses the default.

**Acceptance Scenarios**:

1. **Given** the Settings page, **When** it is drawn, **Then** the Page commands card shows five tiles, each with a picture
   and a name, and the browser's current choice is marked.
2. **Given** the card, **When** the person picks a tile, **Then** the choice is kept in this browser at once, with no Save,
   as Theme and Density are, and it says so the way they do.
3. **Given** a choice was made, **When** the person opens any page, **Then** the page draws in that layout from the first
   paint, with no flash of another layout.
4. **Given** a keyboard, **When** the person moves between the tiles, **Then** they move as between radio buttons.

---

### User Story 3 - The four other layouts (Priority: P2)

Each other tile gives its layout on every page with commands:

- **Toolbar**: a row of buttons, each with its words, just under the page's title. The main one is filled. On a tablet the
  row wraps; on a phone it is one line that scrolls sideways. In a conversation the row stays at the top.
- **Pinned bar**: the page's title and its commands share one bar that stays at the top as the page scrolls. On a tablet
  or phone the commands take a second line in the bar, which wraps on a tablet and scrolls sideways on a phone.
- **With the filters**: the commands sit on the right of the page's Filter row; what narrows the page is on the left. A
  page with no Filter row gets a row of its own in the same place. In a conversation, Find and Show only some are on the
  left and the other tools on the right.
- **Side menu**: today's layout, unchanged.

**Why this priority**: They are choices; the default alone fixes the report.

**Independent Test**: For each layout, open each page with commands at the three widths and compare with the approved
mockups.

**Acceptance Scenarios**:

1. **Given** any of the four, **When** a page is drawn, **Then** its commands are where that layout puts them and the side
   menu holds no command (except Side menu, where it holds them as today).
2. **Given** a row that scrolls sideways, **When** the person opens a command's panel, **Then** the panel is drawn whole,
   inside the window, not cut off by the row.
3. **Given** a layout that pins commands at the top, **When** the person jumps to a message or a date, **Then** what they
   jumped to lands below the pinned commands, not under them.

### Edge Cases

- Script is off: the choice cannot be read, and moving a command needs script, so pages draw their commands in the side
  menu, as today, and every command still works.
- The browser's storage refuses the choice (private mode, full): the pick applies to the page in view and Settings says
  it could not be kept, as Theme does today.
- A stored value that is not one of the five (an old or hand-edited one) is read as the default.
- A page drawn inside another (the roadmap's framed conversation) shows no commands, as today.
- A page with no commands draws no strip, no More and no empty row.
- A command that shows a count (such as Waiting on you) shows it in every layout, including inside More.
- The phone's bottom bar and the top bar do not change in any layout.
- Keys the console already gives a command keep working in every layout.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Settings MUST offer, under Appearance, a Page commands choice of five: Toolbar, Pinned bar, With the filters,
  Main + More, Side menu, each drawn as a tile with a picture of where the buttons sit.
- **FR-002**: Main + More MUST be the layout of a browser that has made no choice.
- **FR-003**: The choice MUST be kept in the browser only, for every project, beside Theme, Colors and Density; it MUST
  NOT be sent to or kept by the broker, the store or any settings file.
- **FR-004**: Every page that has commands MUST draw them in the chosen layout, from the first paint.
- **FR-005**: In every layout but Side menu, the side menu MUST hold only places to go.
- **FR-006**: Each command MUST do exactly what it does today, through the same form or panel, in every layout. There is
  one implementation of each command, not one per layout.
- **FR-007**: Each page MUST name its main command; Main + More shows it as a button, Toolbar and Pinned bar fill it, and
  the rest follow in the page's order. A conversation's order is: Waiting on you, This conversation, Who to write to,
  Find, Show only some, Open the panel.
- **FR-008**: A panel opened from a row that scrolls sideways, or from More, MUST be drawn whole inside the window.
- **FR-009**: Where a layout pins commands at the top, the conversation's strip of dates and any jump to a message MUST
  sit below them.
- **FR-010**: With script off, pages MUST draw their commands in the side menu, as today, and every command MUST work.
  If placing the commands fails, the page MUST fall back to the side menu rather than lose them.
- **FR-011**: Every layout MUST work with a keyboard, a mouse and touch, and every command MUST keep its accessible name.

### Key Entities

- **Layout choice**: one of five names, kept in this browser's storage beside the theme, palette and density. Nothing
  else.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: At a tablet's width (800 px), no command's label is cut off in the default layout, on any page with
  commands.
- **SC-002**: Every command on every page can be reached in at most two taps in every layout (one for a button, two
  through More).
- **SC-003**: Changing the layout in Settings takes one tap and applies to the next page opened, with no reload of
  Settings needed.
- **SC-004**: Screens of every page with commands, in each layout at desktop, tablet and phone widths, match the approved
  mockups.

## Assumptions

- The choice is per browser, like Theme and Density, so a tablet and a desktop may differ; the person accepted this in
  the Settings mockup.
- "Main" is the command a page already marks as its main one in the side menu; where none is marked, it is the first in
  the page's order.
- The terminal is not changed: it has no side menu and its commands are keys.
- No broker, wire, store or protocol change, so SPEC.md is not changed. The version's patch moves.
- The Files page's Open (exchange #198) is a separate fix and is not part of this feature.
