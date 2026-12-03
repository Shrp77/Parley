# Data model: Archive, restore and delete a roadmap

## roadmaps (changed)

| Column | Change |
|---|---|
| `archived_utc TEXT NULL` | New. Set by archive, cleared by restore. `CHECK (archived_utc IS NULL OR unixepoch(archived_utc) IS NOT NULL)`. |

Index `ix_roadmaps_archived ON roadmaps(archived_utc)` is not needed: a project holds few roadmaps.

## deleted_roadmap_numbers (new)

| Column | Meaning |
|---|---|
| `number INTEGER PRIMARY KEY CHECK (number >= 1)` | A deleted roadmap's number. |
| `deleted_utc TEXT NOT NULL` | When. |

Trigger `tr_a_deleted_roadmap_number_is_not_reused`: `BEFORE INSERT ON roadmaps` refuses a number in this table.

## Transitions

```text
confirmed ──archive──▶ archived ──restore──▶ confirmed
                          │
                          └──delete (title typed)──▶ gone (number kept in deleted_roadmap_numbers)
```

Refused on an archived roadmap: `edit_roadmap`, `confirm_proposal` targeting it, `begin_roadmap_check`, archive.
Refused on a roadmap not archived: restore, delete.

## Delete removes

`roadmap_checks` for it (and so `roadmap_check_asked`), then the roadmap, which cascades `roadmap_items`,
`roadmap_item_needs` and `roadmap_item_conversations`. Never `conversations`, `exchanges`, `messages` or files.
