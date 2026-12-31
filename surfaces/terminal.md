# The terminal surface: keys and threads

Read this before adding a key, a dialog, a view or a handler to the terminal surface. Retiring, purging, closing and every other destructive act have rules of their own: read [architecture.md](architecture.md),
*Surfaces*, before adding or moving one.

## Keys

Every action is Alt plus a letter, or a declared chord, and menus open with F10. A plain character is
never an action: no command or key the surface takes may be a printable character pressed without Alt or
Ctrl, except Space, and Space only where nothing types. Named keys may act unmodified where a place says
so (Enter, Escape, the function keys, the page and arrow keys in a list of ticks). A focused view is
offered a key before the surface's own handler, so Enter is taken on the box itself. Enter sends;
Shift+Enter, Ctrl+Enter or backslash then Enter make a line break. A conversation is tailed only for a
reader at its end.

Every key is declared in one table per type (`CommandManager<T>`, built by the type's
`IKeyTable<T>.BuildTable` and listed once in `CommandTables`): the surface's in `ShellCommands.cs`, each
dialog's in the dialog, every dialog a place of its own, read-only ones included. A table holds commands
(named on screen, with the place they are live in and a condition for whether they are live now), the
keys views take first (a list's cursor keys, the box's editing keys, a list's own Enter) and the keys the
surface takes with no label (`KeyHandler<T>`: Tab, Ctrl+Q, F8, F10, a pane's Enter, the completion
list's arrows). Dispatch, the status line, the menus and a button label that names a key read only it;
button labels are `Name (Key)`.

No key handler is written by hand: every dialog derives from `TableDialog<T>`, whose sealed `OnKeyDown`
only asks its table, and `Shell.OnKeyDown` is a fixed body that does the same. The only key-event
subscriptions are in `KeyRouting.cs`. A table refuses to build when a command shares a key with another
claim in a place, its layers included, or is unreachable, plain or has both a letter and a chord; the
tool builds every table (`CommandTables.BuildEvery`) before it takes the console, so a refusal is a
plain message saying which kind and exit 70. `CommandTableTests` holds the check.

### What the probe holds

`KeysTakenBeforeTheTableTests` (both unit) holds the rest by reflection: every view opened as a session
builds a table, is listed and derives from `TableDialog<T>` (the surface aside); the only key handler
overrides are the dialog base's and the surface's, and each calls only what it names; no toolkit hook a
command reaches (`OnAccepting`, `OnActivating`, `OnHandlingHotKey`, `OnCommandNotBound` and the like) is
overridden unless the test's `OverridesOfCommands` names it with a reason (none does), and the probe
counts such an override as answering; the only key-event subscriptions are `KeyRouting`'s four; nothing,
anywhere, reaches the application's keyboard or bindings, a shortcut's `BindKeyToApplication`, a static
toolkit member over key bindings (`ListView.DefaultKeyBindings`, `View.ViewKeyBindings`,
`Application.SetDefaultKeyBinding`) or a static toolkit key (`PopoverMenu.DefaultKey`), or hands out hot
keys (`AssignHotKeys`); no view the terminal makes reads a hot key from its title: a toolkit view that
reads one by default is made with `HotKeySpecifier = Plain.NoHotKey` set in its initialiser
(`new ListView { HotKeySpecifier = Plain.NoHotKey, ... }`) or is `PlainButton` or `Plain`, which set it
when made, and `HotKeySpecifier` is set to nothing else, so a title or text set on one later binds
nothing, and every view the probe builds has no hot key. The toolkit's own `TextView` context menu
(Shift+F10 or a right click in the box) is outside this: the toolkit makes it, as a `PopoverMenu` whose
items read hot keys from their titles (`_Select all`, `_Delete All`), and it is older than the check, a
recorded gap rather than something the check holds. And a key or hot-key binding, a command, a key set on
a toolkit view, or a handler for accepting, activating or a hot key is added only while a pressed pane or
dialog is built: in its constructor (field initialisers included) or a non-virtual method of the same
type that only that construction calls, never in a lambda, an override such as `EndInit`, a method the
surface calls such as a pane's `Show`, or the surface; and there unconditionally: no branch, loop or
`catch` may skip, repeat or choose it, nor a call to a construction method that binds. One call is
excepted by name, the toolkit's `MenuItem` constructor in `MenuBarView.Views`, and each line it makes is
checked: no key, no hot-key binding in it or inside it, and no key binding but those a toolkit line made
with no key carries. It also presses every pane, as a real `Shell` builds and wires it and after each
pane's `Show` with a row, and every dialog in memory after `BeginInit` and `EndInit`, built through every
constructor, private ones included, in every shape its own arguments can take (each flag both ways, every
value of a choice, null and a value for what may be null; an argument's contents are not varied, which is
why construction may not branch), every list given rows, with every named key and its chords, Alt and
Ctrl with each letter, and plain letters, digits and a few marks: a key taken must be claimed in its
place; one a command names must be handed to the table first or be listed in the test's `TakenAsNamed`;
and a plain character taken by a view that does not type fails whatever claims it. Tab is not pressed,
and a key a view binds, as a key or a hot key, is read from its bindings rather than pressed.
`NoTwoActionsShareAKeyTests` and `KeysNeedAModifierTests` hold the drawn surface to it.

## Threads

The work queue runs on the thread pool and most dialogs open after a read, so `Prompting.Open` hands the
open to the loop (`Prompting.Marshal`, set by `TerminalCommand`). Never open one from the pool directly.
What the loop has not started within five seconds is given up, never done late (a late dialog could not
be closed). Work off the loop reads the box with `Line.WrittenOnTheLoop` and changes it with
`Line.Rewrite`, read and written in one turn, because the toolkit's text view throws when it is read or
changed while the loop draws it or takes a key, and a key typed between a read and a write is lost. The
harness never pumps a loop and leaves `Marshal` unset (only the `OwnsTheMarshal` collection sets it,
alone), so a driven test must not press a key that starts queued work that opens a view and then draw on
its own thread in the same breath: call the handler and `await shell.Settled`.

## What waits on the person

- **A held step is a line, never a row** (`HeldStepWords`, SPEC.md §5.3). The Inbox and the room draw it under what it is held
  under, as they draw who is held up (*billing waits for orders*). Enter and every command do nothing on such a line, and it
  is counted nowhere.
- **A list draws at most three steps, and the transcript draws all**, beneath the Request. A picker, which has one line for each
  entry, says how many more there are.

## The lines above the agents

- **Every line names one key, `Alt+l`**, so with more than one thing to open it asks which (`Shell.OpenWhatToDo`). Opening one of them
  would make the other lines untrue.
- **The steps of a move follow it while they are open** (`MoveView.Follow`, from every read of the projects): the person is waiting for
  them to say that the folder is safe. They redraw only when a line changed.

## Who is at work

- **An agent at work is said under the Request it holds** (`Transcript.SayAtWork`, `specs/076-work-in-the-request/`), such as
  `◆ orders is working on this with 3 helpers, 6m`, with a second line for the others it holds here. Where and in what words is
  `WorkHere`'s, as on the web page, never worked out here. `Alt+b` on the agent lists its helpers.
- **`StoppedWork` says who stopped with nothing sent, and when a conversation is finished** (`specs/080-working-state/`). The first is
  under its Request. The second, and work an agent linked only to the conversation, are at the end of the room
  (`TranscriptRegion.AtTheEnd`).
- **A row in the list of conversations has its tags straight after the name** (`StateTags`), so a narrow pane cuts the rest first.
  The filter for those being worked on is the web console's only. What an archive left is said in `ArchiveWords`.
- **What is being read stays where it is when such a line comes or goes** (`TranscriptRegion.SameReading`). The lines come at a
  message's foot, so what is held is the first message that starts on screen, unless the one before it takes up more than half of
  the room. A reader at the end is tailed instead. The web page's `parleyReading` is the same rule: change them together.

## Acting on agents

- **Space ticks the agent under the cursor, and Enter opens what can be done** with the ticked ones, or with the row when none is ticked
  (`TickedAgents`, `specs/079-stop-the-ticked-agents/`). Space is this list's own key because nothing types there. The ticks are cleared after an act.
- **Whom an act reaches and its words are `AgentActs`'**, as on the web page. This surface only leaves out an act that reaches nobody.
- **`ActQuestion` is the one question**, for a row and for ticks. Its choices are in view at 80 by 24 whatever the length of the text above them: the frame
  and its shadow take three lines, so measure a change on the drawn screen.
- **Who is stopping or stopped is said on the message line only while nothing else is.** What an act came to, and any refusal, takes its place.

## Find in all projects

- **`F9` opens `FindWindow` from any view** (`specs/084-find/`). It looks on Enter and not while typing, with the console's reader, order and sentences
  (`Parley.Client/Finding`). What is said of a search is lines of the same list, which the cursor passes over.
- **A search holds the surface's queue**, so it is cancelled when another begins or the window closes.
- **Going to a line goes into its project first** (`Shell.GoTo`), and asks before it leaves unsent words.

## Reads, screens and text

- **A read can land after the person has moved on.** Enter and Escape read a project off the work queue, so
  `SelectAsync` draws only while its project is still in view, and never clears an open conversation. A conversation's
  id is unique only within a project, so the follow loop compares the project too (`Transcript.OpenIn`). The
  terminal's box belongs to one project and conversation (`_lineFor`). Anything new that draws from a read checks the
  same. The list of conversations is drawn only if the agent picked and both switches are still as they were when it was
  asked for, so whatever changes one of them queues a read of its own.
- **Hold screens to what is drawn, not what is held in memory.** Read the laid-out screen or
  `Driver.Contents`, not a field, and press a key rather than calling its seam.
- **Anything drawing somebody else's text** (a payload, a broker detail, a path, a log line)
  neutralises control characters one for one and keeps every header at column zero with
  nothing else there.
- A person speaks to an agent only with a Request. An agent's row menu in the terminal has one
  ownership entry, *What this agent is responsible for* (`Alt+n`).
