# Plan 075: a conversation's buttons in the sidebar, a list of what waits, and steps in order

Spec: [spec.md](spec.md). Tasks: [tasks.md](tasks.md). It is built in two halves on one branch: the steps in order (core to
adapter) first, on feature 074's code; the page after features 074 and 076 are both merged into the branch, because they
change the same files. One pull request, 0.81.0, protocol 0.33, schema 18.

## Decisions: steps in order

**D1. `parley_result` gains `todos_in_order: true`.** Not a new tool and not a number on each line: the list already has an
order, and the flag says it matters. `ResultRequest` gets one appended field. Refused with fewer than two to-dos.

**D2. Held steps are rows of a table of their own**, `held_steps`: the open to-do they stand under (`exchange_id`, a foreign
key), their place, and the line. Not exchanges: an exchange is owed by somebody, is counted, and can be ended, and a held step
is none of these. Migration 018 creates the table and touches no other. A step's conversation and agent are the exchange's,
read through the key, so a move, a spin-off or a rename needs nothing.

**D3. One place opens the next step: the write that ends the first.** It runs inside the transaction, before
`AgreeOnTheLastTodoAsync`, so a poll sees the next step open and casts no vote. Two causes open it: the person's Result with outcome
`complete`, and `accepted`. Every other ending drops the rows. Find each path that closes an exchange (`SayAsync`, settling,
`CloseRequestAsync`, `force_conclude`, retiring, retention, purge) and decide each in a test. A held row whose exchange is
closed must be impossible: hold it in storage with a trigger, not only in the broker.

**D4. The next step is opened by `OpenTodosAsync`'s path**, with the group of the first (`todo-<N>`), so it is a to-do of the
same Result everywhere. Identical to one already open: the rest are held under that one, after any it holds itself. Not
opened: the rest are dropped and the agent is told.

**D5. Telling the agent.** The mail that says how the first ended carries `next_opened` (the exchange) or
`not_handed_over` (the lines). The words are the agent's own, handed back to it. The adapter adds: check which still make
sense, and hand them over again. When the agent itself ends the first (withdraw, settle), the reply carries the same. A mark
done that opens the next wakes nobody more than today.

**D6. Reading.** Whatever lists what waits on the person returns the held lines with the exchange they stand under, in one
query for the page and not one an entry. Counts do not change: they count exchanges.

**D7. An address in a held step** is drawn as its last two path parts, by one function in `Parley.Client/Rendering` used by every
surface. It is drawing only (§13). `export` and `read_exchange` give the line whole: an agent and a file are not a link to
press.

**D8. Who is held up** comes from the wait graph the page already reads: agents waiting on an agent that waits on the person, in
this conversation. No protocol change.

## Decisions: the page

**D9. Drawn by the server in the side menu**, as the page's commands are today, in a section of its own. The frame's script no
longer moves it: feature 050's placing skips a conversation. A press opens the part beside the button, with the panel's own
`data-pop` machinery (one script, not a second). Without a script the buttons are links to the parts, drawn after the
conversation as today.

**D10. The list is one partial** for the pop-out, the phone's sheet and the opened panel. Sorting turns the drawn list round in
the browser, by a data attribute set before the first paint from `localStorage` (`parley.waiting.order`), as `parley.enter` is. No round trip,
and a redraw from the follow keeps the order, the scroll place and the marked entry. Turning it round moves the elements, not
only how they look, so the keyboard and a screen reader meet the same order.

**D11. The To line** is drawn by the composer from the one list of ticked agents that the send uses. *Reply to this* changes that
same state. A test sends in each state and checks the receiver against the words on the line.

**D12. What goes.** The strip and *More* on a conversation, the panel's *To* list, *Who to write to*, grouping by agent, and every rule, style, script and test that
only served them. `surfaces/web-console.md`, `docs/operating.md` (*Where a page puts its commands*, the panel, the phone) and
the Settings card say only the new rule. Features 050 and 070 keep their specs; this one says what it changes.

**D13. The terminal** draws held steps under their entry (`Next`, `Then`) and the line of who waits, in its Inbox and room.
`surfaces/terminal.md` first.

## What is already settled elsewhere

- The message box at the bottom, the bar above it and the strips: feature 076. *Show only some* has its *Being worked on* tick.
- *Withdrawn by orders*, and the list an agent is shown of its own open requests: feature 074. That list names held steps too,
  so an agent does not hand over the same step twice.

## Settled while building

- **A second table, `step_notes`**, beside D2's one. The agent collects the message that says how a step ended later, when the
  held rows are gone, so what it is told has to be kept, and it is not part of anybody's words. It is keyed on the message
  and goes with it.
- **`held_steps` keeps the exchange whose Result handed each step over.** Held under a Request that was open already (D4), a
  step may stand behind a to-do of another Result, or an ordinary question, so the group cannot be read off that.
- **Opening the next step does not void a poll.** Every other Request does (§5.0), and then the poll would simply be gone. The
  step was handed over before the poll, so it goes on, waits for the step, and the last Mark done is the person's yes.
- **An exchange holds at most 20 steps.** One Result holds nine, but an agent that keeps ordering new steps behind one that is
  open already would grow it for ever, and every write that ends the exchange reads them. Past that a line is named
  `too_many_held`. A step already held there is not held twice, so the same Result sent again changes nothing.
- **"Identical to one already open" is §7.1's own rule**, which looks in every conversation. So the rest can wait behind a
  Request in another conversation; the reply names its exchange.
- **`read_exchange` wraps the held steps in one envelope of their own.** Any agent may read an exchange, and the lines are one
  participant's words (§13).
- **When a step opens after the person's Result, their seat is told, and nobody is started or given a turn.** Whatever else
  they have open then draws the new to-do at once.
- **On the terminal a held step is a line and never a row**, so Enter and *Mark done* do nothing on it. The room has one row for an
  agent, so with more than one question it says which exchange the steps come after. A picker has one line for each entry and
  says only how many steps follow.
- **Who is held up leaves out Parley's own facilitator**, whose question to an agent holds no work up.
- **The web console draws no held step until T009.** Its page changes in 076, and a drawing made before that would be made twice.
- **Asking which are still open, in one conversation, covers to-dos** (exchange #394), with words of its own that name
  withdrawing and `settles`. It is the Inbox's round with a conversation given, so an agent still to answer is not asked
  again by either. Who was asked and when is read from the conversation's record, never from what this console remembers.
- **The next step's `responder_model` is that of the Request it follows**: the same agent wrote both in one Result.

## Risks

- **An agent orders steps that really wait on something else**, and the person merges too early. The words say when to use it;
  the person approved the choice.
- **The page's files change in 074, 076 and here.** Hence the order of work above.
- **Folded and short screens.** The buttons must fit without scrolling at 1280x720; measure, and take the height from the
  rows' spacing on every page (FR-003), never by hiding one.
