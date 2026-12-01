# Implementation Plan: Graph actions and stalled work

**Branch**: `044-graph-actions` (from `main` at 0.65.13) | **Date**: 2026-12-01 | **Spec**: [spec.md](spec.md)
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
3. **Version 0.65.14** (R7).

## Technical Context

**Language/Version**: C# 14 on .NET 10; Razor Pages; plain script in the layout
**Primary Dependencies**: existing only
**Storage**: none
**Testing**: xUnit v3 on MTP. Client.Tests (`WorkNowTests`), Web.Tests (the graph's fragment over a scripted broker,
and script guards read from the layout as code)
**Target Platform**: the web console on desktop, tablet and phone browsers
**Project Type**: web console, a client of the broker
**Performance Goals**: one extra operator read (the wait-for graph) per project per refresh while the panel is open
**Constraints**: nothing new posts; reading changes nothing; agent words drawn as text; the person seat, the facilitator
and retired agents are never drawn
**Scale/Scope**: the existing bounds (100 exchanges, 30 conversations per project; 3 held, 5 queued drawn per agent)

## Constitution Check

| Principle or boundary | How this feature stands |
|---|---|
| The specification is the product | SPEC.md says nothing about the graph's drawing; §11.6 ("an agent whose turns nobody reports is not stopped") and §14 (a stall is shown to the person) are followed, not changed. |
| No agent has authority over another | Untouched: every entry is the person's, through pages that already ask. |
| Destructive acts need a description and a deliberate act | Retire, purge and kill are not in the menu. Stop, Restart, Freeze and Unfreeze go to `Projects/Act`, which describes the act and asks. |
| `EveryActionHasADoorTests` | Only `action=` values `Act` already performs are linked. |
| `FormBindingTests` | No page model gains a bound property. The Request form is a GET to the conversation page, as the Agents page's New conversation is. |
| One composer, one message view | The menu holds no message box; naming a conversation is not one. |
| Framing and DNS rebinding | Unchanged. The panel is not drawn in an embedded page, as before. |
| Reading changes nothing | The wait-for graph and the record (whole, never latest-only) are operator reads that take no delivery. |

No violations.

## Project Structure

```text
specs/044-graph-actions/  spec.md plan.md research.md data-model.md quickstart.md contracts/menus.md tasks.md

src/Parley.Client/Views/WorkNow.cs        stalls: WorkInput.Waiting, AgentStall, WorkingAgent.Stalled, DrawnByProject,
                                          order, root counts, box heights; OwedWork/WorkItem carry the Request's id
src/Parley.Web/Pages/Graph.cshtml.cs      reads every project's wait-for graph; reads what drawn agents owe
src/Parley.Web/Pages/GraphMenus.cs        the entries of each node's menu, as links (new)
src/Parley.Web/Pages/Graph.cshtml         nodes as buttons; stalled styling; hidden menus; the list gains the entries
src/Parley.Web/Pages/Shared/_Layout.cshtml  the graph script: open, place, sheet, keys, focus, hold the refresh
src/Parley.Web/Brand/components.css       stalled node, node focus, menu and sheet
tests/Parley.Client.Tests/WorkNowStallTests.cs (new)
tests/Parley.Web.Tests/TheGraphsMenusOpenAndCloseTests.cs (new)
tests/Parley.Web.Tests/TheGraphsMenusTests.cs (new)
tools/Parley.Screens/rounds/044-graph-actions/ (scenario and shots)
Directory.Build.props                     0.65.14
```

**Structure Decision**: the drawing's facts stay in `WorkNow` (Parley.Client), where the terminal could use them; the
menu's entries are web links, so they are in Parley.Web beside the page.

## Complexity Tracking

None.
