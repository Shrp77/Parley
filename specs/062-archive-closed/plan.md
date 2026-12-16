# Plan: 062 Archive all closed

1. `Pages/Projects/Agents.cshtml.cs` `OnPostBulkAsync`: the `archiveclosed` filter drops `Closed`, keeping
   `!Archived && !HasOpenExchange`.
2. `Pages/Projects/Agents.cshtml`: the button's title says what it files.
3. Tests: BulkConversationActsTests, whose fixture holds an idle conversation exactly to tell the two rules apart, now
   expects it filed. Putting the old rule back fails three tests.
4. docs/operating.md; version 0.70.25.

No wire, schema or protocol change.
