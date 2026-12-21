# Feature 069: copy a code block

**Asked for:** exchange #205 ("For code snippets, can you add a copy to clipboard button?"), shaped on #325 (the icon alone, laid
over the block so the text keeps its space) and approved on #326. Mockup: `205-copy-button-2.png`.

## Requirements

- **FR-001** Every code block in a message, and in a placed Markdown file, has a Copy button in its top right corner, always
  shown. Code inside a sentence, a blank block, and a text shown as written have none.
- **FR-002** The button is an icon with no word. Its tooltip and its name for a screen reader are *Copy*.
- **FR-003** The code keeps the block's full width: only a first line long enough to reach the button wraps before it, and
  the button never covers code.
- **FR-004** A press copies the block's text exactly, less the line break that ends its last line. The button shows a tick for two
  seconds, and a screen reader hears *Copied*.
- **FR-005** Where the browser keeps the clipboard from the page (a plain `http` address), the code is copied as a selection is.
  Where that is refused too, it is left selected and a line under the block says how to copy it.
- **FR-006** On a touch screen the press area is 48 pixels square at the usual font size, and it never leaves the block.
- **FR-007** With no script there is no button.
- **FR-008** A message cannot draw the button, change it or add to what it copies: it is the console's markup and copies only
  the text the block shows. The code takes no class or other attribute from the message, so none can hide it.

## Plan

`MarkdownText` draws the button with its own code block renderer, so a message and a file have one implementation. One script
(`Shared/_CopyCode.cshtml`, in the layout) listens on the document, so blocks that arrive later work. The stylesheet floats the
button inside the block. No protocol, schema or broker change.

## Out of scope

The terminal, which copies a message or a conversation already. The `.txt` viewer, which has *Copy text*.
