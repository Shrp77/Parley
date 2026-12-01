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
| frozen in any project | ■ | frozen | yes |
| left running by a node that is gone | ◇ | left running by a node that is gone, Parley cannot tell whether it is working | no |
| open outside Parley | ◇ | open outside Parley, Parley cannot tell whether it is working | no |
| stranded (its machine's node is gone) | ■ | stranded, its machine's node is gone | yes |
| waiting on another participant, nothing sent to it left uncollected | ● | waiting on *who* | no |
| running, turns not reported | ● | running, whether it is working is not known | no |
| running, last turn ended on refused permissions | ■ | stopped, N permissions refused | yes |
| running and idle | ■ | idle | yes |
| not running | ■ | not running | yes |

An alarmed stall's box says **OWES N · NOT BEING WORKED ON**; a calm one says **OWES N**. Alarmed stalls sort first,
then agents at work, then calm ones.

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

**Decision**: 0.65.14, a patch: shipped behaviour of the console changes; nothing on the wire. PR #119 may merge first and
take 0.66.0, so the number is checked at merge.

## Open for the owner

- **Reply on a piece of work** is in the approved list but never applies: the graph draws exchanges whose next word is the
  agent's (R1), and an exchange has one edge. Not built. If wanted, the graph would need to draw questions that wait on
  the person.
- **Start on a stalled agent** is not in the approved list. Not built; Open its page, the first entry, offers Start behind
  its confirmation.
- The approved list names "its full page `/Graph`". `/Graph` is the panel's fragment and has no page of its own; the menu
  is in the fragment, so it is in the panel wherever the panel is drawn.
