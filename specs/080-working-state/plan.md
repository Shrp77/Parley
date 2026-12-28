# Plan 080: a conversation says when it is being worked on, and a phone has more room

Spec: [spec.md](spec.md). Tasks: [tasks.md](tasks.md). Approved look (untracked, main checkout): `.scratch-416-r2/416-r2-*.png`, with
the build notes in `.scratch-416-r2/developer-notes-r2.md` and the state rules in `.scratch-416/developer-notes.md`. Where the
spec differs from either, the spec holds.

## Decisions

**D1. The broker answers who works where; the rule is one pure function in `Parley.Core`.** The filter and the archive acts work
across pages, so a client cannot decide them. The function takes the open requests an agent holds, whether it is busy, and its
linked tasks. The broker uses it for the list. `WorkHere` in `Parley.Client` uses the same one for the conversation page and the
terminal, and keeps deciding which request the strip stands on.

**D2. The linked task that ended** is kept in `BrokerRuntime` beside the background work, per agent, until the turn of FR-001 (c)
ends. It is bounded as the task words are. It is dropped with the agent's registration, and never stored.

**D3. The wire.** `ConversationSummary` gains the agents at work and whether it waits on the person; the list request gains the
filter; an agent's row gains the links of work that just ended and when it stopped. Protocol 0.38. No schema change.

**D4. The archive acts decide in the broker**, in the same step that archives, so nothing begins between the look and the act that
it could have seen. Bringing back is unchanged.

**D5. The layout.** A phone's top bar and the side menu open the same panels: one panel each, two places for its button, one drawn.
`interactive-widget=resizes-content` goes in the viewport tag. The bar of pages hides by focus, not by the window's height.

**D6. Not connected.** The dot was the only sign of the connection, so its removal and *Not connected* land together.

**D7. Two branches for the build.** The layout (User Story 4) touches no broker code and is built beside the rest, then merged into
this branch. One pull request.

**D8. Version** 0.86.0.
