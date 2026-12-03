# Data model: Archive, restore and delete a roadmap

## roadmaps (changed)

| Column | Change |
|---|---|
| `archived_utc TEXT NULL` | New. Set by archive, cleared by restore. `CHECK (archived_utc IS NULL OR unixepoch(archived_utc) IS NOT NULL)`. |

Index `ix_roadmaps_archived ON roadmaps(archived_utc)` is not needed: a project holds few roadmaps.

## deleted_roadmaps (new)

| Column | Meaning |
|---|---|
| `number INTEGER PRIMARY KEY CHECK (number >= 1)` | A deleted roadmap's number. |
| `roadmap_id INTEGER NOT NULL UNIQUE` | Its identifier, so a stale page's edit cannot reach a new roadmap at it. |
| `deleted_utc TEXT NOT NULL` | When. |

Trigger `tr_a_deleted_roadmap_is_not_reused`: `BEFORE INSERT ON roadmaps` refuses a number or an identifier in this table.

## Transitions

```text
confirmed ──archive──▶ archived ──restore──▶ confirmed
                          │
                          └──delete (title typed)──▶ gone (number and id kept in deleted_roadmaps)
```

Refused on an archived roadmap: `edit_roadmap`, `confirm_proposal` targeting it, `begin_roadmap_check`, archive.
Refused on a roadmap not archived: restore, delete.

## Delete removes

`roadmap_checks` for it (and so `roadmap_check_asked`), then the roadmap, which cascades `roadmap_items`,
`roadmap_item_needs` and `roadmap_item_conversations`. Never `conversations`, `exchanges`, `messages` or files.
