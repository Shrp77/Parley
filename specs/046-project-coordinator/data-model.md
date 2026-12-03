# Data model: Project coordinator (scope 1)

Migration `012_project_coordinator.sql`, in each project's store.

## coordinator

| Column | Type | Rule |
|---|---|---|
| `id` | INTEGER | Primary key, `CHECK (id = 1)`: at most one row. |
| `agent_id` | INTEGER | References `agents(id)`. Not the person's seat, not Parley (trigger on insert and update). |
| `named_at` | TEXT | UTC instant. |

Cleared by deleting the row. Retiring or purging the agent deletes it in the same transaction.

## roadmap_checks

| Column | Type | Rule |
|---|---|---|
| `conversation_id` | TEXT | Primary key. The check's conversation. |
| `roadmap_id` | INTEGER | References the roadmap. |
| `merge` | INTEGER | 0 or 1: whether the person turned the merge on. |
| `opening` | TEXT | The merge's opening words the person saw. Null when `merge` is 0. Single message, so the hard limit applies at merge. |
| `merged_exchange` | INTEGER | The merge Request's exchange, once sent. Set once: a trigger refuses changing it after it is set. |
| `merge_problem` | TEXT | Why the merge could not be sent when it was due. Cleared when it is sent. |
| `created_at` | TEXT | UTC instant. |

## roadmap_check_asked

| Column | Type | Rule |
|---|---|---|
| `conversation_id` | TEXT | References `roadmap_checks`. |
| `agent_id` | INTEGER | An agent asked. |
| `exchange_id` | INTEGER | The check Request sent to it. |

Primary key `(conversation_id, agent_id)`.

## States of a check (derived)

- **Waiting**: an agent asked still has its request open and is not retired.
- **Due**: nothing is waited on, `merge` is 1, `merged_exchange` is null. Sent at once by the broker; seen only when
  sending failed (`merge_problem` names why).
- **Merged**: `merged_exchange` is set.
- **Manual**: `merge` is 0. The Merge page as today.
