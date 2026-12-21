# Plan: Local time on every screen

Spec: [spec.md](spec.md). Drawings approved in exchange #239 (2026-12-21), with three changes the person made there.
Version 0.75.0. No protocol or schema change.

## What the person decided (exchange #239)

1. Export asks inside the menu (option A): *My time*, already chosen, or *UTC*, then *Download*.
2. A text export writes dates and times in the device's own format, whichever zone is chosen. No fixed year-first form.
3. The terminal's line "Times are local (...)" goes, as on the web pages.
4. A note about time names the actual zone and its code, for example "Times are Eastern Standard Time (EST, UTC-05:00).", never
   a computer's name.

## Decisions

1. **The browser says its time, in a cookie; the console writes it.** Times stand inside sentences, tooltips and labels, so a
   script rewriting `<time>` elements would miss some and would show one zone before another. The layout's first script puts the
   zone's offsets, its names, and the browser's date patterns in `parley.clock`; every later request carries it.
2. **The offsets are sent, not looked up.** Parley is built with `InvariantGlobalization`, so .NET on Windows knows no IANA
   zone and no culture anywhere. Turning that off would make the broker need ICU on Linux. The browser already knows both.
3. **The first page a browser ever opens is loaded twice**, hidden, because the cookie was not there yet. A page answering a
   form is never reloaded. A browser that keeps no cookie is not reloaded again, and gets the fallback.
4. **The cookie is untrusted.** Any program on another loopback port can write it. It is bounded, parsed strictly and refused
   whole if anything is wrong; it only ever becomes text, which the pages encode.
5. **One type holds a person's time: `PersonClock`** (offsets, names, `ClockForm`). Each request sets the browser's for itself;
   everywhere else it is the machine's. Everything that wrote a time through `TimeZoneInfo` takes one instead.
6. **The terminal and the command line ask the operating system for its format** (`MachineForm`): `GetLocaleInfoEx` on Windows,
   `nl_langinfo_l` elsewhere. Anything unreadable, or the `C` locale, keeps today's year-first form.
7. **The fallback** (scripts or cookies off) is the zone of the machine the console runs on, in today's form, with the note under *As of*.

Gregorian dates and Western digits are used whatever the locale's own calendar or digits.
