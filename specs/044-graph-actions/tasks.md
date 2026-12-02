# Tasks: Graph actions and stalled work

**Input**: `specs/044-graph-actions/` (plan.md, spec.md, research.md, data-model.md, contracts/menus.md)
**Tests**: required by the repository (every guard is held by a test, and each new guard is mutated and seen to fail).

## Phase 1: Setup

- [x] T001 Bump `VersionPrefix` to 0.65.14 in Directory.Build.props

## Phase 2: Foundational

- [x] T002 Carry the Request's message id on `OwedWork` and `WorkItem`, and Stop and Restart on `AgentOffers`, in src/Parley.Client/Views/WorkNow.cs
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

## Phase 8: The owner's decisions of 2026-12-01 (exchange #71)

- [x] T020 Record Reply off the graph and Start on a stalled agent as decided, and the Held-up work view, in spec.md, plan.md, research.md, data-model.md and contracts/menus.md
- [x] T021 `AgentOffers.Start`, `OwedWork.From` and `WorkItem.From`, `WorkNow.Stalled`, `Gist` and `Waited` in src/Parley.Client/Views/WorkNow.cs; tests in tests/Parley.Client.Tests/WorkNowStallTests.cs
- [x] T022 `GraphMenus.Start` (on the agent's menu and its list, a stalled agent only) and `GraphMenus.HeldUp` in src/Parley.Web/Pages/GraphMenus.cs; tests in tests/Parley.Web.Tests/TheGraphsMenusTests.cs
- [x] T023 Move the graph's reads into src/Parley.Web/Pages/WorkReading.cs and read through it from src/Parley.Web/Pages/Graph.cshtml.cs, recording the Request's sender
- [x] T024 The Held-up work view: the `by=held` toggle, `OnGetHeldUpAsync`, src/Parley.Web/Pages/Shared/_HeldUp.cshtml, its refresh in src/Parley.Web/Pages/Index.cshtml, and its styles in src/Parley.Web/Brand/components.css
- [x] T025 [P] Tests for the view (who is listed, each line's facts and links, nothing posts, an agent at work left out, an unread project named) in tests/Parley.Web.Tests/HeldUpWorkTests.cs
- [x] T026 The conversations list lays out by its own width (`.grid` a size container), in src/Parley.Web/Brand/components.css
- [x] T027 Screenshot steps for the Held-up work view (desktop, tablet, phone) and the stalled agent's menu with Start it, in tools/Parley.Screens/rounds/044-graph-actions/
- [x] T028 Mutate each new guard and watch its test fail; unit and smoke runs; hygiene check

## Phase 9: The owner's answers about Held-up work (exchange #71, 2026-12-01)

The owner decided: (1) yes, the person's own held-up Request gets Close without answering, through the existing
`close_request` and its existing form, nothing new on the broker; (2) "As an option that can be enabled? Perhaps?": a switch,
off by default, that also lists the calm cases, drawn as calm and remembered by the browser; (3) yes, By state shows a
"N held up" link when anything is held up, and nothing when nothing is.

- [x] T029 Record the three decisions in spec.md (US6 scenarios 7 to 9, FR-017, FR-019, FR-022 to FR-024, Assumptions), plan.md, research.md (R11, R13, R14), data-model.md, contracts/menus.md and quickstart.md
- [x] T030 `GraphMenus.ClosesWithoutAnswering` (the person's own Request only) in src/Parley.Web/Pages/GraphMenus.cs
- [x] T031 One card for alarmed and calm agents, with Close without answering as a button, in src/Parley.Web/Pages/Shared/_HeldUpCard.cshtml; the view's sentences and the calm heading in src/Parley.Web/Pages/Shared/_HeldUp.cshtml
- [x] T032 `OnGetHeldUpAsync(calm)`, `OnGetHeldCountAsync`, `HeldUpView.Alarmed` and `Waiting`, `HeldUpCard`, `HeldUpCount` in src/Parley.Web/Pages/Index.cshtml.cs; `_HeldLink.cshtml`
- [x] T033 The switch, the Inbox's Close form outside the refreshed region, its script, the remembered setting (`parley.held.calm`), the tally that counts stalls apart from waiting work, and By state's slot and its refresh, in src/Parley.Web/Pages/Index.cshtml
- [x] T034 The switch (Material 3), the calm card, the link, a fourth line link's layout and 48px phone targets in src/Parley.Web/Brand/components.css
- [x] T035 [P] Tests in tests/Parley.Web.Tests/HeldUpWorkTests.cs: Close offered on the person's own Request and not an agent's, the form is the Inbox's, the calm cases only with the switch and drawn calm, the link's count, address and absence
- [x] T036 Screenshot steps (website open outside Parley; Close without answering; the switch on desktop, tablet and phone; By state's link on all three; the Inbox after a close) in tools/Parley.Screens/rounds/044-graph-actions/
- [x] T037 Mutate each new guard and watch its test fail; unit and smoke runs; hygiene check
- [x] T038 One agent-wide decision of what an agent may be offered (`AgentOffers`, FR-025), read by every act on the graph's menu, its list and Held-up work; boxes and folds keyed by `WorkingAgent.Key`; conversation names neutralised where drawn (FR-026); tests in tests/Parley.Client.Tests/WorkNowStallTests.cs, tests/Parley.Web.Tests/AnAgentsActsAreDecidedAcrossProjectsTests.cs and tests/Parley.Web.Tests/OfferedActsReadOneDecisionTests.cs
- [x] T039 No Start or Restart while any project could not be read, said in the menu and on the card (FR-025); Held-up work inside a project with nothing held up says so (FR-027); the scan finds a read's enclosing member by its extent
- [x] T040 Only a registry that could not be read, or a project the list of projects left out, withholds Start and Restart (FR-025); the line only on an agent that would have had one, neutralised

## Dependencies

T001 to T003 first. US1 (T004 to T008) before US2 (T010 builds on T006's markup). T014 and T015 after T010. T017 after
everything drawn.
