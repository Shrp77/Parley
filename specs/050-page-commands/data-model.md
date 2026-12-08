# Data model: Where a page puts its commands

One value, in the browser only.

| Key | Where | Values | Missing or unknown |
|-----|-------|--------|--------------------|
| `parley.commands` | `localStorage` | `main-more`, `toolbar`, `pinned`, `filters`, `rail` | read as `main-more` |

Mirrored on `<html>` as `data-commands` before the first paint. Nothing is sent to the broker or written to a file.
