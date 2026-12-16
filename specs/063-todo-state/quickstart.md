# Quickstart: seeing 063 work

1. `pwsh scripts/test.ps1 -Build` (unit), then `-Category Smoke`.
2. With a test deployment (`tools/Parley.Screens hold` on the round in `artifacts/mockups/251/round/`), open the
   conversation: a to-do marked done shows "Done · <time>" on its entry and no "Done." entry below; press Close on an open
   to-do and it shows "Closed · <time>".
3. In the terminal, open the same conversation: Alt+d marks done, Alt+t closes; the transcript shows the state line under
   the to-do and no extra entry.
