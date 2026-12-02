# Research: A Result can hand the person things to do

## R1. How a to-do is stored

- **Decision**: an ordinary exchange from the agent to the person, opened inside the Result's transaction, in the
  conversation of the exchange the Result closes, its Request's payload `{"ask": "<line>"}`.
- **Rationale**: SPEC.md already lets an agent send the person a Request in the conversation of the work it holds
  (§5.0), and everything a to-do needs follows from that: it waits on the person in the wait-for graph, so every count
  and list of what waits on the person shows it (§5.6); it holds the conversation open; the person answers it with a
  Result; the agent collects that Result; the agent may settle it; retention, moves, export and purge already know it.
  The owner preferred this.
- **Alternatives**: a new `todos` table (a migration, number 012 is reserved by feature 027, and a second state machine
  every surface would have to learn); a marker in the Result's payload (read out of a payload, which §13 forbids).

## R2. How a to-do is recognised

- **Decision**: `exchanges.request_group = 'todo-' || <exchange the Result closed>`.
- **Rationale**: the column exists for "exchanges opened together by one act", the broker writes it and no agent
  operation can set it, and the schema already checks its shape. A role's group is 16 hex digits, so `todo-` can never be
  one. It also records which Result handed the to-do over, which the transcript shows.
- **Consequences**: the role count delivered beside a Result (`GetRoleProgressAsync`) and the transcript's role line
  skip to-do groups. A move keeps only a role's group whole (`RequestGroups.IsRole`), so each to-do moves on its own (lens 1, round 2).
- **Alternatives**: a new column (a migration).

## R3. Limits and refusals

- **Decision**: at most 10 a Result; each line trimmed, at most 300 characters (UTF-16 units, as rule 8.4 counts), and
  valid by `OwnershipStatement.IsValid`, the one-line character rule a roadmap item uses. A Result breaking one is
  refused whole with an argument error naming the line. Repeats in one Result count once. A line matching a Request this
  agent already has open with the person (§7.1 distinctness) is not opened again; the reply names that exchange.
- **Rationale**: 300 is the bound already set for the other line an agent writes for the person to read (a background
  task's description); 10 is a list a person reads at a glance and far past the cases seen. The character rule is the
  existing one, so no second list.
- **Who may**: any agent's Result, on a Request from the person or from another agent. Refused from the person's seat.
  The facilitator never sends a Result.
- **Sent again**: the exchange closed with the first Result, so a second is refused `exchange_not_open` (SPEC.md §13.1)
  and no to-do opens twice.
- **A line admission refuses** (lens 1, owner 2026-12-01): the Result is kept and the line is named with a plain word
  (`you_are_retired`, `conversation_closed`, `too_many_open`, `refused`). Losing the answer is worse than losing a to-do.
- **A Request from Parley** (its ownership question): a Result to it carries no to-dos (lens 2); its conversation would
  otherwise wait on the person for a step that belongs with the work.

## R4. Marking done

- **Decision**: the person's seat sends a Result on the to-do: outcome `done`, text "Done.". The web Inbox row of a to-do
  has a *Mark done* button ahead of its other forms; the terminal has Alt+d in a transcript (choose among the to-dos
  waiting on the person in that conversation) and in the Inbox dialog (on a to-do row).
- **Rationale**: no new operation, so no new door on either surface and nothing for `DriftTests`; the agent reads a
  plain done Result. The words go under the person's name, so the button's note says what is sent.
- **Alternatives**: an operator operation closing it (the `closed` outcome reads as "without an answer", which is wrong
  for work done).

## R5. How the agent learns

- **Decision**: as any Result: delivered at its next collection, with the to-do attached as its request, and woken as
  every message wakes its recipient (§5.4). Opening a to-do also nudges the person's surfaces, as a Request to them does.

## R6. The conversation's state

- **Decision**: no change to the poll. An open to-do is an open exchange, so the conversation is open, shown waiting on
  the person, and in the Inbox under Waiting on you. Opening a to-do voids a poll in progress (new activity, §5.0). A poll
  begun while one is open asks the person, who never votes, so only the person closes it.
- **Superseded by R6a** for the case the follow-up named.

## R6a. Marking the last to-do done answers the poll

- **Decision** (owner, 2026-12-01, option b): when the person marks a to-do done and it was the last thing they owed or
  were owed in that conversation, that is their yes to a poll there that is waiting on them. While they are party to any
  other open exchange there, in either direction, nothing is voted (lens 2 showed a yes would otherwise close a Request of
  theirs or a question to them unanswered). A poll not waiting on them is not touched.
- **How**: `Broker.SayAsync`, after the Result is stored and in its transaction, when every outcome is `done`.
  `ExchangeRepository.ConversationOfLastTodoAsync` names the conversation when the closed exchange is a to-do and the
  person is requester or receiver of no other open exchange there; `ConversationRepository.IsWaitingOnAsync` says the poll is waiting on the person (polling, asked,
  no answer). Then the ordinary `RecordVoteAsync` and `TryConcludeAsync`. Read from groups and outcomes, never words.
- **Why `done` and not the words**: the broker never reads a payload (§13). Mark done sends outcome `done`; a person who
  answers the last to-do in words with outcome `done` has also said it is done.
- **Not covered**: an ordinary question to the person still leaves a poll waiting on them after they answer (§17 Q18).

## R7. Instructions

- ParleyInstructions gains one bullet; `parley_result`'s description and its `todos` parameter say it; the plugin's
  `write-peers` block and the operator skill's table name it.

## R8. Versions

- Protocol 0.22 → 0.23 (`ResultRequest.todos`, `SayReply.todos`); `VersionPrefix` 0.66.0 → 0.67.0. Feature 034 on its
  own branch also moves the protocol; whichever merges second renumbers.
