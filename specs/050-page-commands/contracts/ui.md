# UI contract: Where a page puts its commands

- `<html data-commands="…">`: set by the head script; absent with script off.
- `section.rail-actions` in the side menu: what the server draws on every page with commands, unchanged.
- `section.page-commands.pc-<layout>`: the same element after the placer moved it. `role="toolbar"` is not added: it
  holds menus and forms, not a set of like buttons.
- `details.pc-more` > `.pc-more-list`: Main + More's menu; holds the moved commands themselves.
- `.pc-title`: a title row the placer makes around a bare `h1`.
- `--pc-h`: the pinned strip's height, for what must sit below it.
- Settings: `input[name=commands]` radios inside the Page commands fieldset.
