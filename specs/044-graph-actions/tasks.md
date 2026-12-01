# Tasks: Graph actions and stalled work

**Input**: `specs/044-graph-actions/` (plan.md, spec.md, research.md, data-model.md, contracts/menus.md)
**Tests**: required by the repository (every guard is held by a test, and each new guard is mutated and seen to fail).

## Phase 1: Setup

- [x] T001 Bump `VersionPrefix` to 0.65.14 in Directory.Build.props

## Phase 2: Foundational

- [x] T002 Carry the Request's message id on `OwedWork` and `WorkItem`, and `Stoppable` on `AgentPost`, in src/Parley.Client/Views/WorkNow.cs
- [x] T003 Read every project's wait-for graph on each refresh and pass it in `WorkInput.Waiting`; record the Request's id, in src/Parley.Web/Pages/Graph.cshtml.cs

## Phase 3: User Story 1 - See a stall at once (P1)

**Independent test**: an agent not running that owes two exchanges is drawn first, marked, with both exchanges.

- [x] T004 [US1] Add `AgentStall`, `WorkingAgent.Stalled`, `WorkNow.DrawnByProject`, the reasons of research R2, the order (alarmed stalls, at work, calm), the root's count and the stalled agent's taller box with no empty "now" box, in src/Parley.Client/Views/WorkNow.cs
- [x] T005 [US1] Read what every drawn agent owes (at work or stalled) via `DrawnByProject` in src/Parley.Web/Pages/Graph.cshtml.cs
- [x] T006 [US1] Draw a stalled agent (error colours, reason, OWES N line, HELD tags) and say it in the list, in src/Parley.Web/Pages/Graph.cshtml and src/Parley.Web/Brand/components.css
- [x] T007 [P] [US1] Tests for stalls, reasons, order, counts and `DrawnByProject` in tests/Parley.Client.Tests/WorkNowStallTests.cs
- [x] T008 [P] [US1] Fragment tests (stalled agent drawn, words, exchanges, never "stopped" for one open outside, nothing read for an agent owing nothing) in tests/Parley.Web.Tests/TheGraphsMenusTests.cs

## Phase 4: User Story 2 and 3 - Act on an agent and on a piece of work (P1, P2)

- [x] T009 [US2] The entries of each node's menu (contracts/menus.md) in src/Parley.Web/Pages/GraphMenus.cs
- [x] T010 [US2] Nodes as buttons (`pg-hit`), fold as a sibling, the SVG as a group, and each node's hidden menu with the Request form, in src/Parley.Web/Pages/Graph.cshtml
- [x] T011 [US3] The list after the picture gains each agent's and each exchange's entries in src/Parley.Web/Pages/Graph.cshtml
- [x] T012 [P] [US2] Fragment tests for each menu's entries, Stop and Restart only where the agent's page offers them, no Retire, Purge or Kill, no form that posts, in tests/Parley.Web.Tests/TheGraphsMenusTests.cs

## Phase 5: User Story 4 - A task and Parley (P3)

- [x] T013 [US4] Task menu (its link, the agent) and root menu (Inbox, each project's Health) in src/Parley.Web/Pages/GraphMenus.cs and src/Parley.Web/Pages/Graph.cshtml; tests in tests/Parley.Web.Tests/TheGraphsMenusTests.cs

## Phase 6: User Story 5 - Phone, tablet, keyboard (P1)

- [x] T014 [US5] The graph script: open on click, tap, Enter or Space; place beside the node or as a bottom sheet under 37.5rem; arrow keys, Escape, focus back to the node, close on a press outside or focus leaving; hold the refresh while open; capture the pointer only after a 4px drag; focus restored to a node after a refresh, in src/Parley.Web/Pages/Shared/_Layout.cshtml
- [x] T015 [US5] Menu, sheet, scrim and node focus styles in src/Parley.Web/Brand/components.css
- [x] T016 [P] [US5] Script guards read from the layout as code in tests/Parley.Web.Tests/TheGraphsMenusOpenAndCloseTests.cs

## Phase 7: Polish

- [x] T017 Screenshot round `044-graph-actions` (desktop and phone: stalled agents, an agent's menu, a work item's menu, the phone sheet) in tools/Parley.Screens/rounds/044-graph-actions/
- [x] T018 Mutate each new guard and watch its test fail; restore and touch
- [x] T019 Unit and smoke runs; hygiene check; CLAUDE.md's State line for 044

## Dependencies

T001 to T003 first. US1 (T004 to T008) before US2 (T010 builds on T006's markup). T014 and T015 after T010. T017 after
everything drawn.
