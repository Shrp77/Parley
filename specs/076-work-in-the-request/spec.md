# Feature Specification: What an agent is working on is shown inside the request it is for

**Feature Branch**: `076-work-in-the-request`
**Created**: 2026-12-25
**Status**: Approved by the person on 2026-12-25 (exchange #376), with one change: FR-010
**Input**: Exchanges #373 and #375 (no sign of work while an agent's helpers run), and #376: "Can the 'working on this' be
housed within the conversation bubble that it relates to? Even if multiple agents are working on it? ... having a quick-filter
to show the ones that are being worked on and hide the rest would be needed too."

## Why

When an agent's own turn ends while its helpers still work, the conversation page shows nothing, so the person thinks the work
stopped. When something is shown, it stands alone at the end, away from the request it is about, and gets lost.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See work inside the request it is for (Priority: P1)

1. **Given** an open Request held by an agent that is busy, by its own turn, by background work or both, **Then** a strip at
   the foot of that Request says "orders is working on this", with a button "3 helpers" when it has any. Pressing it lists
   what each says it is doing.
2. **Given** one send to several agents, drawn as one entry, **Then** there is one row for each busy agent.
3. **Given** the agent has sent a progress note, **Then** the strip stays on the Request.
4. **Given** an agent that holds several open Requests here, **Then** the strip is on the newest and names the others,
   saying Parley cannot tell which one it is on.
5. **Given** a Request between two agents, **Then** it has the strip too.
6. **Given** an agent that owes the next word and is not working, where today's page offers *Start it*, **Then** that line and
   its button are in the same strip.
7. **Given** the agent sends its Result, **Then** the strip goes, and the Result is its own entry, as now.

### User Story 2 - Find the work in a busy conversation (Priority: P1)

1. **Given** work going on here, or an agent that stopped with a word owed here, **Then** a bar above the message box says
   "2 agents are working: orders, billing" and "1 agent is not working: inventory", each on a line of its own, with
   *Show*. It stays while the page scrolls and while the message box is folded.
2. **When** the person presses *Show*, or ticks *Being worked on* beside *Only between me and an agent*, **Then** only the
   Requests with a strip, each with its latest reply, are shown, and the bar says so with *Show everything*.
3. **Given** the last strip goes while the filter is on, **Then** the page says nothing here is known to be worked on or stopped, and
   offers *Show everything*. It never looks like an empty conversation, and never says that nothing is going on: Parley may not know.
4. **Given** the filter was on when the person left, **When** they open the conversation again, **Then** everything is shown, so a
   new question to them is not hidden. It stays through live refreshes and in the address.
5. **Given** a window under 600 px high, such as a phone held sideways, **Then** no bar is drawn, so the messages keep their room:
   each Request still says who works on it. While the filter is on, one low row with *Show everything* is there, and the text box gives up its height.
   **Given** one thread is shown, **Then** the bar does not say the filter is in force.
6. **Given** the filter is on, **When** the person sends a message or a reply, **Then** everything is shown again and the new message is
   in view. *Mark as done*, *Close* and *Start it* leave the filter on. A send that may have gone, one with no answer
   included, shows everything too, because the page says to look for the message. With only the other filters on, or a thread
   shown, everything is shown when they would hide the new message, and they stay when they would not. With no script the page
   that answers a send opens at its top, as it always has: the new message is on it, at the end.
7. **Given** any way of moving through the browser's history, **Then** what is shown and what the address says agree. Closing a
   phone's *Find* keeps what was chosen in it, and no address names a message that choice hides. Back from a link that
   showed everything returns to only the work.
8. **Given** the filter is on, **When** the Request being read finishes and leaves, **Then** the next entry in view stays where it is.
9. **Given** the page is gliding to a message, **When** a live refresh arrives, **Then** the glide ends at that message and the
   refresh is drawn after it.

### User Story 3 - The message box is always at the bottom (Priority: P1)

1. **Given** a conversation shorter than the window, on a desktop, a tablet or a phone, **Then** the message box is at the
   bottom of the screen, with the empty room above it.
2. **Given** a long one, a filter that leaves few entries, the box folded or grown, or a live refresh, **Then** it is there too.
3. On a phone it is above the bar of pages, as now.

## Requirements *(mandatory)*

- **FR-001** What is shown is read from what Parley already knows: turns, background work and what each agent holds. No new
  protocol, no store change, no write.
- **FR-002** An agent holds a Request here as SPEC.md §5.0 says. One it has not collected shows as it does today, not as worked
  on.
- **FR-003** Parley does not know which conversation a helper works for. An agent with open Requests in two conversations shows
  the same helpers in both, and the strip does not claim more.
- **FR-004** Helpers' own words are another participant's text and are neutralised as everywhere (§13).
- **FR-005** The strip and the bar update with the page's live refresh, keep an opened list open, and move nothing the
  person is reading.
- **FR-006** The names are short ("orders"), with the machine added only where two would read the same.
- **FR-007** The filter works with the others, is a link like they are, and works without scripts.
- **FR-008** The lines this replaces at the end of the conversation are gone, so nothing is said twice.
- **FR-009** The terminal's room says the same facts in its own way: on the Request, who is working on it and with how many
  helpers.
- **FR-010** The message box is at the bottom of the screen in every state of the page (User Story 3).
- **FR-011** SPEC.md §11.6 and wherever it says what the conversation page shows, `docs/operating.md` and
  `surfaces/web-console.md` say this rule.

## Success Criteria *(mandatory)*

- **SC-001** While any agent holding a Request in a conversation is busy, the page says so on that Request. On the person's
  Requests, an agent with only background work whose runner cannot take turns shows that reason instead.
- **SC-002** In a conversation of 200 entries, one press shows only the Requests with a strip.
- **SC-003** At 1280x800, 800x1280 and 390x844, with one entry and with 200, the box's lower edge is at the bottom of the room
  the page has.
