# Tasks: A repository that moved

## Phase 1: hold, never retire

- [x] T001 Migration 014 and the store's reads and writes, with an upgrade test that keeps a schema 13 store's rows
- [x] T002 The node looks for every folder it starts an agent in, and tells missing from can't be opened
- [x] T003 The broker stores when a folder was first missing, keeps it over a restart, and clears it when the folder is right
- [x] T004 Remove `ReportWorkspaceGone`, the retirement and the disk rules
- [x] T005 Waiting work starts by itself once enrolled elsewhere, in every project, and not when frozen

## Phase 2: the move

- [x] T006 Begin and cancel in the store and the broker; unfreezing cancels; a lapse leaves a move alone
- [x] T007 The setup report carries the folder; the broker ends a move when it is another one
- [x] T008 Safe or not, from the process, the sessions and the freeze
- [x] T009 One move over every project (`AgentMoving`), refused to an agent
- [x] T010 Rename, purge and retirement while a move stands
- [x] T011 On Windows, the folder can be moved the moment it is said to be safe

## Phases 3 to 5: the screens, after the owner approves the mockups

- [x] T012 The words, once
- [x] T013 The web console
- [x] T014 The terminal and `parley agents`

## Phase 6

- [x] T015 SPEC.md §9.2, §10.2, §11.6, §14; `docs/operating.md`; the operator skill; version 0.73.0
- [ ] T016 Review gate, CI, pull request
- [ ] T017 Tell the website's agent what changed for its FAQ entry
