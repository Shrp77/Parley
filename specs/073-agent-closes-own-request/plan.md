# Plan 073: an agent closes its own request once the person has replied

Spec: [spec.md](spec.md). SPEC.md change draft: [spec-change.md](spec-change.md). Tasks: [tasks.md](tasks.md).
Mockups (untracked, dark theme, main's header): `C:\DevHell\Github\Parley\.scratch-379\shots\` —
`today-1280.png`/`today-390.png` (what happens now), `accepted-1280.png`/`accepted-390.png` (a), `start-it-1280.png`/
`start-it-390.png` (b). Built by `.scratch-379\gen.py` from a page the console drew, with `src/Parley.Web/Brand`'s CSS.

## Decisions, and why

**D1. The outcome is `accepted`.** It is a rolled-up exchange outcome, like `settled`: the requester took the person's reply
as the end of its own Request. No Result is written for it. Other names were weighed:

- `concluded` collides with the `conclude` operation, and §10.2 warns against two operations or states sharing a word.
- `closed` is already the person's own close, and the broker's.
- `withdrawn` says the work was dropped, which is usually the opposite of what happened.
- `ended` is true but says nothing about who decided.

The person sees *Closed by orders*: the person chose that word on exchange #379. The token stays `accepted`, so it
is not confused with the person's own `closed`.

**D2. The tool is a flag on `parley_clarify`: `accept_reply: true`.** Not a new tool, and not a Result.

- The agent is already holding `parley_clarify` at this moment: its turn on its own Request is a Clarify, and the agent in
  the other project reached for exactly that. A flag in the tool it is about to call is the one it will see.
- A Result stays the receiver's. §5's table, §6's invariant and the store trigger `tr_an_outcome_has_its_result` all say a
  Result comes from the receiver; letting the requester write one would bend all three. A Clarify from the requester, on its
  own turn, is already allowed, so the note needs no new message kind and no change to `messages`.
- A new tool was rejected: one more tool in every agent's list, for a case most turns never meet, with a name that must not
  sound like the person's `close_request` or the conversation's `conclude`.

**D3. Only an agent's own Request to the person, after the person's reply.** The condition is: the caller is the requester,
the receiver is the person seat, the requester is not the facilitator, and `owed_by` is the requester. On such an exchange,
only the person's reply moves the turn to the agent (`settles` hands back only the person's own Requests), so "the person
replied" and "it is the agent's turn" are the same fact, and the broker needs no new record to know it.

**D4. Agent-to-agent Requests stay out.** I looked at allowing the same move between agents, when the receiver has asked
back, and argue against it:

- Between agents, the receiver's Clarify is a question: it needs something to go on. If the requester could close the
  exchange there, it would decide for the receiver what its work came to. That is what §5.6 and principle 2.5 refuse.
- Nothing strands. An agent receiver can always send its own Result, and the requester can answer the question. The trap
  this feature fixes exists only because the person replies through a box, not a tool that names an exchange.
- One rule that names the person is simpler to state and to check than one that splits agents by who asked back.

If agents ever need to withdraw a Request, that is a different feature with its own word.

**D5. The note is required, and the broker never reads it.** It is drawn as the last message of the exchange and is what the
person reads. It is bounded like any Clarify (rule 8.4). How the exchange ended is read from the outcome alone (§13).

**D6. A to-do may be accepted.** A to-do is an agent's Request to the person, and the person may answer one in words (§5.3),
which gives the same empty turn. The person agreed on exchange #379. Accepting the person's last to-do in a conversation
is their yes to a closure poll waiting on them, as Mark done is (`AgreeOnTheLastTodoAsync`, §5.0): their reply finished it
(owner, exchange #383, option 2). A closing note on an ordinary question to the person votes nothing.

**D7. A Request to the role `human-user` counts an accepted exchange as answered** (§5.5): its requester judged it so.

**D8. *Start it* is mostly already there; the SPEC and the words are not.** `NotWorkingHere.Owing` reads the wait-for graph,
and an agent's own Request to the person waits on the agent after the person's reply (`Exchange.Waiting` is the receiver
when `owed_by` is the requester). So the console offers *Start it* there today, but SPEC.md §11.6 names only "a Request of the
person's", and the notice says "still owes you an answer". This is a disagreement between code and spec; exchange #379 asks
for the wider offer, so the spec moves to the code, and the words change. Every §11.6 condition still fits:

- *Turns reported, not retired, no turn or background work in any project*: unchanged, about the agent, not the exchange.
- *An attached agent with no turn ended since it collected*: unchanged. Here "collected" is the person's reply.
- *An agent that asked another participant here and waits*: kept. An agent that also has an unanswered question to the
  person in this conversation may rightly be waiting, so nothing is said. This errs on saying less.
- *A start is a turn and no message*: unchanged. A new process gets the reply again through attach's re-delivery
  (`Broker.StartAsync`, `GetAbandonedOwedByAsync` covers any exchange the agent owes, its own included). An attached session
  still holds it in its context, as for the person's own Request today.

**D9. Versions.** `VersionPrefix` 0.78.0 (minor: the wire, the store and an agent-visible tool change). Protocol 0.31: a new
field, a new outcome and a new refusal are visible on the wire. Schema 16.

## Feature 071

Feature 071 (PR #167, not merged) draws `#N · <state>` chips. When both are in, the chip for an accepted exchange reads
`#N · Closed`, with 071's Done icon (a check in a circle) and Done's colour, because the work came to an end. The word, not
the icon, tells it apart from Done. Its info panel's full state says "closed by orders after your reply". A to-do's ending
chip says Closed too. Whichever merges second adds the row to `ChipOf`; the mockups are drawn against main's header.

## Where it lives

| Project | What changes |
|---|---|
| `proto/parley.proto` | `ClarifyRequest.accept_reply = 6`; `ExchangeOutcome.EXCHANGE_OUTCOME_ACCEPTED = 5`; `TransitionError.TRANSITION_ERROR_CANNOT_ACCEPT = 9`; `enum AcceptProblem` (`NOT_YOUR_REQUEST`, `NOT_TO_THE_PERSON`, `WITH_SETTLES`); `SayReply.cannot_accept = 10`; `SayReply.accepted = 11` (bool). |
| `Parley.Core` | `ExchangeOutcome.Accepted`; the transition `Exchange.Accept(from, person)` beside Clarify and Result, returning the refusal; `OutcomeTokens`; `ProtocolVersion.Current` 0.31. |
| `Parley.Store` | Migration `016_requester_accepts.sql` (D10 below); `ExchangeRepository` closes with `accepted` in the write that appends the note; `ExchangeRow` maps the word. |
| `Parley.Broker` | `Broker.ClarifyAsync(..., acceptReply)` takes the accept path inside `SayAsync`'s one transaction: append the note, close the exchange at the note's instant, no turn flip, no depth change. Refusals as in FR-004. |
| `Parley.Server` | `Wire.cs` maps the field, the outcome and the refusal. |
| `Parley.Mcp` | `parley_clarify` gains `accept_reply`; its description; the refusal's words; the reply says the exchange closed. `ParleyInstructions`: one short line at the end, and the in-window bullet reworded at no greater length. |
| `plugins/parley/hooks/parley_waiting.py` | `unfinished()` names `accept_reply` for a request the agent sent that the person replied on. |
| `Parley.Client` | `Reading.State` ("closed by orders after your reply", or "closed by the agent that asked after your reply" when the requester is not known); `Reading` marks the closing note from the record (the requester's Clarify at `closed_utc` of an `accepted` exchange); `Inbox.Ending.Accepted` ("Closed by orders"); `TodoEndings` (`TodoEndKind.Accepted`); `NotWorkingHere.Why` words for an agent's own Request. |
| `Parley.Web` | `_Conversation.cshtml`: under the note, the ending line in the to-do ending's style (`p.todo-state.done`, Check icon, "Closed by orders · 06:52", its title the full sentence); the meta line's state from `Reading.State`; the type word *Closing note* for the note; `TodoIcons` for the new kind. |
| `Parley.Terminal` | The same words from `Reading`; the transcript line under the note; `ConversationsRegion`'s state. |
| `SPEC.md` | As drafted in `spec-change.md`, applied in the same change as the code. |

## D10. The store

`exchanges.outcome` has `CHECK (outcome IN ('complete', 'blocked', 'closed', 'settled'))`. A CHECK cannot be altered, so
migration 016 rebuilds `exchanges`. This is the first rebuild of a table other tables reference by key (`messages`,
`exchanges.settled_by`, `result_items`, the to-do and roadmap tables), so it needs care the earlier rebuilds (002, 005) did
not:

- **Foreign keys must be off for the copy.** `DROP TABLE exchanges` with `foreign_keys = ON` runs an implicit `DELETE` that
  every child row fails, and `PRAGMA foreign_keys` cannot change inside a transaction. `SchemaMigrator` applies each
  migration inside an `IMMEDIATE` transaction. So the migrator gains one narrow change: a migration whose first line is
  `-- parley: rebuilds a referenced table` is run with `foreign_keys = OFF` set before its transaction begins, ends with
  `PRAGMA foreign_key_check` (any row aborts and rolls back), and `foreign_keys = ON` is set again in a `finally`. This is
  SQLite's own documented twelve-step procedure. `PRAGMA writable_schema` editing the CHECK text was rejected: it is
  documented as able to corrupt a store, and a defensive connection refuses it.
- **Every trigger that names `exchanges` is dropped before the rename and created again after**, from its latest text:
  005's note says a rename checks every trigger in the schema. That is the triggers on `exchanges` itself
  (`tr_open_pair_cap`, `tr_closed_exchange_stays_closed`, `tr_an_outcome_has_its_result`,
  `tr_closed_conversation_stays_closed`, and any later ones), and the triggers on other tables whose bodies read
  `exchanges`. The implementer lists them from `sqlite_schema` of a schema 15 store, not from memory.
- **The index `ux_exchange_conversation` and every other index on `exchanges`** are created again.
- **The rows are copied in id order with every column**, so `sqlite_sequence` and every id are kept.
- **The new CHECK** is `outcome IN ('complete', 'blocked', 'closed', 'settled', 'accepted')`, with its comment.
- **`tr_an_outcome_has_its_result` gains a clause**: `accepted` only where the receiver's adapter is `parley-console`, the
  requester's is not `parley-facilitator`, `OLD.owed_by = OLD.requester`, and a `clarify` from the requester exists on the
  exchange with `created_utc = NEW.closed_utc`. The first clause's `NOT IN ('closed', 'settled')` becomes
  `NOT IN ('closed', 'settled', 'accepted')`.
- **`StoreShape` and `SpecSchemaTests`**: the store's shape after 001-016 must equal SPEC.md §9.2's DDL, which the draft
  updates.
- **Number.** Feature 027 (session-owned delivery, uncommitted) also wants 016. Whichever lands first takes it; the other
  renumbers. Its plan must not reuse this file name.

`SchemaOneIsFrozenTests` stays green: 001 is not touched.

## The adapter's words

`parley_clarify`'s description gains one paragraph (always shown, unlike the instructions' tail):

> On your own request to the person, after they replied: if their reply finished it, set accept_reply. Your text is your
> closing note; the exchange closes as accepted and nothing goes back to them. Don't send a reply that only says it is
> finished: that gives them a turn with nothing to do.

`accept_reply`'s own description: "Optional. Only on a request you sent to the person (human-user) that they replied on:
close it with this note as your last word. Not with settles."

The instructions bullet that says "on a request of yours to them, reply with parley_clarify, and they close it" is reworded
to say the agent may close it itself with `accept_reply` once their reply finished it, without growing: the bullet's other
words are tightened to pay for it. `ServerInstructionsTests` already holds the 4096 window; a new test holds that the
window's text is no longer than at 0.77.0 (SC-005). A one-line bullet at the very end repeats the rule for clients that show
everything.

The Stop hook's `unfinished()` text becomes: "`parley_clarify` on one you sent that was asked back about, or with
`accept_reply` when the person's reply already finished it".

The refusal words (`RenderRefusal`):

- `NOT_YOUR_TURN` on an accept: "The person has not replied on exchange #N. They close it; nothing to do until they reply."
- `NOT_YOUR_REQUEST`: "Exchange #N is a request you received. Answer it with parley_result."
- `NOT_TO_THE_PERSON`: "Only a request you sent to the person ends this way. Between agents, the receiver's Result closes it."
- `WITH_SETTLES`: "accept_reply cannot be given with settles. Send them apart."

## What every surface says

| Where | Words |
|---|---|
| Conversation, meta line of each message of the exchange | "exchange 4, closed by orders after your reply" |
| Conversation, under the note | pill *Closed by orders · 06:52*, title "Closed by orders on <day> at <time>: it took your reply as the answer. Nothing waits on you." |
| Conversation, the note's type word | *Closing note* (stored as a Clarify; the record says which) |
| Inbox, Closed | "Closed by orders" |
| A to-do's ending | "Closed by orders" |
| Terminal transcript | the same line under the note; state "closed by orders" |
| `export` | outcome `accepted` |
| 071 chip, once merged | `#4 · Closed` |
| *Start it* notice, own Request | "orders is not working." / "It read your reply on exchange #4 at 06:52 and owes the next word on its own request." |

Nothing lands in *Waiting on you*, the dock's count, the Inbox's waiting list, the graph or All Agents' Held-up work: each reads
the wait-for graph, which has no edge for a closed exchange. The note is mail to the person like any message, so a surface
that is open is told something arrived (§5.4), and it is listed under Closed.

## Tests (each watched failing first)

- **Core**: `Exchange.Accept` allows exactly D3's case and refuses each other one with its reason.
- **Store**: migration 016 from a schema 15 store holding open, complete, blocked, closed, settled and to-do exchanges and
  their messages keeps every row and id; `foreign_key_check` is clean; the shape matches; foreign keys are on again after.
  The trigger refuses `accepted` without the note at the instant, on an agent receiver, from the facilitator, and when the turn
  was the person's. A migration that fails part way leaves schema 15 and its rows.
- **Broker**: the accept path closes at the note's instant, flips nothing, moves no depth, writes no Result; each refusal
  stores nothing (count messages); a race with the person's `close_request` leaves one winner; a role group counts it
  answered; a poll is not voided; accepting the last to-do is the person's yes, any other accepted exchange votes nothing (D6, exchange #383).
- **Server/wire**: the field, the outcome and each refusal round-trip.
- **Mcp**: the tool takes `accept_reply`; the refusal words; the description names it; SC-005.
- **Hook**: `unfinished()` names `accept_reply` (the plugin's Python tests).
- **Client**: `Reading.State`, the closing note's line, `Inbox` Closed, `TodoEndings`, `NotWorkingHere` for an agent's own
  Request (offered, words, and not offered while it waits on the person elsewhere here).
- **Web**: the page draws the pill and *Closing note* and no *Waiting on you*; the *Start it* notice's words.
- **Terminal**: the transcript line and the state.
- **Spec**: `SpecSchemaTests` with the new DDL; `SpecConsistencyTests` for the new words.

## Order

1. SPEC.md from the draft, so the code is built to a written rule (CLAUDE.md: the spec leads, and neither is silently changed).
2. Core and the store (the migration is the risk; spike the foreign-key handling first).
3. Broker, wire, adapter, hook.
4. Surfaces.
5. Version 0.78.0, protocol 0.31, schema 16, CLAUDE.md's State line.

## Risks

- **The rebuild of `exchanges`** on a live store holding work in flight. The copy beside the store (§9.2) is taken first, and
  the migration is one transaction. Test it on a copy of a large store too, not only a fixture.
- **Agents that do not read the flag** keep sending empty Clarifies. The tool description is the only place every client
  shows; the hook catches the rest at Stop.
- **Agents that accept too early**, closing a Request whose real work is left. The note and *Closed by orders* make it
  visible; the person writes again, which is a new Request. Nothing reopens (§9.3).
