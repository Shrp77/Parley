# Data model: Where a page puts its commands

One value, in the browser only.

| Key | Where | Values | Missing or unknown |
|-----|-------|--------|--------------------|
| `parley.commands` | `localStorage` | `toolbar`, `pinned`, `filters`, `rail`; no key for Main + More (Settings removes it) | anything else read as `main-more` |

Mirrored on `<html>` as `data-commands` before the first paint. Nothing is sent to the broker or written to a file.
