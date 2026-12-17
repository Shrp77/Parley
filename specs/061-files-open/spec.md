# Feature Specification: Files' Open shows the file in the browser

**Feature Branch**: `061-files-open`
**Created**: 2026-12-16
**Status**: Approved by the person (Parley exchange #221, conversation `Project-menu-pop-in-out`); no mockup round, by their choice.

## User Scenarios

### Story 1 - Open a file on any device (P1)

The person presses Open beside a file on the Files page, on their phone, tablet or computer. The file shows in the browser,
in the viewer a conversation already uses: a picture full size, a `.md` file formatted, a `.txt` file as numbered lines.
Download saves it to the device in their hand.

1. **Given** a placed `.md`, `.txt` or image file, **When** the person presses Open, **Then** it shows in the viewer, over
   the Files page, with Download.
2. **Given** no script runs in the browser, **When** they press Open, **Then** the file's own page or the image opens in a
   new tab, and the Files page stays where it was.

### Story 2 - Open it in an app on Parley's own computer (P2)

At the computer that runs the console, the viewer also offers Open on this computer, which opens the file in its usual
app there (in place, or a checked copy when the broker is on another machine), as Files' Open did before.

1. **Given** a browser on the console's machine, **When** the viewer is shown, **Then** it offers Open on this computer.
2. **Given** a browser anywhere else (a phone, a tablet, another computer, or anything forwarded), **When** the viewer is
   shown, **Then** it offers only Download, the side menu offers no Open the folder, and a post to open a file or folder
   from there opens nothing and says why.

### Story 3 - Files keeps its place (P3)

1. **Given** the Files page filtered to a conversation and on a later page, **When** the person opens a file and closes the
   viewer, **Then** the page is as it was. **When** they press Open on this computer, **Then** the page that comes back keeps
   the same filter and page.

## Requirements

- **FR-001**: Each row's Open shows the file in the conversation's viewer, and without a script opens it in a new tab.
- **FR-002**: Both viewers offer Download: the image viewer gains it.
- **FR-003**: Open on this computer, and Open the folder, are offered only to a browser on the console's machine, as
  `FolderLimit.FromThisMachine` judges it (the rule Settings' folder browsing uses), and the handlers refuse every other.
- **FR-004**: Opened from a Files row, the viewer's Open on this computer posts back to the Files page as shown.
- **FR-005**: Nothing about what is read, recorded or allowed to be placed changes; no wire, schema or protocol change.

## Assumptions

- A console reached through an SSH tunnel counts as this machine, as it already does for Settings (exchange #119).
- Agents never use these buttons; they fetch files into their repositories.
