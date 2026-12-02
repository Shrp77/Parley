# Tasks: A Result can hand the person things to do

**Input**: `specs/045-result-todos/` (spec, plan, research, data-model, contracts)
**Tests**: required by the repository (every guard is tested and mutated).

## Phase 1: Setup

- [x] T001 Bump `VersionPrefix` to 0.67.0 in Directory.Build.props and the protocol to 0.23 in src/Parley.Core/ProtocolVersion.cs, with SPEC.md §18
- [x] T002 Add `repeated string todos = 6` to `ResultRequest`, `repeated TodoOpened todos = 9` to `SayReply` and the `TodoOpened` message in proto/parley.proto

## Phase 2: Foundational

- [x] T003 Add `ResultTodos` (group `todo-<N>`, `GroupFor`, `RaisedBy`, `Most = 10`, `LongestLine = 300`, `Check`) in src/Parley.Core/ResultTodos.cs
- [x] T004 Skip to-do groups in `GetRoleProgressAsync` in src/Parley.Store/ExchangeRepository.cs

## Phase 3: User Story 1 - What the person must do waits for them (P1)

**Independent test**: a Result with to-dos opens one exchange per line, agent to person, in the Result's conversation.

- [x] T005 [US1] Take `todos` in `Broker.ResultAsync` and open them in the Result's transaction in `SayAsync`; refuse from the person; reuse an open duplicate; carry them on `SayOutcome` in src/Parley.Broker/Broker.cs and src/Parley.Broker/SayOutcome.cs
- [x] T006 [US1] Pass `todos` through and return them in src/Parley.Server/AgentsService.cs; nudge the person when any opened
- [x] T007 [US1] Add the `todos` parameter and reply fields to `parley_result` in src/Parley.Mcp/ParleyTools.cs
- [x] T008 [P] [US1] Mark a to-do on `WaitingQuestion`, `Delivered` and `InboxRow` in src/Parley.Client/Seating/WaitingOnYou.cs, WaitingOnThePerson.cs, Delivered.cs, Inbox.cs
- [x] T009 [P] [US1] Say beneath a to-do's Request that it is one, and from which exchange, in src/Parley.Client/Rendering/Reading.cs (shared by the terminal transcript and the conversation page)
- [x] T010 [US1] Label a to-do row in src/Parley.Web/Pages/Inbox.cshtml
- [x] T011 [US1] Tests: tests/Parley.Broker.Tests (opening, limits, person refused, duplicate, retry, role count), tests/Parley.Server.Tests (wire), tests/Parley.Mcp.Tests (tool), tests/Parley.Client.Tests (derivations, role line)

## Phase 4: User Story 2 - The person marks a to-do done (P1)

**Independent test**: from both surfaces, Mark done closes the to-do with the person's done Result.

- [x] T012 [US2] Add `SeatVoice.MarkDoneAsync` (outcome done, words "Done.") in src/Parley.Client/Seating/SeatVoice.cs
- [x] T013 [US2] Add `OnPostDoneAsync` and the Mark done form in src/Parley.Web/Pages/Inbox.cshtml(.cs); style in wwwroot
- [x] T014 [US2] Add Alt+d *Mark a to-do done* in the transcript (src/Parley.Terminal/ShellCommands.cs, Shell.cs) and the Inbox dialog (src/Parley.Terminal/InboxWindow.cs)
- [x] T015 [US2] Tests: tests/Parley.Web.Tests (Inbox mark done), tests/Parley.Terminal.Tests (drawn key, done sent)

## Phase 5: User Story 3 - Agents are told to use it (P1)

- [x] T016 [P] [US3] One bullet in src/Parley.Mcp/ParleyInstructions.cs; the tool description in src/Parley.Mcp/ParleyTools.cs
- [x] T017 [P] [US3] plugins/parley/commands/write-peers.md and plugins/parley/skills/parley-operator/SKILL.md

## Phase 6: Polish

- [x] T018 SPEC.md §5.3, §9.2, §10.1, §18; README.md and docs/; CLAUDE.md state line
- [x] T019 Screenshot round tools/Parley.Screens/rounds/result-todos and look at the shots
- [x] T020 Mutate each new guard, run `pwsh scripts/test.ps1` and the smoke run, hygiene grep, commit, push

## Phase 7: Marking the last to-do done answers the closure poll (owner, 2026-12-01, option b)

- [x] T021 Tests first, seen to fail: tests/Parley.Broker.Tests/ResultTodoTests.cs (last closes or records yes, not the last, no poll, other outcome, a question, an answer given, another conversation) and tests/Parley.Server.Tests/MarkingTheLastTodoDoneAgreesToCloseTests.cs (over the wire)
- [x] T022 `Broker.AgreeOnTheLastTodoAsync` in the Result's transaction; `ExchangeRepository.ConversationOfLastTodoAsync`, `ConversationRepository.IsWaitingOnAsync`
- [x] T023 Mark done says it (`ResultTodos.AgreesToClose`) in src/Parley.Web/Pages/Inbox.cshtml and src/Parley.Terminal/MarkingDone.cs
- [x] T024 SPEC.md §5.0, §5.3, §17 Q18; this feature's spec, plan, research, data model and quickstart; docs

## Phase 8: Gate round 1 (lenses 1, 2 and 3 on 9b81fbe6)

- [x] T025 The yes only when the person is party to no other open exchange there (lens 2, scenarios A and B)
- [x] T026 A to-do admission refuses is named in the reply and the Result is kept (lens 1: retired sender, open pair cap)
- [x] T027 A Result to the facilitator's question carries no to-dos; to-do lines read once, stopping past the cap
- [x] T028 The terminal room, its list and the pickers mark a to-do (FR-007); a closed to-do offers no Mark done
- [x] T029 The person's surface is told of a to-do on a Result to another agent (test); the web note's exchange opens in place

## Phase 9: Gate round 2

- [x] T030 Each to-do moves on its own: `RequestGroups.IsRole` in the move's preview and move and in `MovePicking` (lens 1)
- [x] T031 The facilitator check runs after the transition, so a stranger is told only NotAParticipant (lens 2)
- [x] T032 Lens 3 lows: the reply note's order, the cap no deployment sets said plainly, docs naming any Request from Parley, remarks

## Dependencies

T001–T004 before everything; US1 before US2 (Mark done needs a to-do to show); US3 independent.
