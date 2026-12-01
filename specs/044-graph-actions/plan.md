# Implementation Plan: Graph actions and stalled work

**Branch**: `044-graph-actions` (from `main` at 0.65.13, main merged in at 0.66.0) | **Date**: 2026-12-01 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/044-graph-actions/spec.md`

## Summary

Two changes to the web console's graph, both in the console and the client library. No wire, store or protocol change.
From [research.md](research.md):

1. **The graph draws stalled agents** (R1, R2). Each project's wait-for graph is read on every refresh, not only when an
   agent is at work, so an agent that owes an open exchange is found whatever it is doing. `WorkNow` draws it first, in
   the error colours, with a reason in the console's existing marks and "owes N, not being worked on". Waiting on
   somebody else, or turns nobody reports, are drawn calmly and never called stopped (SPEC.md §11.6).
2. **Every node opens a menu** (R3 to R6). The picture's nodes become buttons; each has a menu in the fragment, drawn
   hidden, holding only links to existing pages and the one existing GET form that names a new conversation. The
   layout's graph script opens it beside its node, or as a bottom sheet on a phone, handles the keyboard and focus, and
   holds the refresh while it is open.
3. **Start it on a stalled agent** (R8), decided by the owner in exchange #71: a link to the existing Start page, offered
   only where a start can be asked (`AgentOffers.Start`). **Reply stays off the graph** (R9), decided the same day.
   **Every act on an agent is one agent-wide decision** (FR-025): `WorkNow.Build` computes `AgentOffers` from every
   project's row before the filter chooses what is drawn, and holds it as `WorkingAgent.Offers`; `AgentPost` keeps only
   the project, the name and its freeze. Start never while any row is frozen, open outside Parley, left running or
   running; Stop from the first project whose own row is free; Restart where Stop is, never while any row is frozen;
   neither Start nor Restart while any project's registry could not be read (`Offers.Unread`) or a project could not be
   listed (`Offers.Unlisted`), said in the menu and on the card only where one was withheld (`Offers.Withheld`);
   Freeze or Unfreeze per row; the links in `Offers.Home` (working, then presence rank, then owes most), named for it. `GraphMenus` and `_HeldUpCard` read every act
   there, and `OfferedActsReadOneDecisionTests` fails a member of the web console that reads an agent's rows outside the
   few it names with a reason. The agent's box and fold are keyed by `WorkingAgent.Key`, its identity and machine.
4. **Held-up work on All Agents** (R10): a third way to list the agents, every stalled agent across every project, grouped
   by agent, each exchange with its project, conversation, number, asker, ask and wait, and links to open it, move it, close
   its conversation (force-conclude, with its confirmation) or start or unfreeze its agent. Stalled is `WorkNow.Stalled`,
   the graph's own rule; the reads are one class, `WorkReading`, that both pages call. Nothing closes a single exchange
   between agents, and nothing is added for it (R11).
5. **The conversations list lays out by its own width** (R12), so the pinned graph no longer squeezes its names.
6. **The owner's three answers about Held-up work** (exchange #71, 2026-12-01; R11, R13, R14):
   - **Close without answering** on a line whose Request the person sent (`GraphMenus.ClosesWithoutAnswering`): a button
     that submits the Inbox's existing Close form (`/Inbox?view=closed&handler=Close`, SPEC.md §10.2's `close_request`),
     held by the page outside the refreshed region, as the conversation page holds its own. Nothing new on the broker.
   - **A switch, off by default,** "Also list work that is waiting": with it on, `OnGetHeldUpAsync(calm: true)` keeps the
     calm stalls, drawn after the alarmed ones under "Waiting, not stalled" (`_HeldUpCard`, one card for both). Kept in
     local storage as `parley.held.calm`, as `parley.graph` and `parley.nav` are.
   - **"N held up" on By state**: `OnGetHeldCountAsync` counts what the view lists with its switch off, under the same
     project and search, and draws `_HeldLink`, or nothing at all.
7. **Version 0.66.1** (R7).

## Technical Context

**Language/Version**: C# 14 on .NET 10; Razor Pages; plain script in the layout
**Primary Dependencies**: existing only
**Storage**: none
**Testing**: xUnit v3 on MTP. Client.Tests (`WorkNowTests`), Web.Tests (the graph's fragment over a scripted broker,
and script guards read from the layout as code)
**Target Platform**: the web console on desktop, tablet and phone browsers
**Project Type**: web console, a client of the broker
**Performance Goals**: one extra operator read (the wait-for graph) per project per refresh while the panel is open; the
Held-up work view costs the graph's reads, every 15 seconds, only while it is the view shown; By state's "N held up" link
costs the same reads, every 15 seconds, only while By state is shown
**Constraints**: nothing new posts; reading changes nothing; agent words drawn as text; the person seat, the facilitator
and retired agents are never drawn
**Scale/Scope**: the existing bounds (100 exchanges, 30 conversations per project; 3 held, 5 queued drawn per agent)

## Constitution Check

| Principle or boundary | How this feature stands |
|---|---|
| The specification is the product | SPEC.md says nothing about the graph's drawing; §11.6 ("an agent whose turns nobody reports is not stopped") and §14 (a stall is shown to the person) are followed, not changed. |
| No agent has authority over another | Untouched: every entry is the person's, through pages that already ask. |
| Destructive acts need a description and a deliberate act | Retire, purge and kill are not in the menu. Stop, Restart, Freeze and Unfreeze go to `Projects/Act`, which describes the act and asks. |
| `EveryActionHasADoorTests` | Only `action=` values `Act` already performs are linked: `start`, `unfreeze` and `forceconclude` are. |
| `FormBindingTests` | No page model gains a bound property. The Request form is a GET to the conversation page, as the Agents page's New conversation is. The switch reaches `OnGetHeldUpAsync` as a `[FromQuery]` parameter. Close without answering posts the Inbox's own form, whose `For` and `Exchange` are already `[FromForm]`. |
| Nothing new acts | Close without answering is the Inbox's existing Close (`close_request`), with what that path already asks; nothing is added on the broker or to any handler (the owner, exchange #71). |
| One composer, one message view | The menu holds no message box; naming a conversation is not one. |
| Framing and DNS rebinding | Unchanged. The panel is not drawn in an embedded page, as before. |
| Reading changes nothing | The wait-for graph and the record (whole, never latest-only) are operator reads that take no delivery. |

No violations.

## Project Structure

```text
specs/044-graph-actions/  spec.md plan.md research.md data-model.md quickstart.md contracts/menus.md tasks.md

src/Parley.Client/Views/WorkNow.cs        stalls: WorkInput.Waiting, AgentStall, WorkingAgent.Stalled, DrawnByProject,
                                          order, root counts, box heights; OwedWork/WorkItem carry the Request's id and
                                          sender; AgentOffers, WorkingAgent.Key; Stalled, Gist and Waited for the Held-up view
src/Parley.Web/Pages/WorkReading.cs       the reads both pages draw from: registries, wait-for graphs, what drawn agents owe (new)
src/Parley.Web/Pages/Graph.cshtml.cs      reads through WorkReading
src/Parley.Web/Pages/GraphMenus.cs        the entries of each node's menu, as links (new); Start and a held-up exchange's links
src/Parley.Web/Pages/Index.cshtml(.cs)    the Held-up work view: the by=held toggle, the HeldUp handler, its refresh
                                          the calm switch, the Inbox's Close form, the HeldCount handler and By state's slot
src/Parley.Web/Pages/Shared/_HeldUp.cshtml  the view: its sentences, the alarmed cards, the calm ones under their heading (new)
src/Parley.Web/Pages/Shared/_HeldUpCard.cshtml  one agent's card, alarmed or calm, with Close without answering (new)
src/Parley.Web/Pages/Shared/_HeldLink.cshtml  By state's "N held up" link (new)
src/Parley.Web/Pages/Graph.cshtml         nodes as buttons; stalled styling; hidden menus; the list gains the entries
src/Parley.Web/Pages/Shared/_Layout.cshtml  the graph script: open, place, sheet, keys, focus, hold the refresh
src/Parley.Web/Brand/components.css       stalled node, node focus, menu and sheet; the Held-up work cards; .grid as a container
tests/Parley.Client.Tests/WorkNowStallTests.cs (new)
tests/Parley.Web.Tests/TheGraphsMenusOpenAndCloseTests.cs (new)
tests/Parley.Web.Tests/TheGraphsMenusTests.cs (new)
tests/Parley.Web.Tests/HeldUpWorkTests.cs (new)
tools/Parley.Screens/rounds/044-graph-actions/ (scenario and shots)
Directory.Build.props                     0.66.1
```

**Structure Decision**: the drawing's facts stay in `WorkNow` (Parley.Client), where the terminal could use them; the
menu's entries are web links, so they are in Parley.Web beside the page.

## Complexity Tracking

None.
