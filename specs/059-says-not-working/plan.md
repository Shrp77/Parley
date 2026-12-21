# Plan: feature 059

Web console and `Parley.Client` views, and two faults in how the node dates the end of a long turn, which the notice would have
shown. Version 0.70.27.

## Who is not working

`Views/NotWorkingHere.cs` decides it, beside `Activities.WorkingOn`, from the conversation's export, the wait-for graph and every
project's registry. `TurnsElsewhere` already reads those registries for each draw, at the same time and for a second at most. It gains
`ReadAsync`, which also returns each project's rows, or none for one that could not be read. `AddAsync` becomes a call to it.

An agent is drawn when:

1. an open exchange of this conversation waits on it, and the waiter is the person's seat;
2. the latest message to it on that exchange has `DeliveredUtc`;
3. `WorkNow.AtRest`, the graph's own stall rule asked of all its rows, says nothing is doing the work: not at work in any project, no
   background task, not outside Parley, turns reported where it is running;
4. it waits on nobody in this conversation. A to-do does not count, told by `ResultTodos.IsTodo` on its exchange;
5. its message was read, and its last turn ended, more than ten seconds ago;
6. it is not retired in this project;
7. where its process is attached, a turn is known to have ended since it read the message.

**A project that could not be read is said, never passed over**, whether its broker is down or slow: a connection refused on Windows takes
longer than the pages wait, so the two are not told apart. An attached agent may be in a turn that project asked for, so it "may not be
working", with no button. One nothing runs is "not working, and can't be started now", because a freeze there is not known.

**The end of a turn is when the agent finished** (`TurnReporter`, `ResidentAgent`). A broker dates it from the start and the time the turn
ran. A turn past the node's patience was reported with the patience for its length, so rule 7 hid an agent that read the message later than that in
its turn. And a turn queued behind another, or given while
the agent was in one of its own, took that turn's result for its own end: `ResidentAgent.GivenTurnSettledAsync` asks whether the agent is in a turn
instead. A broker takes the end of a turn it holds as running however long it ran, where it ignored one longer than a day.

**Why not the graph's calm "waiting on"**: that counts every exchange anywhere, so a to-do left for the person would hide the notice for
as long as it stayed open. The notice says "not working", which is so whoever the agent waits on elsewhere. It does not say the
work is held up, which is `WorkNow.Stalled`'s to say.

## Whether it can be started

`AgentOffers` stays the one decision. It gains `Turn`: an agent attached under a node and at rest, with the guards Start has, because a
person's Start gives such an agent a turn (`BrokerRuntime.RequestAttention`). The notice offers `Start ?? Turn`, asked in this
conversation's project first. The graph's menus do not change.

## Starting, and a start that did not take

`StartsAsked`, a singleton in `Parley.Web`, holds when a person asked for each agent, by what makes it one agent in every project. It is kept on the server so a
reload, a second window and a page with no script agree. `Starting` for one minute; after that "did not work" until a turn
has run since, it is asked again, or an hour passes. Nothing is stored: a console that restarts forgets it and says "is not working".

## The page

- `_Conversation.cshtml` draws the notice after the working tiles: `<li class="turn notworking">`, with the mockups' markup and styles.
- The button is `type="submit"` with `form="start-agent"`. The form is outside the followed region, so its token does not change the
  region's digest. `OnPostStartAsync` decides again, asks, and redirects to the conversation.
- The script posts through `window.parleyPost`, then reads the conversation at once. After a redraw it puts the focus back and tells
  `#not-working-said` (`role="status"`, outside the region) what changed.
- `newest()` skips `.filtered-out`.

## The graph

`WorkPicture` gains `Outside`: the agents at work that the filter left out, each with a project. `Graph.cshtml` draws the notice
under the filter. `data-pg-all` takes the filter off in the panel's script. The graph posts nothing.

## The Inbox

`Inbox.cshtml`'s label for an outcome that is not known becomes "May not have been sent", as the conversation's is.
