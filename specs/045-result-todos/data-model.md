# Data model: A Result can hand the person things to do

No schema change (schema 11 stays).

## To-do (an exchange)

| Field | Value |
|---|---|
| `requester` | the agent whose Result handed it over |
| `receiver`, `owed_by` | the person (`human-user@<project>`) |
| `request_group` | `todo-<N>`, N the exchange the Result closed |
| `conversation_id` | the conversation of exchange N |
| Request payload | `{"ask": "<line>"}` |

States: OPEN until the person's Result (Mark done sends `done`, "Done."), the agent's settle (`settled`), or the person's
close of the Request or the conversation (`closed`).

## The closure poll

No new field. When the person's Result closes a to-do with every outcome `done`, the person is requester or receiver of
no other open exchange in that conversation, and
`conversation_participants` shows the person polled with no vote while the conversation is `CLOSING`, the person's
`vote` is set to `done` (with `voted_utc`) in the same transaction, and the conversation closes by consensus if no one
asked is left blocking. Otherwise nothing is written.

## The reply's to-do entries

Each line comes back as `TodoOpened`: the exchange, the line, `already_open`, and `not_opened`, empty when the to-do is
waiting on the person and otherwise why admission refused it (`you_are_retired`, `conversation_closed`, `too_many_open`,
`refused`), with exchange 0. The Result is stored either way.

## Validation (broker)

- 0 to 10 distinct lines a Result, a repeat counting once; each trimmed, 1 to 300 UTF-16 units, one printable line (`OwnershipStatement.IsValid`).
- Repeats count once. A line already open between the two is named, not reopened.
- Refused when the Result's sender is the person, or the exchange it closes is any Request from the facilitator.
