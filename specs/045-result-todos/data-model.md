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

## Validation (broker)

- 0 to 10 lines a Result; each trimmed, 1 to 300 UTF-16 units, one printable line (`OwnershipStatement.IsValid`).
- Repeats count once. A line already open between the two is named, not reopened.
- Refused when the Result's sender is the person.
