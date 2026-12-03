# Operator operations: Project coordinator (scope 1)

Six operations on the `Operators` service (SPEC.md §10.2), each a method of `OperatorConsole` and of `IParleyBrokerClient`.
None on `Agents`: no agent operation reads or names the coordinator or a check.

| Operation | Takes | Does | Refuses |
|---|---|---|---|
| `coordinator()` | nothing | The coordinator, or none. | nothing |
| `set_coordinator(agent?)` | an agent name, or none to clear | Names it, replacing any other, or clears it. | `not_registered`, `retired`, `person`, `facilitator` |
| `begin_roadmap_check(roadmap, conversation, merge, opening?)` | the roadmap, the check's conversation, the switch, the opening words | Records the check after its Requests were sent. What it asked is the person's own Requests in that conversation, read by the broker. If nothing is waited on already, the merge is sent now. | a conversation already holding a check; no such roadmap; no Request of the person's there; `opening` with the merge off or missing with it on |
| `merge_check_now(conversation)` | the check's conversation | Sends the merge now with the answers that are in, naming who has not answered. Clears a recorded problem when it goes. | no check there; merge off; merged already. A merge that cannot go (no coordinator, too long, closed, refused) is said in `refused` and recorded |
| `roadmap_check(conversation)` | the check's conversation | How it stands: roadmap, merge, asked, waiting on, merged exchange, problem. | nothing (not found) |
| `roadmap_checks(roadmap)` | the roadmap | Every check of it, newest first, from the broker's record and never by a conversation's name. | nothing |

Every reply about a check is `RoadmapCheckReply` (with `conversation_id`), and `sent_exchange` names a merge the call sent.
Registry rows carry no coordinator flag: a surface reads `coordinator()` beside the registry.

The merge Request: from the person's seat to the coordinator, in the check's conversation, responder `parley:merge`
(reserved, SPEC.md §11.3), payload `{"ask": opening + each answer quoted [+ "Not answered yet: …"]}`. The answers are
each agent's Result on a Request the check sent, never a broker notice. It is an ordinary Request: the coordinator answers
it with a Result and may call `propose_roadmap`. A merge the person sends by hand is their own Request and does not mark
the check merged, so the automatic merge still goes; the Merge page says so.
