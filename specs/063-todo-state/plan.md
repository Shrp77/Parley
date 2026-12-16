# Implementation Plan: To-do state on the to-do entry, and Close

**Branch**: `063-todo-state` | **Date**: 2026-12-16 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/063-todo-state/spec.md`; owner's answers and mockup approval in exchange #251.

## Summary

The end of a to-do becomes a fact on the to-do itself: a state and the time it ended, drawn on the to-do's entry.
The two messages that ended it by one press are no longer drawn as entries of their own: the person's Mark done Result
and the broker's `closed` Result. A Close button and key sit beside Mark done on every to-do, using the existing
`close_request`. On the person's last open item in a conversation, Close counts as their yes to a waiting close vote, as
Mark done already does. Nothing sent or stored changes, apart from that vote.

## Technical Context

**Language/Version**: C# on .NET 10. Razor Pages for the web console, Terminal.Gui for the terminal.
**Primary Dependencies**: existing only; none added.
**Storage**: SQLite through `Parley.Store`. **No schema change, no migration** (schema stays 13).
**Testing**: xUnit v3 on MTP; `scripts/test.ps1 -Build` (unit), `-Category Smoke`.
**Target Platform**: Windows, Linux, macOS; the console is used on an Android tablet.
**Project Type**: protocol broker and its surfaces.
**Constraints**: payloads are inert (nothing about a to-do is read from a peer's words); a person speaks to an agent
only with a Request (Close writes no words); nothing times out.
**Scale/Scope**: one shared rule, two surfaces, one broker change, SPEC text.

## Constitution Check

- **I. The specification is the product.** SPEC.md changes first in the same change: §5.0 (Close on the last to-do is
  the person's yes), §5.3 (how a to-do's end is shown; Close is the surface for `close_request` on a to-do), §10.2's
  `close_request` row, and §17 question 18. The protocol stays 0.26: §18 moves it only for a change a second
  implementation could observe on the wire, and nothing on the wire changes.
- **II. No agent has authority over another.** Unchanged: Close is the person's operator act, which they already hold.
  The vote is the person's own, recorded as theirs.
- **Payloads are inert.** What folds is decided from the broker's record: the exchange's group (`todo-N`, written only by
  the broker), its outcome, the `parley:broker` responder (only the broker can write it, §9.3), and the person seat as
  sender. The only words read are the person's own Result's words, compared with Mark done's fixed words, and the broker's
  own fixed sentences for a closed request and for a reason the person gave (`ClosedWords`). A peer's words are never read.
- **Terseness, network bind, credentials, store ownership**: not touched.

Gate: passes. No violation to justify.

## Design

### 1. One rule for both surfaces: `Parley.Client.Rendering.TodoEndings`

Computed from a `ConversationExport`:

- `TodoEnding? Of(ExchangeSnapshot, ConversationExport)`. This is null unless the exchange is a to-do (`ResultTodos.IsTodo`
  on its group) and has closed. The kind comes from the outcome:
  - `Complete`: the person's Result gives the kind, `done` → **Done**, `answered` → **Answered**,
    `acknowledged` → **Acknowledged**. If retention pruned the Result, the kind is **Done**, because a to-do completes only
    by the person's Result.
  - `Closed`: **Closed** when the broker's message says the person closed this request, otherwise **Closed with the
    conversation**. The broker's sentence moves to a Core constant, `ClosedWords.Request`, which the store writes and the
    rule reads. A pruned message reads as **Closed**.
  - `Settled`: **Settled**, with `SettledBy` and the agent that handed it over (`Agent`).
  - `Blocked`: **Blocked** (unreachable today; drawn honestly if it ever happens).
  - The time is `ClosedUtc`.
- `bool Folds(Message, ConversationExport)`. True for a Result on a closed to-do that is either:
  - from the person seat, with one outcome, `done`, and words that are empty or `ResultTodos.DoneWords` (Mark done on the
    web sends none; the terminal and Inbox send `Done.`); or
  - from responder `parley:broker` (the `closed` notices, one to each side), unless it carries the reason the person
    gave (`ClosedWords.Reason`): those are their words.

  A Result with the person's own words is never folded (FR-003). Nothing folds once retention has taken the to-do's
  Request; what is left is drawn.
- `bool CarriesState(Message, ConversationExport)`. The message the state is drawn on: the to-do's Request, or the first
  of its messages left once retention has taken that.
- `string Line(TodoEnding, TimeZoneInfo?)`. For example "Done · 16 Dec 14:40" or "Settled in exchange #7 · 16 Dec 15:20",
  in the format `ReadLine` already uses.

### 2. Web console

- `DetailModel`: `EndingOf(message)` (through `CarriesState`), `Folded(turn)` (every message of the turn folds),
  `IsTodo(exchangeId)`, `IsOpenTodo(exchangeId)`.
  `ThreadSize` counts unfolded messages only. `OnPostCloseTodoAsync` closes through the person's operator client, as the
  Inbox's Close does, refusing anything that is not an open to-do waiting on the person.
- `_Conversation.cshtml`: a folded turn is skipped. A to-do's entry draws its ending as a pill where the buttons were,
  and is not ghosted. On an open to-do, Close sits beside Mark done with the approved note. Mark done stays on other
  agents' Requests as today, without Close (spec: to-dos only).
- `Detail.cshtml`: a hidden `close-todo` form outside the followed region, and a click handler like Mark done's. Each
  hidden form posts `Pressed` (its own handler's name), and each handler refuses a post that is not its own, because the
  address picks the handler and a link can carry one; the script also removes any `handler` key, in any case, before
  setting its own.
- `Inbox.cshtml(.cs)`: Close beside Mark done on a to-do row, through a new `OnPostCloseTodoAsync` with Mark done's check
  of what is owed.
- `components.css`: `.todo-state` pill (Done in the tertiary container; the others neutral), from the mockup.

### 3. Terminal

- `Reading.Lines(export)` lays out only the messages that do not fold, and adds the ending line beneath the to-do line.
  The text export (`Transcript.Write`) stays whole: it is a record.
- Close a to-do, in `MarkingDone.cs` beside Mark done (`CloseTodo`, `RefusalToCloseTodo`), with key **Alt+t**: in the
  transcript (pick among the to-dos waiting) and in the Inbox window (the selected row). It goes through
  `ClosingARequest.CloseTodoAsync` and `client.CloseRequestAsync`, from `Shell.CloseTodoAsync`, since only Shell.cs makes
  clients. Declared in the key tables (`ShellCommands`, `InboxWindow`), so the key probes cover it.
- The older Close a request without answering (Alt+j) says the conversation stays open, so it closes no to-do: its list
  leaves out the to-dos the room shows, and just before the close `TodoLookup.IsTodoAsync` reads the exchange's own
  group and refuses any to-do, whoever owes its next move (collected mail does not say which are to-dos, and one the
  person asked back on is not waiting on them). An exchange that moved to another conversation between its two reads
  is answered as unknown, and nothing is closed. The web's Held-up close refuses a to-do the same way.

### 4. Broker

- `ConversationRepository.CloseRequestAsync`: after closing, when the exchange is a to-do, it runs the same "last to-do is
  the person's yes" step the Result path runs, in the same write. That step moves from `Broker` into
  `ConversationRepository.AgreeOnTheLastTodoAsync`, so both paths share one implementation.
- `OperatorsService.CloseRequest` then asks again any participant the poll now waits on only for its vote, as the Result
  path does; that wake moves to `BrokerRuntime.WakeSilentVotersAsync`, shared by both.

### 5. Documents and version

SPEC.md as above. `surfaces/broker.md` (to-dos bullet), CLAUDE.md State line, `VersionPrefix`
0.70.25 → 0.70.26 (not breaking).

## Testing

- Unit: `TodoEndings` (each kind, fold rules, worded Result kept, pruned message, non-to-do untouched); `Reading.Lines`
  fold and ending line; web render of `_Conversation` (no folded entry, pill, Close only on to-dos); terminal key tables
  (existing probes plus a test that Alt+t is declared).
- Store and broker: Close on the last to-do votes yes and closes a conversation whose poll waited on the person; with
  another open item it does not; Close on a non-to-do never votes.
- Watch each new guard fail first (building.md).

## Project Structure

```text
specs/063-todo-state/  spec.md, plan.md, research.md, data-model.md, quickstart.md, tasks.md, checklists/
src/Parley.Core/ClosedWords.cs                      (new)
src/Parley.Client/Rendering/TodoEndings.cs          (new)
src/Parley.Client/Rendering/Reading.cs
src/Parley.Store/ConversationRepository.cs
src/Parley.Broker/Broker.cs
src/Parley.Web/Pages/Conversations/{Detail.cshtml,Detail.cshtml.cs,_Conversation.cshtml}
src/Parley.Web/Pages/{Inbox.cshtml,Inbox.cshtml.cs}, src/Parley.Web/Brand/components.css
src/Parley.Server/{AgentsService.cs,OperatorsService.cs,BrokerRuntime.cs}
src/Parley.Terminal/{MarkingDone.cs,ClosingARequest.cs,ShellCommands.cs,InboxWindow.cs,Shell.cs}
SPEC.md, surfaces/broker.md, CLAUDE.md, Directory.Build.props
```
