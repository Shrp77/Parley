# Plan: 062 Archive all closed

1. `Pages/Projects/Agents.cshtml.cs` `OnPostBulkAsync`: the `archiveclosed` filter drops `Closed`, keeping
   `!Archived && !HasOpenExchange`.
2. `Pages/Projects/Agents.cshtml`: the button's title says what it files.
3. Tests: BulkConversationActsTests, whose fixture holds an idle conversation exactly to tell the two rules apart, now
   expects it filed. Putting the old rule back fails three tests.
4. docs/operating.md; version 0.70.25.
5. A1: `ArchivedWork.CountAsync` (Parley.Client) counts them by listing with archived ones included, at most ten pages,
   only when some are hidden; `ConversationsView.Hidden` takes its result, null when it could not be read. The web page
   and the terminal's project read both use it.
   The fake broker reports the archived count and records which conversations it was asked to archive.

No wire, schema or protocol change.
