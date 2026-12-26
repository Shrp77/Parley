# Tasks 079

Each guard is seen to fail before its fix. Each step leaves the build green.

## Store and wire
- [x] T001 Migration 019: `held_utc`, `held_for`, `held_run` (D2). Test every combination of the old columns from a schema 18 store (SC-003).
- [x] T002 `AgentRepository`, `AgentRecord`, `MovedFolderRepository`: one reading of why an agent is held.
- [x] T003 The proto and `IParleyBrokerClient`: `Stop.now`, `CarryOn`, `Hold`, `Release`, `WAKE_OUTCOME_STOPPED` (D3).

## Broker and node
- [x] T004 `Stop` records and asks; `Start` clears and starts; both in one place with the rename, purge, retire and move paths.
- [x] T005 A stopped agent is started by nothing: message, poll, broker start, node join, memory coming free, a left process going (US2.1).
- [x] T006 `CarryOn` to the node (D4), with the race where the turn ends as it arrives.
- [x] T007 Cutting one agent off (D5).
- [x] T008 The node's union across projects (D6), with a broker that goes away and one that is served elsewhere.
- [x] T009 The safe restart on `Hold` and `Release` (FR-005).

## Surfaces
- [x] T010 Who is acted on, and the words (D7).
- [x] T011 The bar, the question and its page, the result line; without script (FR-009).
- [x] T012 The notices: stopping, stopped, other pages, a conversation (US3).
- [x] T013 One agent's page, the graph's menus, the held-up card, the row; Freeze gone.
- [x] T014 Phone and tablet, 44 px targets, measured in a browser (FR-010, SC-004).
- [ ] T015 The terminal: ticks, the menu, the question.
- [ ] T016 The command line and `parley-broker.ps1`.

## Documents and release
- [ ] T017 SPEC.md 9, 10.2, 11 and 14; docs, surfaces, the operator skill, the hooks' words. No *freeze* left (FR-011).
- [ ] T018 Version, every suite, the 3x Green review.
- [ ] T019 The website's agent, once it is on main.
