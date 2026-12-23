# Feature 071: a message's number and state at a glance

**Asked for:** exchange #361 ("Only the exchange number and its state is important info at a glance, the rest could be hidden
behind an info bubble - think of it like the way email clients hide the email header"). Option A of the mockups chosen on the
same exchange ("I like A"). Mockups: `artifacts/mockups/361-meta-line/a/` (placed in conversation `Mobile-ui` as
`line-A1-phone.png` to `line-A4-phone-other-states.png`). Ships after feature 070, on every width.

## User stories

1. **The person reads each message's exchange number and state at a glance**, in the same place on every message (P1).
2. **The person opens a message's full header when they want it**, as in a mail app, and finds Spin off, Thread and Move there (P1).

## Requirements

- **FR-001** Each message's header shows the sender's short name, who it went to ("to you", a short name, or "to N agents" on a
  phone), the time, and at its right a chip per exchange: `#N · <state>`, with an info button beside it. A short name is the role alone; the full address is shown instead when the role is `you` or `parley` (in any case), or when two participants share the role.
- **FR-002** The states and their words: Open, Done, Blocked, Closed, Settled in #M, and a to-do's ending (Done, Closed, Answered, Acknowledged, Settled in #M).
  Closed does not say who closed it, because outcome `closed` is written both when the person closes an exchange and when
  the agents close their conversation by consensus (SPEC.md §5.0); the full state behind the info button says what the
  record says. Each has its own icon and word; colour, from the console's own palette only, only adds to them.
- **FR-003** The grey line under each message is gone. What it said moves behind the info button, except its "closed by a person" tag: a closed exchange's chip says Closed and its details say "closed before it finished", because the same outcome is also written for a close everyone agreed to.
- **FR-004** The info button opens the full header under the name, above the words: Type, From and To in full, Written by,
  the exchange's state in full, how a to-do ended (where it came from stays beneath the Request), history reads on a Request, Sent (full date and time), and the
  buttons Spin off, Thread (N) and Move. Opening and closing it changes nothing else on the page. History reads stay in the full
  header rather than beneath the message, as SPEC.md §5.8 now says of the web console: the owner chose this in exchange #366.
- **FR-005** While entries are being picked to move, each message shows its tick box beside the chip, with the header closed.
- **FR-006** The Waiting on you buttons and the To do mark stay where they are, always visible.
- **FR-007** The header works without script, is one tab stop per message, opens with Enter or Space, and a screen reader hears
  the sender, the time, each exchange and its state, and that details can be shown.
- **FR-008** On a phone the header row and the info button are at least 48 pixels tall, as are the buttons inside.
- **FR-009** Names, addresses and the model are drawn as text and escaped, as today. Nothing in a message's words decides a chip.
- **FR-010** The chip's state is the one the page already reads (the exchange's record), never inferred from the messages.

## Success criteria

- **SC-001** In a conversation at 448 by 997, every message's exchange number and state sit at the right of its header, and the
  message has no line under it besides its own buttons.
- **SC-002** Everything today's grey line says is in the opened header, except the "closed by a person" tag (FR-003).
- **SC-003** The phone audit reports no new problem at 360, 412 and 448, normal and 130% text.

## Out of scope

The terminal, the Inbox, and exports (they keep their own lines).
