# Feature 051: what Enter does in a message box, and one Send mark

**Asked for:** exchanges #202, #203, #204 and #202's approval ("Use this, but then change all the send buttons to use the same
icon / graphic as the mock-up so that visual context is preserved"). Mockup: `artifacts/mockups/202/` (inject.js, png/).

## What the person gets

1. Settings, under Appearance, has an **Enter key** card after Page commands, with two pictures:
   - **Enter sends** (what nothing chosen means): Shift+Enter or Ctrl+Enter starts a new line. This is today's behaviour.
   - **Enter starts a new line**: Shift+Enter or Ctrl+Enter sends.
   The card says the Send button always sends, that a phone keyboard has no Shift+Enter, and that the terminal always
   sends on Enter.
2. The choice is kept in this browser, as Theme, Density and Page commands are (#203). The terminal is unchanged (#204).
3. Every box a person writes a message in follows the choice, and the line under it says the keys that now apply.
4. Every button that sends a person's message wears the same mark as the card's picture: an arrow pointing right.

## Requirements

- **FR-001** Settings shows the Enter key card with the two choices and their pictures as in the approved mockup.
- **FR-002** Choosing one applies at once on that page and to every page after, in this browser only. Choosing Enter sends
  forgets the choice, as Comfortable does. When the browser will not keep it, the card says so, as the others do.
- **FR-003** With Enter sends, the keys are exactly today's: Enter sends, Shift+Enter or Ctrl+Enter or a backslash then
  Enter make a line break.
- **FR-004** With Enter starts a new line, Enter makes a line break as a plain text box does, and Shift+Enter or Ctrl+Enter
  sends. A backslash is not special.
- **FR-005** In both, nothing is sent while an input method is composing, with Alt or the Meta key, when something nearer the
  box took the key first, or when the box is empty and no file is attached.
- **FR-006** The note under every message box states the keys that apply.
- **FR-007** These buttons carry the send mark before their words: a conversation's Send, a spin-off's Send, the Inbox's
  Reply or Ask back and Send follow-up, a roadmap check's Ask N agents, and a merge's Send … the answers now and Ask it to
  propose a revision.
- **FR-008** With no script, a message box behaves as a plain text box (Enter makes a line) and its button sends, as today.
- **FR-009** A box that must hold one line (an ownership line, typed or accepted) is not governed by the choice: with the script, Enter,
  with Shift or Ctrl or without, sends it and no key makes a line break in it (without it, FR-008 holds), and its note says so (the person, exchange 216).

## Out of scope

The terminal's keys. The words on any button. Buttons that do not send a person's message.
