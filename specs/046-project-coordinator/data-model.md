# Data model: Project coordinator (scope 1)

Migration `012_project_coordinator.sql`, in each project's store. SPEC.md §9.2 carries the same DDL.

## coordinator

| Column | Type | Rule |
|---|---|---|
| `id` | INTEGER | Primary key, `CHECK (id = 1)`: at most one row. |
| `agent` | TEXT | References `agents(name)` `ON DELETE CASCADE`, so a purge takes the row. |
| `named_utc` | TEXT | UTC instant. |

Triggers: `tr_the_coordinator_is_an_active_agent` and `..._on_update` refuse an agent that is not active, the person's
seat and Parley. `tr_a_retired_agent_coordinates_nothing` (on `agents`) deletes the row when its agent is retired.
Reinstating does not restore it. A rename moves the row with the agent.

## roadmap_checks

| Column | Type | Rule |
|---|---|---|
| `conversation_id` | TEXT | Primary key, references `conversations(id)` `ON DELETE CASCADE`. |
| `roadmap_id` | INTEGER | References `roadmaps(id)`. |
| `merge` | INTEGER | 0 or 1. |
| `opening` | TEXT | The merge's words the person was shown, 1 to 512,000 characters; present exactly when `merge` is 1. |
| `merged_exchange` | INTEGER | The merge Request's exchange once sent. Not a foreign key: a purge removes exchanges before conversations. |
| `merge_problem` | TEXT | `no_coordinator`, `too_long`, `conversation_closed` or `refused`; never beside `merged_exchange`; only with `merge` on. |
| `created_utc` | TEXT | UTC instant. |

Triggers: `tr_a_check_is_merged_once` refuses changing `merged_exchange` once set. `tr_a_check_keeps_what_was_sent`
refuses changing `conversation_id`, `roadmap_id`, `merge` or `opening`.

## roadmap_check_asked

| Column | Type | Rule |
|---|---|---|
| `exchange_id` | INTEGER | Primary key, references `exchanges(id)` `ON DELETE CASCADE`. |
| `conversation_id` | TEXT | References `roadmap_checks(conversation_id)` `ON DELETE CASCADE`. |

Index `ix_roadmap_check_asked_check` on `conversation_id`. Trigger `tr_a_check_asks_with_the_persons_requests` refuses an
exchange whose requester is not the person's seat. The rows are the person's Requests in the check's conversation when it
is recorded, read by the broker; a move does not remove one.

## How a check stands (derived)

- **Waiting**: an asked exchange is open and its receiver is active.
- **Due**: nothing is waited on, `merge` is 1, nothing merged and no problem recorded. The broker sends it in the
  transaction that ended the wait, or on its next pass.
- **Merged**: `merged_exchange` is set.
- **Ready to merge by hand**: a problem is recorded. Merge now tries again and clears it when it goes.
- **Manual**: `merge` is 0.
