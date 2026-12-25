# Tasks 073: an agent closes its own request once the person has replied

Plan: [plan.md](plan.md). Watch each new test fail first. Unset every `PARLEY_` variable before a test run.

## The rule in writing (all stories)

- [x] T001 Apply [spec-change.md](spec-change.md) to SPEC.md: §5's table, §5.2, §5.3 (outcome table, roll-up, to-do
  endings), §5.5, §5.6, §6, §9.2 (DDL and trigger), §9.3, §10.1 (`clarify`), §11.6 (*Start it*), §18. Record the two open
  questions' answers once the person gives them.

## The store (US1, US2)

- [x] T002 Spike: a schema 15 fixture store; prove a rebuild of `exchanges` fails under `foreign_keys = ON` inside the
  migration's transaction, then passes with the migrator change below. Throw the spike away.
- [x] T003 Test, then `SchemaMigrator`: a migration whose first line is `-- parley: rebuilds a referenced table` runs with
  `foreign_keys = OFF` set before its transaction, ends with `PRAGMA foreign_key_check` (a row aborts it), and foreign keys
  are on again afterwards, even when it fails.
- [x] T004 Test (`MigrationSixteenTests`): a schema 15 store with open, complete, blocked, closed, settled and to-do exchanges
  upgrades to 16 with every row, id and `sqlite_sequence` kept, a clean `foreign_key_check`, the shape check clean, and a
  failure part way leaving schema 15. Then `016_requester_accepts.sql`: rebuild `exchanges` with `'accepted'` in the CHECK;
  drop and recreate every trigger that names `exchanges` (list them from `sqlite_schema`); recreate its indexes.
- [x] T005 Test: `tr_an_outcome_has_its_result` refuses `accepted` without the requester's Clarify at `closed_utc`, on an
  agent receiver, from the facilitator, and when `owed_by` was the receiver; allows D3's case. Then the trigger clause in 016.
- [x] T006 `ExchangeRow`/`ExchangeRepository`: read and write `accepted`; close at the note's instant in the caller's
  transaction.

## Core, broker and wire (US1, US2)

- [x] T007 Test, then `ExchangeOutcome.Accepted`, `OutcomeTokens`, and `Exchange.Accept(from, person)` with its refusals
  (`NotYourTurn`, `NotYourRequest`, `NotToThePerson`, `WithSettles`).
- [x] T008 Test, then `proto/parley.proto`: `ClarifyRequest.accept_reply`, `EXCHANGE_OUTCOME_ACCEPTED`,
  `TRANSITION_ERROR_CANNOT_ACCEPT`, `AcceptProblem`, `SayReply.cannot_accept`, `SayReply.accepted`; `Wire.cs` both ways.
- [x] T009 Test, then `Broker.ClarifyAsync(..., acceptReply)`: one transaction appends the note and closes; no turn flip, no
  depth change, no Result; each refusal stores nothing (count messages before and after).
- [x] T010 Test: the person's `close_request` and an accept racing leave one winner and one refusal `EXCHANGE_NOT_OPEN`.
- [x] T011 Test: a Request to the role `human-user` counts an accepted exchange as answered (§5.5); an accept does not void a
  poll; accepting the person's last to-do is their yes, any other accept votes nothing (§5.0, exchange #383).

## The adapter and the hook (US4)

- [x] T012 Test, then `parley_clarify`'s `accept_reply` argument, its description, the tool's paragraph, the refusal words
  (plan, "The adapter's words"), and a reply that says the exchange closed and nothing went back.
- [x] T013 Test (SC-005): the first 4096 characters of the server instructions are no longer than at 0.77.0. Then reword the
  in-window bullet and add the one-line bullet at the end.
- [x] T014 Test, then `plugins/parley/hooks/parley_waiting.py` `unfinished()` names `accept_reply`.

## The surfaces (US1, US3)

- [x] T015 Test, then `Reading.State` for `accepted`, and the closing note found from the record (the requester's Clarify at
  `closed_utc` of an `accepted` exchange), never from its words.
- [x] T016 Test, then `Inbox` (`Ending.Accepted`, "Closed by orders" under Closed) and `TodoEndings` (`TodoEndKind.Accepted`;
  `TodoIcons` gives it the Check icon).
- [x] T017 Test, then `_Conversation.cshtml`: *Closing note* as the note's type, the pill under it (`p.todo-state.done`,
  "Closed by orders · Dec 23, 06:52", the full sentence as its title), the meta line's state, and no *Waiting on you*.
- [x] T018 Test, then the terminal: the transcript's line under the note and `ConversationsRegion`'s state.
- [x] T019 Test: `NotWorkingHere` offers *Start it* for an agent's own Request to the person after the person's reply, and not
  while it waits on the person in another exchange here. Then `Why`'s words for this case ("It read your reply on exchange #N
  ... and owes the next word on its own request."), web and terminal.
- [x] T020 If feature 071 has merged: `ChipOf` maps `accepted` to `#N · Closed` with the Done icon. If not, leave a line in
  071's plan.

## Version and proof

- [x] T021 `VersionPrefix` 0.78.0, `ProtocolVersion.Current` 0.31, SPEC.md §18 (0.31, schema 16), CLAUDE.md's State line.
- [x] T022 Screens: a round in `tools/Parley.Screens/rounds/073-accept/` with the (a) and (b) states, at 1280 and 390, dark and
  light, compared with the approved mockups.
- [ ] T023 `pwsh scripts/test.ps1 -Build`, then `-Category Smoke`; the migration tried on a copy of a large store; the 3x Green
  gate; the website's agent asked through Parley; after the merge, install with `install.ps1 -Force -Hidden`.
