# Plan 074: agents hand the person only what needs them, and take back what no longer does

Spec: [spec.md](spec.md). Tasks: [tasks.md](tasks.md). Follow feature 073 (`specs/073-agent-closes-own-request/plan.md`)
wherever this says nothing: it added the outcome `accepted` through every layer, and `withdrawn` takes the same path.

## Decisions

**D1. The outcome is `withdrawn`, the tool is a flag: `parley_clarify` with `withdraw: true`.** Not a new tool, for 073 D2's
reasons. The text is the reason. It is not given with `settles` or `accept_reply`.

**D2. It is `accept_reply`'s mirror.** Same requester, same receiver, same storage in one write; the only difference is whose
move it is. `accept_reply` needs the turn to be the agent's (the person replied). `withdraw` needs it to be the person's. So
no exchange allows both, and each refusal names the other. `Exchange.Withdraw(from, nowUtc)` stands beside `Accept` and shares
`WhyNotAccepted` (rename it for both). Once the person has replied, withdrawing is refused with a new problem `Replied`: read
the reply, then `accept_reply` or answer.

**D3. It votes nothing.** `Broker.SayAsync` calls `AgreeOnTheLastTodoAsync` for an accepted to-do; it does not for a withdrawn
one. Whether a poll that waited only on that to-do then asks the person again is the existing rule's; test what happens and
that no vote is written.

**D4. Storage.** Migration `017_requester_withdraws.sql` rebuilds `exchanges` exactly as 016 does, with `'withdrawn'` in the
CHECK and one more clause in `tr_an_outcome_has_its_result`: the receiver is the person's seat, the requester is not Parley's,
`OLD.owed_by = OLD.receiver`, and a Clarify from the requester exists at `closed_utc`. List the triggers that name
`exchanges` from `sqlite_schema` of a schema 16 store, not from 016. SPEC.md §9.2's DDL changes with it.

**D5. The list beside a message.** `GetSettleableAsync` already gives it beside a Request from the person. Beside any other
message, and in FR-015's replies, the list holds only the agent's **own Requests** to the person (never the person's Request
it asked back about, which it cannot withdraw). It goes once per conversation in a collection, on the first message from
that conversation. Beside the person's Request, one list serves both `settles` and `withdraw`. A new field on the wire's
`DeliveredMessage` is not needed: the same list carries it, and the adapter picks the words by the message's type and
sender. The facilitator's exchanges are never listed.

**D6. The words an agent reads**, in the adapter only (never in the broker's data):

> These requests of yours still wait on the person in this conversation. Check each against the facts, not from memory. If
> one is done or no longer matters, withdraw it: parley_clarify with withdraw and a one-line reason. Leave the rest. Never
> withdraw one because the person is slow.

**D7. The instructions.** The part a client shows (4,096 characters) must not grow, so the to-do bullet is reworded in the
space it and its neighbours have. It must keep: put each act in `todos` or a Request, never only in the text. It gains: only
what needs them and can be done now. The link bullet becomes FR-013's. SPEC.md §5.6 says the same. Tool descriptions carry
the longer list of what is not a to-do.

**D8. What a surface shows.** Wherever 073 shows *Closed by orders*, a withdrawn one shows *Withdrawn by orders*, the time and
the reason. As drawn in `385-mockups-dark.png` (this conversation's files; copies in the main checkout's `.scratch-385`), it
goes on the request itself, and the note is not an entry of its own. The to-do endings already work that way. If retention
has removed the reason, the line stays without it. No new control, no layout change. The terminal prints the same line.

**D9. Versions.** 0.79.0, protocol 0.32, schema 17.

**D10. The Stop hook** (`plugins/parley/hooks/parley_waiting.py`) does not list these requests: they wait on the person, not
on the agent, and holding a turn open for them would be the waking the person refused.

## Settled while building

- **`AcceptProblem` keeps its name** and covers both endings; only `WhyNotAccepted` was renamed, to `WhyNotTheirsToEnd`. It
  gained `Both` beside `Replied`: `accept_reply` and `withdraw` together are refused with a reason of their own.
- **A poll that waited on the withdrawn to-do** goes on waiting on the person (D3). An agent that has not voted is asked
  once for each poll, by the poll's own rule (SPEC.md §5.0). The person is left out of that ask, and it is not counted as
  spent for them.
- **The reason is one line of at most 300 characters** (`WithdrawalReason`), checked by the broker for every caller. It uses
  the to-do's limit and line check, and its payload holds `text` and nothing else, so no words go past the limit unseen.
- **The ending on the request** (D8) comes from `TodoEndings`, which gives one for any withdrawn Request, a to-do or not.
  The Inbox links to an exchange's last message, here the reason, so the reason's anchor is at the top of the request's
  entry: the link shows and marks the whole request.
- **A jump to a message clears the pinned timeline** on a narrow screen (`--timeline-h`), for every message link. Without it a
  link landed behind the timeline at 390 pixels.
- **Tool descriptions have a budget of 2,048 characters**, so `parley_result`'s to-do paragraphs were shortened, and the
  words about a merge that has to wait are on its `todos` argument.
- **The written transcript keeps the note** as a message, with *withdrawn by orders* as the exchange's state.

## Risks

- **An agent withdraws something still wanted.** The words say to check first; the reason stays visible; the person can write
  again. Accepted by the person.
- **Two turns of one agent**, or the person's Mark done, racing a withdrawal: the write lock decides, the loser is refused.
- **Cost.** At most 20 lines of 160 characters, once per conversation per collection, only for agents that have some.
