# Tasks 074

Plan: [plan.md](plan.md). Watch each new test fail first. Unset every `PARLEY_` variable before a test run.

## The rule in writing

- [ ] T001 SPEC.md: §5's table, §5.3 (outcomes, how a to-do ends, what may be a to-do), §5.5, §5.6 (withdrawing, the list
  beside a message and in a reply, the link rule), §6, §9.2 DDL and trigger, §9.3, §10.1 (`clarify`), protocol and schema
  numbers. Sweep for every place that says only the person ends a request they have not answered.

## Core, store, broker, wire

- [ ] T002 `ExchangeOutcome.Withdrawn`, its token, `Exchange.Withdraw`, the shared problem enum with `Replied`.
- [ ] T003 Migration 017 and `MigrationSeventeenTests`: every outcome kept, ids and `sqlite_sequence` kept, key check clean,
  shape equal to SPEC.md, a failure part way leaves 16. The trigger refuses each case D4 names.
- [ ] T004 `Broker.ClarifyAsync(..., withdraw)`: one write; each refusal of User Story 4 stores nothing; no vote; a race with
  the person's close, Mark done or reply leaves one winner.
- [ ] T005 A Request to the role `human-user` counts a withdrawn exchange as User Story 1 needs (§5.5): decide by reading how
  the count is used, and write the reason in SPEC.md.
- [ ] T006 `proto/parley.proto`, `Wire.cs`, `BrokerClient`: the field, outcome and problem, appended, both ways.
- [ ] T007 The list: beside any message for the agent, once per conversation in a collection, own Requests only, 20 of 160
  characters with the rest counted; and in the replies of FR-015, never naming the ones just opened.

## The adapter

- [ ] T008 `parley_clarify`'s `withdraw`, refusal words, the reply. The words of D6 in the inbox and in FR-015's replies.
- [ ] T009 FR-013 and FR-014 in `ParleyInstructions` (the 4,096-character window must not grow: there is a test), in
  `parley_result`'s `todos` and in `parley_request`.

## The surfaces

- [ ] T010 `Reading`, `Inbox` (`Ending.Withdrawn`), `TodoEndings`, `Transcript`: *Withdrawn by orders*, when, why.
- [ ] T011 Web: the ending line on the request, the note not drawn as an entry, the chip, the Inbox's Closed list.
- [ ] T012 Terminal: the same line. `export` and `read_exchange` give the outcome and the note.
- [ ] T013 Every count and list of what waits on the person drops by one (User Story 1).

## Closing

- [ ] T014 `docs/`, `README.md`, the plugin's README and prose, `CLAUDE.md` State and `Directory.Build.props`.
- [ ] T015 Unit, then smoke. Three reviewers. The 3x Green gate. The website's agent asked.
