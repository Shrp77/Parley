# Research: Graph actions and stalled work

## R1. Which agents are stalled

**Decision**: an agent is drawn as stalled when it is not at work (no turn running and no background work, in every
project that serves it) and at least one open exchange in the wait-for graph of a project it serves waits on it. The
count is the number of such edges, read from the wait-for graph, so it is whole even where the exchanges read for the
boxes are bounded.

**Rationale**: SPEC.md §7.2 gives each open exchange one edge, on whoever holds the next word, so "waits on it" is
exactly "it owes the next word". The graph already reads it for agents at work.

**Alternatives considered**: counting the exchanges read for the boxes (undercounts past the bound of 100); reading the
agents' flags from Health (that is a different, slower signal, raised after a time).

## R2. What a stall says

**Decision**: one reason, first that applies, across the agent's rows (one process):

| Reason | Mark | Words | Alarm |
|---|---|---|---|
| left running by a node that is gone | ◇ | left running by a node that is gone, Parley cannot tell whether it is working (after `frozen, ` where frozen) | no |
| open outside Parley | ◇ | open outside Parley, Parley cannot tell whether it is working (after `frozen, ` where frozen) | no |
| frozen in any project | ■ | frozen | yes |
| stranded (its machine's node is gone) | ■ | stranded, its machine's node is gone | yes |
| running, last turn ended on refused permissions | ■ | stopped, N permissions refused | yes |
| waiting on another participant, nothing sent to it left uncollected, and all it owes was read | ● | waiting on *who* | no |
| running, turns not reported | ● | running, whether it is working is not known | no |
| running and idle | ■ | idle | yes |
| not running | ■ | not running | yes |

Refused permissions come before waiting, as a freeze and a stranded machine do: only the person can clear them. Waiting is
calm only where all the agent owes was read; where fewer of its owed exchanges were read than it owes (a bounded read, or
one that failed, including a wait-for graph that could not be read), waiting no longer decides and the rows after it do.
Whatever the reason, such an agent's words say it owes N, **not all read**.

An alarmed stall's box says **OWES N · NOT BEING WORKED ON**, with **+** after N where not all was read (the words, tooltip and list say "not all read"); a
calm one says **OWES N**. Alarmed stalls sort first, then agents at work, then calm ones.

**Rationale**: the marks are the console's own (`Activities`); "■ stopped, still owes work" is already the legend's.
SPEC.md §11.6 forbids calling an agent whose turns nobody reports stopped; the words for open outside and left running
say what Parley knows (it gives them no turns), never that they stopped. `Activities` already holds that waiting is not
stopped.

**Alternatives considered**: drawing only the alarmed cases (the person would lose why an agent owing work is waiting);
a separate "stalled" section (the owner asked for the same graph and the same menu).

## R3. A node as a control

**Decision**: each node's shapes are wrapped in an SVG group with `role="button"`, `tabindex="0"`,
`aria-haspopup="dialog"`, `aria-expanded`, `aria-controls` and an `aria-label` that says what the node is. The SVG's role
becomes `group` so these are exposed (an `img` hides its children). Links inside nodes move into the menu. Folding stays a
separate button beside the agent's node, not inside it (a button inside a button is invalid).

## R4. A menu, not `role="menu"`

**Decision**: a non-modal `role="dialog"` named for its node, holding a heading, a list of links and the Request form.
Arrow keys move between its controls; Escape closes it and puts the focus back on the node; focus leaving it or a press
outside closes it.

**Rationale**: ARIA `menu` items may not contain a text field, and the Request entry needs one. The arrow keys are kept
because people expect them from a menu.

## R5. Where it opens

**Decision**: beside the node inside the panel's stage (right of it when it fits, else left, else below; kept inside the
stage). Below 37.5rem (a phone) it is a bottom sheet over a scrim, each entry at least 48px tall, with a Close button.

**Rationale**: Material 3's menus open from their anchor; its bottom sheet is the phone's equivalent. The panel already
fills the window on a phone.

## R6. The refresh and the drag

**Decision**: while a menu is open, the timed refresh is held, and it runs once when the menu closes. A drag captures the
pointer only once it has moved four pixels, so a press that does not move is a click on the node.

**Rationale**: replacing the fragment would destroy the open menu and the focus inside it. The existing code captured the
pointer on press, which sends the click to the canvas and would never reach a node.

## R7. Version

**Decision**: a patch: shipped behaviour of the console changes; nothing on the wire. PR #119 merged first and took 0.66.0,
so the branch is 0.66.1, and the owner's later decisions (R8 to R11) ship in the same patch.

## R8. Start it on a stalled agent

**Decision** (the owner, exchange #71, 2026-12-01): a stalled agent's menu offers **Start it**, a link to
`Projects/Act?action=start`, which describes the act and asks. It is decided once for the agent, across every project
that serves it, whatever the filter chose (`AgentOffers.Start`): no project's row may be frozen (SPEC.md §10.2 refuses a
start for a frozen agent, and the rows are one process, so a start asked where its own row is free would run it against
the person's freeze; Unfreeze is in the menu), open outside Parley or left running by a node that is gone, no process
may be running in any of them, and every project's registry must have been read and every project listed, since a
freeze is kept in the registry and one that could not be read may hold it. A bounded or failed read of work says nothing
about a freeze and withholds nothing. It is then offered in the first project whose row can ask a start (presence
`Startable`, not retired): the home, then the projects chosen, then the rest. Stop and Restart are decided the same way
(`AgentOffers.Stop`, `AgentOffers.Restart`; Restart never while any row is frozen, a registry is unread or a project unlisted). One function (`GraphMenus.Start`)
makes the entry for the graph's menu, its list and the Held-up work view.

**Alternatives considered**: the agent's page's own rule, which offers Start to a stranded agent and to one open outside
Parley as well. The broker refuses or cannot carry out both, so a door that always fails is left out.

## R9. Reply stays off the graph

**Decision** (the owner, exchange #71, 2026-12-01): as R1 found, an exchange the graph draws never waits on the person, so
there is nothing to reply to there. Open at this exchange reaches the conversation, where Reply to this sits.

## R10. Held-up work on All Agents

**Decision**: a third way to list the agents on All Agents, beside By state and A to Z: **Held-up work**
(`/?tab=agents&by=held`). It lists `WorkNow.Stalled`: the agents `WorkNow.Build` draws with a stall, the one rule, read
from every project the console serves exactly as the graph reads them (`WorkReading`, shared by both pages), and filtered
for display by the page's project and search filters only. Alarmed stalls come first, as on the graph. Each agent's card
says why nothing is doing its work and offers Start it (R8) and Unfreeze where frozen; each exchange under it says its
project, conversation, exchange #N, who asked, what was asked (neutralised, cut at `WorkNow.GistShown`), how long it has
waited and whether it was collected, and offers Open at this exchange, Move to another conversation and Close its
conversation. Close goes to `Projects/Act?action=forceconclude`, the page Health already links for a stalled
conversation, which says what closing does and asks for a reason.

**Rationale**: the person's question is "is this still worth doing?", which needs the ask, the asker and the age. A link
per act keeps every confirmation where it is (SC-004). A view of the existing page, not a new page, because the owner
asked for it on All Agents and the page's refresh, filter and frame already fit.

**Layout**: a card per agent; on a phone each line's facts stack and its links wrap under them, each at least 48px tall;
where the card is 44rem or wider the links sit beside the facts. Each link's accessible name carries its conversation and
exchange, so a screen reader's list of links is not "Open, Open, Open".

## R11. Closing one exchange overtaken by events

**Finding**: there is no page, and no broker operation, that closes one exchange between two agents. SPEC.md §10.2's
`close_request` closes only a Request the person is a party to; the web offers it (Close without answering) only where the
person is the one waited on, so a Request the person sent and an agent holds has no door on the web, although the broker
would take it. Between agents, a Request is closed by its receiver or with its conversation. Not built, by the owner's
instruction: the view offers closing the conversation, and says that moving the exchange alone to a new conversation and
closing that one closes just it.

**Decision (the owner, exchange #71, 2026-12-01)**: a line whose Request the person sent also offers **Close without
answering**. It is a button that fills and submits the Inbox's existing Close form (`/Inbox?view=closed&handler=Close`,
`For` and `Exchange`), which the page holds outside the region it refreshes, as the conversation page holds its own: a form
inside the region would carry an antiforgery token that differs at every render, so the region would be swapped on every
refresh. It asks what the Inbox's path asks, which is nothing beyond pressing it, and lands on the Inbox's Closed view,
which says "Closed, and they have been told." and lists the exchange. The broker and every handler are unchanged.

## R12. The conversations list beside the pinned graph

**Finding**: at 1440px with the graph pinned, the list has about 24rem, and its five fixed columns need about 29rem before
the name gets any, so the name was one letter a line. The same rules and the same panel width are on main (044 changes
neither), so it happens there too. **Decision**: `.grid` is a size container and its narrow layout is a container query at
40rem rather than a viewport query, as `.dgrid` already does, so the list lays out by the room it has.

## R13. The calm cases, behind a switch

**Decision (the owner, exchange #71, 2026-12-01: "As an option that can be enabled? Perhaps?")**: Held-up work lists the
alarmed stalls only, unless the person turns on **Also list work that is waiting**. Then the calm agents the graph draws
quietly (waiting on somebody else, open outside Parley, left running by a node that is gone, turns nobody reports) follow
under **Waiting, not stalled**, each card edged in the outline colour on a lower surface, its words in the ordinary ink,
with no "not being worked on". The intro sentence and the tally count the stalls; the tally adds "N waiting". The switch is
a checkbox with `role="switch"` styled as Material 3's, its label the whole target, its note tied by `aria-describedby`.
The browser keeps it in local storage as `parley.held.calm`, as the graph's panel (`parley.graph`) and the menu
(`parley.nav`) are kept, and the page asks the fragment with `calm=true`.

**Rationale**: a switch rather than a fourth view, because the calm cases are context for the held-up ones. Never counted
as held up, so turning it on cannot make the By state link's number disagree with the view.

## R14. "N held up" on By state

**Decision (the owner, exchange #71, 2026-12-01)**: By state draws an empty slot beside the view toggle, and the page fills
it from `?handler=HeldCount` every 15 seconds, as Held-up work refreshes. The handler counts the agents the view lists with
its switch off under the same project and search, and draws a link in the error container colours, a warning glyph and "N held up", whose
accessible name adds "N agents are holding up work. Open Held-up work." Nothing at all is drawn when N is zero, so a calm
deployment has nothing to read past. A to Z and Held-up work itself draw no slot. A tick is skipped while a read is
still under way, as Held-up work's and the graph's are (FR-020), since each read reads every project. What each project's
agents owe is read within a bound, spent as FR-002 says: the agents whose state turns on the read first, then the others
not at work, then those at work, one exchange from each agent at a time.

## Open for the owner

- The approved list names "its full page `/Graph`". `/Graph` is the panel's fragment and has no page of its own; the menu
  is in the fragment, so it is in the panel wherever the panel is drawn.
