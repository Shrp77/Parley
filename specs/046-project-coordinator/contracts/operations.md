# Operator operations: Project coordinator (scope 1)

Four operations on the `Operators` service (SPEC.md §10.2). None on `Agents`.

| Operation | Takes | Does | Refuses |
|---|---|---|---|
| `coordinator()` | nothing | The coordinator, or none. | nothing |
| `set_coordinator(agent?)` | an agent name, or none to clear | Names it, replacing any other. | the person's seat, Parley, an agent not active in the project |
| `begin_roadmap_check(roadmap, conversation, asked[], merge, opening?)` | the roadmap, the check's conversation, each agent asked with its exchange, the switch, the opening words | Records the check after its Requests were sent. If nothing is waited on already (every request closed), merges at once. | a conversation already recorded; an exchange that is not the person's open Request to that agent in that conversation; `opening` missing when `merge` is on |
| `merge_check_now(conversation)` | the check's conversation | Sends the merge now with the answers that are in, naming who has not answered. | no coordinator; already merged; a conversation with no check |

Registry rows (`registry()`) carry `coordinator: bool`, so every surface marks the row.

The merge Request: from the person's seat to the coordinator, in the check's conversation, responder `parley-merge`,
payload `{"ask": opening + quoted answers [+ "Not answered: …"]}`. It is an ordinary Request: the coordinator answers
it with a Result and may call `propose_roadmap`.
