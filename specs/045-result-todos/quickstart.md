# Quickstart

1. The person sends `billing` a Request.
2. `billing` calls `parley_result` with `outcome: "done"`, its text, and `todos: ["Merge billing PR #152"]`.
3. The Inbox shows the Result under Closed and "Merge billing PR #152" under Waiting on you, marked a to-do.
4. The person presses *Mark done* (web) or Alt+d (terminal). `billing` collects a done Result with the to-do attached.
5. Had `billing` proposed closing the conversation while the to-do was open, that last Mark done is the person's yes,
   and the conversation closes once everybody asked has agreed.

The screenshot round `rounds/045-result-todos` shows steps 3 and 4.
