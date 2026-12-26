# Feature Specification: A conversation's buttons in the sidebar, a list of what waits, and steps in order

**Feature Branch**: `075-conversation-sidebar`
**Created**: 2026-12-25
**Status**: Approved by the person on 2026-12-25 ("Build it", exchange #386), after four rounds of pictures
**Input**: Exchange #386: "Please engage a ux agent to reevaluate the To, in other conversations and Todo." It goes after
features 074 (exchange #385) and 076 (exchange #376), which change the same page and the same list.

The pictures are this feature's drawings, in the conversation's files and in the main checkout's `.scratch-386`:
`386-r2-1-desktop.png`, `386-r2-2-tablet-phone.png`, `386-r2-3-twenty-agents.png`, `386-r3-waiting-20.png` and
`386-r4-sort-and-order.png`. Where two differ, the later one is right.

## Why

The person keeps the side panel closed. On a desktop and a tablet *Waiting on you* is in a strip that comes and goes, and
the rest is behind *More*. "In general - buttons related to the conversation I'm in should be in the sidebar and not hidden in
the popup." The *To* list says what *Choose recipients* already does. And some of what waits must be done in order, which
nothing on the page says.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The conversation's buttons are in the sidebar (Priority: P1)

On every conversation the sidebar has a part called *This conversation* with five buttons: **Waiting on you** (with its
count), **Other conversations** (with its count), **Details**, **Find** and **Show only some**. The strip at the top and its
*More* menu are gone.

**Acceptance Scenarios**:

1. **Given** a tablet or desktop width, **When** a conversation is open, **Then** the five buttons are in view with the
   sidebar open or folded to icons, without scrolling the sidebar, at the sizes in the pictures. Folded, they read *Waiting*,
   *Elsewhere*, *Details*, *Find* and *Filter*.
2. **Given** any of them, **When** it is pressed, **Then** its part opens beside the button, over the conversation. The page
   does not move. Pressing again, Escape or a press elsewhere closes it.
3. **Given** a phone, **Then** it keeps its two buttons above the message box and Find in the top bar; *Other conversations*
   is the last part of *Details*.
4. **Given** any choice of *Page commands* on Settings, **Then** a conversation looks the same: the choice is for the other
   pages, and Settings says so.
5. **Given** no script, **Then** every part can still be reached and used.

---

### User Story 2 - One list of what waits, however long (Priority: P1)

**Acceptance Scenarios**:

1. **Given** 20 things waiting, **When** the list opens, **Then** its title with the count stays at the top, *Ask which are
   still open* stays at the foot, and only the entries scroll. There are no pages and no groups by agent.
2. **Given** an entry, **Then** it shows the first words, the agent, whether it is a to-do, and its exchange.
3. **Given** the person picks an entry, **Then** the page goes to that message and the list closes. The message says "11 of
   20", with arrows to the one before and the one after on the page.
4. **Given** they open the list again, **Then** it opens where they were, with that entry marked.
5. **Given** the sort button, which says the order in use, **When** it is pressed, **Then** the order turns round. It is
   *Oldest first* until the person chooses, and this browser remembers the choice, for every conversation.
6. **Given** either order, **Then** "11 of 20" is the place by age, 1 the oldest. The arrows on a message follow the page.
   *Previous* and *Next* on a phone follow the list.
7. **Given** *Ask which are still open*, **When** it is pressed, **Then** only agents with something waiting on the person in
   this conversation are asked, about those items and nothing else, to-dos included (exchange #394). *What they are sent*
   shows the words first. The words tell the agent to withdraw what no longer needs the person (feature 074) and to say what
   the rest still needs. Afterwards the list says who was asked and when, and an agent that has not answered yet is not asked
   again. With nothing to ask about, the button is off and says why. The Inbox's own button is unchanged: every conversation,
   questions only.

---

### User Story 3 - One To line (Priority: P1)

**Acceptance Scenarios**:

1. **Given** chosen agents, **Then** the line above the message box names them, each with a way to take it out, then
   *+ Add*, which opens *Choose recipients*. With nobody chosen, the line is the *Choose recipients* button.
2. **Given** more than fit in two rows (five names on a phone), **Then** the rest are "+15 more", which opens *Choose
   recipients*; the line says "To 20 agents" and the button *Send to 20*.
3. **Given** *Reply to this* on a message, **Then** the line says *Reply to orders, #3*, and the words go there and nowhere
   else. The line never names one agent while the words go to another.
4. **Given** the side panel, **Then** it has no *To* list and no *Who to write to*.

---

### User Story 4 - Steps that come in order (Priority: P1)

`orders` finishes work that needs two merges and a setting, in that order. Its Result hands over the three as steps in
order. The person sees one entry, *Merge pull request 152*, and under it in grey: *Next* Merge pull request 155, *Then* Turn on the spring
prices. They mark the first done; the second takes its place as an ordinary to-do with its link.

**Acceptance Scenarios**:

1. **Given** a Result whose to-dos are in order, **Then** only the first is opened. The others are held, in order, shown
   under it on the message and in every list of what waits, and counted nowhere.
2. **Given** a held step, **Then** it has no exchange, no buttons and nothing to press; an address in it is not a link and is
   shortened to its last parts (`pull/155`), so there is nothing to follow or copy too early.
3. **Given** the person marks the first done, answers it as done, or the agent closes it after their reply
   (`accept_reply`), **Then** the next is opened in the same write, as a to-do of the same Result, with the rest under it.
4. **Given** the first ends in any other way (Close, withdrawn, settled, blocked, the conversation closed), **Then** nothing more
   is opened and the held steps end with it. The agent is told which steps were not handed over, so it can hand over again what
   still makes sense.
5. **Given** the person writes back on the first instead of ending it, **Then** nothing changes: it is still open.
6. **Given** more than three held steps, **Then** three are shown and then "and N more"; the message shows all.
7. **Given** *Newest first*, **Then** steps stay under their first one, in their own order.
8. **Given** a poll to close the conversation, **When** the person marks a step done and another follows, **Then** no vote is
   cast for them: it was not the last thing they owe.

---

### User Story 5 - Who is held up (Priority: P2)

**Acceptance Scenarios**:

1. **Given** `billing` waits on `orders` and `orders` waits on the person, **Then** the oldest entry of `orders` in the list says
   *billing waits for orders*. It says which agent waits, and never that it waits for that entry: Parley does not know.
2. **Given** more than one waits, **Then** they are named, up to two and "and N more".

### Edge Cases

- **The next step is identical to a request already open** with the person from that agent: it is not opened twice (§5.3); the
  existing one takes its place and the rest are held under it.
- **The next step cannot be opened** (the agent was retired): Mark done still counts. The agent is told, as in scenario 4.4.
- **Two presses of Mark done, or a press and a Close, at once**: one wins, and at most one step is opened.
- **The exchange is moved, spun off, or purged**: the held steps go with it, or with a purge are deleted.
- **A conversation with nothing waiting**: the button stays, with no count, and the list says so.

## Requirements *(mandatory)*

- **FR-001** The sidebar holds the current conversation's five buttons at every width that has a sidebar. This changes
  feature 050's FR-005 (the sidebar holds only places to go) for conversations alone.
- **FR-002** *Page commands* no longer affects a conversation page.
- **FR-003** The sidebar's rows are the same height on every page, so that nothing shifts when a conversation opens.
- **FR-004** *Waiting on you* is one list, in conversation order, sorted and remembered as in User Story 2. The sort is kept
  in the browser, like the other choices of a browser.
- **FR-005** *Ask which are still open* is offered for one conversation, there. It wakes only the agents it asks, and asks
  about their to-dos as well as their questions (exchange #394).
- **FR-006** The To line is the one place that says who the words go to, and it always tells the truth.
- **FR-007** A Result may say its to-dos are in order. The broker holds all but the first, opens the next when the one before
  is done, and never reads an order out of words (§13).
- **FR-008** Held steps are the broker's record, so the page, the Inbox, the terminal, the counts, `Ask which are still open`,
  `export` and `read_exchange` agree.
- **FR-009** The 10 to-dos and 300 characters of a Result's to-dos count held steps too, and are checked when the Result is
  sent, so a held step cannot be refused later for its form.
- **FR-010** The agent is told, with the way the first one ended, which steps were not handed over.
- **FR-011** Agents are told: use the order only for steps that wait for nothing but the person's step before. A step that
  waits on anything else (another agent, a build, a review) is still not a to-do yet (feature 074's FR-014). A pull
  request's address may stand in a held step, because nobody sees it as a link until it can be merged.
- **FR-012** The part of the server instructions a client shows (4,096 characters) does not grow, and each tool description
  stays within its 2,048.
- **FR-013** The terminal shows the held steps and who is held up in its own lists. Its layout does not change.
- **FR-014** A store at schema 17 is upgraded in place to 18 and keeps every row.

## Success Criteria *(mandatory)*

- **SC-001** At 1280x800, 1280x720 and 800x1280, open and folded, all five buttons are fully in view. Measured.
- **SC-002** With 20 waiting, the last can be reached and picked by mouse, touch and keyboard, and the title and foot stay.
- **SC-003** Three steps in order take three presses of Mark done, and at no moment is more than one of them open.
- **SC-004** The number beside *Waiting on you* is the same in the sidebar, the list, the Inbox and the terminal.
- **SC-005** The message box is still at the bottom of the screen (feature 076) in every state above.

## Not covered

- Steps that wait on another agent's step.
- The side panel stays, for whoever opens it, without its *To* list.

## Decisions of the person (exchange #386, 2026-12-25)

1. The names stay in view on the To line; what 20 agents look like is `386-r2-3-twenty-agents.png`.
2. The buttons go in the sidebar, "not hidden in the popup".
3. *In other conversations*: "Make it a sidebar button that way if anyone uses it, it's still there."
4. The list scrolls and has no groups by agent.
5. "Can we add a sort button for the age of the message? Default to oldest first, remember the settings."
6. Steps in order and who is held up, as drawn; Close does not bring up the next step. "Build it."
