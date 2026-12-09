# UI contract: Where a page puts its commands

- `<html data-commands="…">`: set by the head script; absent with script off.
- `section.rail-actions` in the side menu: what the server draws on every page with commands, unchanged. In
  any layout but Side menu, one with no command in it loses that class and is set `hidden` where it stands.
- `section.page-commands.pc-<layout>`: the same element after the placer moved it. `role="toolbar"` is not added: it
  holds menus and forms, not a set of like buttons.
- `details.pc-more` > `.pc-more-list`: Main + More's menu; holds the moved commands themselves.
- `.pc-title`: a title row the placer makes around a bare `h1`.
- `.pc-<layout>` on the moved section (`pc-toolbar`, `pc-pinned`, `pc-filters`, `pc-main-more`); `.pc-pinned-strip` on
  a conversation's section, pinned first in its column; `.pc-pinned-title` on a title row the Pinned bar layout holds
  at the top.
- `--cmd-h` on `<body>`: the pinned strip's or pinned title's height, for what must sit below it; 0 while a
  conversation's panel is kept open.
- Settings: `input[name=commands]` radios inside the Page commands fieldset.
