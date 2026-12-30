# Implementation Plan 084: Find in all projects

**Spec**: [spec.md](spec.md) | **Date**: 2026-12-30 | **Version**: 0.90.0, protocol 0.42, schema unchanged

## Summary

One new operator read, `find`, answered by each project's broker for itself. `Parley.Client` reads what was typed, asks every project at the
same time, puts the answers in order and has every sentence. The console's page `/Find`, its field in the top bar and the terminal's window draw that.

## Design

- **D1 `find(exchange | words, before, brief)`** (SPEC §10.2). Given a number it gives one line for that exchange. Given words it gives the
  conversations whose name has them all, and the messages that do, with a snippet. It writes nothing. No table is needed, so no migration.
- **D2 Going on is by what was read.** `FindRepository` reads messages backwards in runs of 100 and looks at the clock between two runs, so an
  answer always says the oldest message it looked at and where to go on, and always gets at least one run further. `brief` gives 300 ms, for
  a search while typing; otherwise it is the 1.5 seconds an agent's search has. A scan is stopped when its caller goes away.
- **D3 The matching is the agents' own**, one condition for both (`HistoryRepository`), so the two never differ in what a word is.
- **D4 `Parley.Client/Finding`**: `FindQuery` reads the text, with the reader of `alpha#351` that messages use. `FindReading` asks the projects.
  `FindOrder` sorts and says which line is marked. `FindWords` has the sentences. No surface writes one of its own.
- **D5 `ExchangeStanding`** has the state's words and is moved out of the conversation's page model. The chip on a message uses it too.
- **D6 `/Find`** is a GET. `/Find/Live` is another, and streams: after each project's answer it writes the whole list drawn again, ended by a character no page
  holds (U+001E), and the script shows the newest. Order and sentences come from the server, so no rule is written twice. `/Find` itself waits 700 ms for the answers
  when the browser has scripts, then draws what it has and lets the stream fill in the rest; without scripts it waits for every answer.
- **D7 The field** is a form that leads to `/Find`, so it works without scripts. The script makes it a combobox. On a phone the icon opens the same over the whole screen.
- **D8 The terminal's window** (F9) asks on Enter only.

## Constitution Check

The protocol gets one operator read and no agent operation: `Agents` is unchanged, and the test on its public surface holds it. Nothing crosses to an agent.
It is not recorded, because the record in §5.8 is of what *agents* read (the person's decision, 2026-12-30). Payloads stay inert: a snippet is
neutralised by the broker and encoded by the surface. The brokers know of no project: the console asks each. The approved mockups are `492-1` to `492-7`. Pass.
