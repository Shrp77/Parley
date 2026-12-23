# SPEC.md change draft for feature 073

Applied to SPEC.md in the same change as the code (tasks T001). Each item says where, what it said (shortened where
long), and what it became. The person chose on exchange #379 that an `accepted` exchange is shown as *Closed by orders*,
and that a to-do may be accepted; SPEC.md §5.3 and §5.6 say both. Words in **bold** below are bold in SPEC.md too.

## §5, the table of message types

Now, the Clarify row: `| **Clarify** | No | flips owed_by within the exchange | either party |`

Becomes:

`| **Clarify** | No — except a requester's closing note on its own Request to the person (§5.6) | flips owed_by within the exchange | either party |`

And under the table, after "A Result closes its exchange, and the requester collects it.", add:

> The one other close by a participant is the requester's own: once the person has replied on an agent's Request to them,
> the agent may end it with a closing note (§5.6).

## §5.2, the last paragraph

Now: "Where the requester is the person, the reply comes one of two ways (§5.6). ..."

Add a paragraph after it:

> **Where the receiver is the person, the agent may end its own Request after their reply** (§5.6). The person's reply hands
> the turn to the agent like any receiver's Clarify. If the reply finished the Request, the agent's next Clarify may say so
> and close it, rather than handing the person a turn with nothing to do.

## §5.3, the outcome table

Add a row after `settled`:

`| accepted | The person replied on an agent's Request to them, and the agent took the reply as the end of it (§5.6) | the requester, in its closing note |`

The roll-up paragraph. Now: "…otherwise complete; or `settled`, which no Result writes (§5.6)."
Becomes: "…otherwise complete; or `settled` or `accepted`, which no Result writes (§5.6)."

The to-do bullet "How a to-do ended is shown on the to-do…". Now: "…done, closed, closed with the conversation, settled, or
how the person's worded answer came out…". Becomes: "…done, closed, closed with the conversation, settled, closed by
the agent after the person's words (`accepted`), or how the person's worded answer came out…".

## §5.5, the count

Now: "An answer is an exchange a Result closed, complete or blocked, read from how it closed…"
Becomes: "An answer is an exchange a Result closed, complete or blocked, or one its requester accepted after the person's
reply (§5.6), read from how it closed…"

## §5.6, a new paragraph after "A reply does not close the question; the agent does."

> **An agent's own Request to the person ends with the agent once the person has replied.** The person may answer a Request
> of an agent's with a reply rather than a Result, and the reply hands the turn to the agent. If the reply finished the
> Request, the agent says so in a closing note: a Clarify with `accept_reply` (§10.1). The broker stores the note and closes
> the exchange with the outcome `accepted` in the same write, at the note's instant. The turn does not pass back, the depth does
> not move, and nothing is added to what waits on the person. The broker never reads the note's words; what the exchange came
> to is the outcome alone, and every surface shows it from the record, beside the note, which is drawn as the exchange's last
> message.
>
> It is allowed only on a Request the agent sent to the person, while the turn is the agent's, which on such an exchange only
> the person's reply brings about. A Request the person has not replied to is theirs to close. A Request the agent received is
> answered with a Result. The facilitator never accepts. `settles` is not given with it. Each of these is refused whole, with
> nothing stored. A to-do is an agent's Request to the person, so a to-do the person answered in words may be accepted; that is
> the agent's act; on the person's last to-do it is their yes in a closure poll (§5.0; changed by exchange #383).

The paragraph "Only questions to the person can be settled this way." Now ends: "…its question is answered." Add:

> The same holds for accepting a reply: between agents, a receiver that asked back needs something to go on, and an agent
> receiver can always send its own Result, so nothing is left waiting that only its requester could end.

## §6, after the diagram

Now: "Two states. An exchange is open until its receiver sends a Result or the person running the deployment closes its
conversation (§5.0) — or, for a question an agent put to the person, until the agent says something the person wrote later
settled it (§5.6). Nothing else closes it."

Becomes: "Two states. An exchange is open until its receiver sends a Result or the person running the deployment closes its
conversation (§5.0) — or, for a question an agent put to the person, until the agent says something the person wrote later
settled it, or that the person's reply on it finished it (§5.6). Nothing else closes it."

And the diagram's arrow label: "Result from the receiver, / or `closed` when the person closes the conversation" gains a
third line: "or the requester's closing note after the person's reply".

## §9.2, `exchanges`

The comment above `outcome`, add: "'accepted' is an agent's Request to the person, closed by the agent because the person's
reply on it finished it (§5.6); no Result is written for it, and the requester's closing note was written at the instant it
closed."

`outcome TEXT CHECK (outcome IN ('complete', 'blocked', 'closed', 'settled', 'accepted')),`

`tr_an_outcome_has_its_result`: the comment gains "'accepted' needs the requester's closing note at that instant, on its own
Request to the person, after the person's reply (§5.6);". The first clause's `NOT IN ('closed', 'settled')` becomes
`NOT IN ('closed', 'settled', 'accepted')`. A fourth clause:

```sql
  -- Accepted only by the agent that asked the person, on its own turn, beside its closing note at that instant (§5.6).
  SELECT RAISE(ABORT, 'a request is accepted only by its requester''s note after the person''s reply')
   WHERE NEW.outcome = 'accepted'
     AND (OLD.owed_by <> OLD.requester
          OR NOT EXISTS (SELECT 1 FROM agents AS p
                          WHERE p.name = NEW.receiver AND p.adapter = 'parley-console')
          OR EXISTS (SELECT 1 FROM agents AS a
                      WHERE a.name = NEW.requester AND a.adapter = 'parley-facilitator')
          OR NOT EXISTS (SELECT 1 FROM messages AS m
                          WHERE m.exchange_id = NEW.id
                            AND m.from_agent = NEW.requester
                            AND m.type = 'clarify'
                            AND m.created_utc = NEW.closed_utc));
```

The paragraph "A store is upgraded, never replaced." is unchanged. The migration rebuilds `exchanges`; the DDL shown stays
"the schema as it stands after every migration".

## §9.3, "An exchange closes only on a Result."

Now: "…**The one exception is `settled`**, and the same trigger holds it…"
Becomes: "…**The two exceptions are `settled` and `accepted`**, and the same trigger holds both: `settled` only … (as now);
`accepted` only on an agent's own Request to the person, by that agent, on its own turn, beside the closing note it wrote at
that instant (§5.6)."

## §10.1, the `clarify` row

Now: "`clarify(exchange_id, text, settles?, project?)` | Hand the turn on an open exchange to the other participant: ask what
was meant, or answer what you were asked (§5.2). On a Request the person opened, `settles` names exchanges the person's words
settled (§5.6)."

Becomes: "`clarify(exchange_id, text, settles?, accept_reply?, project?)` | Hand the turn on an open exchange to the other
participant: ask what was meant, or answer what you were asked (§5.2). On a Request the person opened, `settles` names
exchanges the person's words settled (§5.6). On a Request you sent the person that they replied on, `accept_reply` makes
`text` your closing note and closes the exchange as `accepted`, handing nothing back (§5.6); refused anywhere else, and with
`settles`."

## §11.6, *Start it*

Now: "**A surface may say that an agent took the person's message and stopped.** Where an agent collected a Request of the
person's, still owes the Result, is not retired there, …"

Becomes: "**A surface may say that an agent took the person's message and stopped.** Where an agent collected a Request of the
person's and still owes the Result, or collected the person's reply on a Request of its own to them and still owes the next
word, is not retired there, …" (the rest unchanged). After "…since when it has had the message.", add: "For its own Request,
it says the agent read the person's reply and owes the next word on it, not that it owes them an answer."

## §18

"The protocol version is **0.31** and the storage schema version is **16**."

## Not changed, and why

- §5's "The broker writes no message on anyone's behalf": the note is the agent's own words.
- §7.3: debts first already covers an exchange the agent owes on its own Request, and attach's re-delivery covers it too.
- §15: the outcome breakdown by `responder_model` reads Results, and an accepted exchange writes none, so it is not counted
  there, as `settled` is not.
- §17: no open question is answered or added. The two questions this feature raised were answered by the person on
  exchange #379 and are recorded in `spec.md`.
