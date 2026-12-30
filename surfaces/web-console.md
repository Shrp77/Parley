# The web console

Read this before adding or changing a page, a box or a handler in the web console. The defences it must keep are also in
[`review/security.md`](../review/security.md). Retiring, purging, closing and every other destructive act have rules of their own: read [architecture.md](architecture.md),
*Surfaces*, before adding or moving one.

## One message view and one text box

- Every message is drawn through `Shared/_MessageBody`
  (Markdown by `MarkdownText`), and every box a person types in is `Shared/_Composer` (`ComposerBox`), its keys handled
  once in the layout as *What Enter does in a message box* below says. `OneMessageViewAndOneComposerTests` fails on a page
  with its own.
  A box whose words become one of the person's messages (SPEC.md §5.6) is a message box, decided by what it sends and not
  by a list of pages: it is drawn `Attach: true`, its form is multipart, and its handler places files through
  `ComposerFiles`; the paste and drop script lives once in the layout. A box that names or describes something (a
  conversation's name, an ownership line, roadmap text, a close reason) takes no files. The same test fails a page model
  that sends in the person's voice without all three. A message box also passes `Draft:`, a key naming its project and
  exchange or conversation, and the layout keeps its unsent words in `localStorage` until the form is sent
  (`MessageDraftsAreKeptTests`). It passes `Mentions:` too, the project's agents, and the layout's one script offers them when
  `@` is typed; a mention ticks a `Targets` box only where the form carries one, and never addresses by itself
  (`MentionsInEveryMessageBoxTests`).

## What it answers, and how forms are bound

- The web UI answers only loopback host names, the host it binds, and whole names the person lists in the deployment's
  `settings.json` (`webUi.hosts`, never a wildcard or an address) (DNS rebinding defence).
- No page can be framed, except the conversation page the console's own roadmap page frames (`embed` and
  `Sec-Fetch-Dest: iframe`, same origin only; `ConsoleHost.Embedded`). Embedding hides the project's name, so no
  other page embeds.
- A POST-only `[BindProperty]` is `[FromForm]`, and an `OnPost` parameter names its source (`[FromQuery]` only on
  purpose, as Files' Open). Forms post back to their own page and an agent's message renders as live links, so a
  field a form left out would otherwise come from the link. `FormBindingTests` holds it. Two forms post elsewhere:
  - All Agents' Close without answering submits the Inbox's own Close form (`asp-page="/Inbox"`), so the act and its
    words are the Inbox's. It is safe because the Inbox's `For` and `Exchange` are `[FromForm]`, so a link cannot fill them.
  - Open on this computer, in the file viewer (`_OpenHere.cshtml`, drawn by `_Document.cshtml`) and in the image
    viewer (a hidden form in `_Viewer.cshtml`, shown and aimed by its script), submits Files' own Open (`asp-page="/Projects/Files"`),
    so opening a file has one implementation. Its `file` and `inConversation` are `[FromQuery]` by design, filled by the
    page that draws the form; a link cannot submit it, because the POST needs the antiforgery token, and Open only reads
    a placed file of an allowed kind on this machine. Opened from a Files row, the viewer's script points the form at
    that row's `data-open`, the same handler with the page's own filter and page token, so Files keeps its place. Open and
    Folder serve only a browser on this machine (`FolderLimit.FromThisMachine`), and are not drawn anywhere else.
- On a page with a named handler, a form that posts to the page itself writes its address out (`action`, or `asp-page` with its
  routes). Without one it is given the address the page was asked for, so a page answering one button sends every other form
  to that button's handler (exchange 428).
- A page's own script posts through `window.parleyPost` (`_Layout.cshtml`), never `fetch` with a form: a page stays open
  across an update of the console, and that call renews a refused form token once before it says the send failed.
- Another device browses only what Settings allows (exchange 119): the console's folder dialog, a folder searched for
  repositories and one typed repository are held to `webUi.folderBrowsing` in `settings.json` (anywhere, only inside listed
  folders, or not at all) for any request that is not a loopback name from a loopback address with no forwarder's header
  (`FolderLimit`). This machine is never limited, and from another device the limit only narrows.

## Times

- **Every time a person reads is written by `LocalTime`**, in `PersonClock.Here`: the browser's in a request, the machine's in a
  tool (`specs/060-local-time/`). `TimesAreWrittenInOnePlaceTests` looks for
  one formatted by hand. A time under no day heading is `LocalTime.Moment`, which adds the date when it is not today's.
- The browser says its offsets, zone names and date patterns in the `parley.clock` cookie (`Shared/_BrowserClock.cshtml`),
  because the build is culture-invariant and .NET then knows no IANA zone on Windows and no culture. `BrowserClock` reads
  it. It is untrusted, since any program on another loopback port can write it: refused whole if anything is wrong, and only ever text.
- The first page a browser opens is loaded twice, and only a GET ever is. A browser that can't say gets this machine's zone
  and a note naming it, never the machine's name.

## Placed files

- A placed image is served to a browser to be shown only by the console's Media
  page (the viewer's Download saves that same response), and as a download inside a placed Markdown file's zip
  (`/Conversations/Document`), each after its leading
  bytes are checked (SPEC.md §9.5); `read_shared_file` reads a file as the person and records nothing.
- A placed `.md` or `.txt` opens where it is placed, in the console's viewer (the owner, exchanges #117, #118, #121):
  drawn as a message is, never served as a document, up to 1 MiB; a `.md`'s bare-name references to images placed in
  the same conversation are shown and nothing else is fetched (SPEC.md §9.5, the third recorded reduction).

## Pages, commands and the graph

- **The look** is Material 3: `specs/035-material-3-web-ui/audit.md` covers every page and control, and
  `specs/042-theme-and-layout-refresh/` the themes and the phone, tablet and desktop layouts. The person's inspiration images
  are in the git-ignored `artifacts/inspiration/`.
- **The Agents grid is one line an agent**, Register is a two-tab dialog (tick agents on this machine, or a new repository),
  and Browse opens a Choose a folder dialog. UI work starts with high-fidelity mockups the owner approves.
- **A page's commands are drawn once by the server, in the side menu.** The frame's script moves that one section into the
  page by the browser's choice on Settings (Main + More by default, Toolbar, Pinned bar, With the filters, Side menu), kept
  in `localStorage` (`parley.commands`). With no script, or if placing fails, they stay in the side menu
  (`specs/050-page-commands/`). A conversation is the exception, and the choice does nothing there.
- **A conversation's own five buttons are in the side menu, in a part of their own** (`specs/075-conversation-sidebar/`):
  *Waiting on you*, *Other conversations*, *Details*, *Find* and *Show only some*, the same five on every conversation, in view with the
  menu open or folded at 1280 by 720. Room for them is taken from every row's spacing on every page (`--rail-row`, `--rail-pad-folded`), never
  from one page and never by hiding a button. Each is a link to its part, which a script makes a `data-pop` button that brings the part out of the closed
  panel, beside it and over the conversation. A new part needs its button and its rule
  (`ClosedPanelBringsOutOneBoxTests`). Pressed with a key, a button takes the focus into its part, and Escape takes it back. A framed page has
  no side menu and draws them itself.
- **A conversation on a phone has no side menu and no panel.** The parts are sheets from the bottom. The top bar brings them up, with
  *Waiting on you*, *Details* and *Find*: `data-pop` buttons worked by the same script (`@section TopBar`, `data-pop-topbar`). *Other
  conversations* is the last part of *Details*, and the links are in it too. The script marks the page `.sheets`; a framed page
  and a page with no script keep the panel (`specs/070-phone-conversation-sheets/`). A phone draws only those three. A tablet and a
  desktop draw only the side menu's five, so a part has two buttons and one of them is in view: the script gives the focus back to that
  one. A short word is drawn under each icon, and the button's name says it in full, with the count.
- **A conversation's top bar has two lines** (`header.in-conversation`): small, the project, the build and when the page was read;
  then the name. The state is in `#conversation-state` (`_ConversationState`, `@section State`), beside the name on a desktop and under
  it on a tablet and a phone, and takes no room while it is empty. It is `DetailModel.Tags`, drawn by the list's own `_StateTag`; the
  follow replaces it, and the digest is over it. A phone leaves out *Waiting on you*, which its button says, and there the name and the
  state are one link (`.where-show`) that does what the bar's *Show* does, drawn when the bar would offer it. A phone also leaves out when the page was read, which is at the foot of *Details*, and the bell, which is
  *Notifications* in *More*, with its count on *More*. Every other page keeps the bell in its top bar.
- **Being connected has no sign.** When no project's seat is held, the frame says *Not connected* with an icon, `role="status"`, in the
  place of the state. It is true as of the page's own reading and is not asked again while the page is open. A page that defers its
  reading (the home page) draws it hidden and shows it by the answer to `Presence`.
- **What waits on the person in a conversation is one list, drawn once** (`_WaitingOnYou`, `WaitingHere`), for the box, the phone's sheet
  and the open panel. No pages and no groups by agent: the title and the foot stay, and the entries scroll. Every line names its
  exchange. The server draws it oldest first; the script turns the elements themselves round by `parley.waiting.order` in
  `localStorage`, so the keyboard meets the order that is seen. An entry's place is by age, and no sorting changes it. A follow keeps
  the order, the scroll place, the entry marked and the focus.
- **A held step has no button, no link and no count** (`_HeldSteps`, `HeldStepWords`, SPEC.md §5.3), and an address in one is shortened.
- ***Ask which are still open* has two forms of one round** (`StillOpen`): the Inbox's asks about questions in every conversation, a
  conversation's asks there alone, to-dos included. Who was asked, when and what they answered are read from the record, never
  from what the console remembers.
- **Who the words go to is one list of boxes** (`_ToBoxes`, `Targets`), in the message box's own form. The To line and *Choose recipients* are drawn from
  them, so nothing can name one agent while the words go to another; with no script the boxes themselves are in view. *Reply to this* takes
  the names' place, because the words then go to that agent alone, and the ticks are kept for when it is cancelled. The follow replaces the
  boxes and the script puts the ticks back, so who is ticked is left out of the region's digest (`TheToLineTests`).
- **What Enter does in a message box** is the browser's choice on Settings (Enter sends by default, or Enter starts a new
  line), kept in `localStorage` (`parley.enter`) and set as `data-enter` on the root before the first paint. The one key
  handler has three paths into one `send`: a box that holds one line (`OneLine`, `data-one-line="true"`) sends on Enter,
  with or without Shift or Ctrl, whatever the choice (exchange 216), and each choice has its own path. A one-line box draws its own
  note; any other box draws both key notes and CSS shows one; every button that sends the person's
  words carries `_SendMark`. The terminal always sends on Enter (`specs/051-enter-key/`).
- **A message's header says its exchange's number and state in a chip, and the rest is behind its info button**
  (`specs/071-exchange-chip/`). The chip's words are `DetailModel.ChipOf`'s, read from the exchange's record and never
  from the words. The full header is a `<details class="msg-info">`, so it works with no script; the follow redraw reopens
  the ones that were open. *Waiting on you* and the to-do's mark stay outside it.
- **Every code block has a Copy button in its corner**, drawn by `MarkdownText` for a message and a Markdown file alike and
  worked by one script, `Shared/_CopyCode.cshtml` (`specs/069-copy-code/`). It holds no text, so Find and *Copy text* never
  meet it, and it is shown only where the script runs.
- **What an act on the list did is said once, from TempData** (`AgentsModel.Did`), never from the address, which anybody can write a
  link to. Its words are `ArchiveWords`', and a row's tags `StateTags`', as in the terminal.
- **Each part of a row in the Conversations list has a fixed place** (`specs/080-working-state/`), so the first tags of all rows start
  at one pixel and all rows are equally high. The list asks its own width, not the window's, because a pinned graph takes half of it
  (`@container grid`): *State* is a column down to 56rem, then a line under the name, and at 40rem the time is short, *Archive* is an
  icon of 48px, and the opened row says what was left out. A row with an agent at work has an empty `.row-act`, never one cell
  less. A new part needs a place at each width.
- **The Conversations list's place (the agent picked, the switches, the order) is one type, `ConversationsPlace`.** Every
  link and form that changes the list or acts on its rows takes the place from it and hands it on, and so does the way
  back from *End selected* and *Destroy* (FR-011 of `specs/068-hide-agent-only/`). A conversation's own page does not
  keep it.
- **Who is at work is said on the Request it holds, and nowhere else on the page** (`WorkHere`,
  `specs/076-work-in-the-request/`). `WorkHere` decides where, for this page and the terminal's room; whether an agent is
  busy is `Activities`', and whether it has stopped is `NotWorkingHere`'s. The strip (`_WorkStrip.cshtml`) is in the
  Request's bubble and in the followed region, on a closed Request too. An agent can have a row on several Requests, so a row's `id` is the
  agent and the exchange, and the script finds an agent by `data-work`. Under a Request `.stopped-line` says who stopped and sent
  nothing, and `.end-line` is last: that the conversation is finished, or that the agents could not be read (`AgentsProblem`), and then
  nothing says who is working. Both are plain text, no live region. The bar
 (`_WorkBar.cshtml`) is the first row of the message box and is swapped
  beside it by the follow, which puts back the lists that were open and the focus (on the row, when what had it is gone; then
  on the entry; then on the bar, or the message box's form with no bar, never its text box, which opens a phone's keyboard).
  In a window under 600 px high (a phone held sideways) and on a phone the bar is not drawn, because it left the messages no room. While
  the filter is on it is there, with *Show everything*; in a low window it is one low row and the text box gives up the height. A framed
  page has no top bar, so its bar is always drawn.

  A strip grows at an entry's foot, so what is being read is the first entry that starts in the upper half of the screen, and
  one that spans that half only when none does. `parleyReading` is that one rule, for the follow, for every choice of what to
  show and for the page that answers *Mark as done*, and its `back` is the only thing that puts the reader back: at the first
  entry in view that is still shown, since a filter can hide the one being read; the terminal's `SameReading` is the same.
  Putting the reader back ends a glide, so after a press or a move through the history the follow watches the page frame by
  frame (`watch`) and makes no read until it has stood still. A read already on its way is dropped and made once more then. A
  refresh is held for five seconds at most, from the first time it was held until it is drawn, however often the person presses. A page opened
  at a message is watched too, through its loading and the glide after it, and the five seconds start again once it has loaded.
  It counts frames because a slow device draws them far apart, and it keeps no position. An agent's messages are marked at the
  same moment, so nothing that marks them may take room (`li.turn.kin`, `.kin-note`), or the glide ends beside its message. A
  minute that passes moves the digest, so neither the strip nor the bar is a live region.
- ***Being worked on* has two forms of one choice**: a tick in the filter row, and `working=true` in the address, which the
  bar's links carry and the server draws, so it works with no script. The address alone keeps it: the other filters are in
  `localStorage` too, and this one is not, or a later visit would hide a new question. While one thread is shown the filter
  is not in force, and the bar does not say it is. Only the server reads the address a page is opened with; the script takes
  its answer (`data-working`), writes it back in one spelling (`addressed`), and reads only that. Every choice goes through
  `choose`, and every move through the history through `parleyMoved`, which the sheets' `popstate` listener calls, because
  only it knows whether a sheet's entry was left (`over`): Back and Forward show what their entry says, but a move onto or
  off a sheet's entry keeps what is shown and puts the entry right. A choice, or a sheet closing over one, that hides the
  message the address names takes it off the address. A send or a reply that went, or may have, turns it off, with a script
  and without (`parley:sent`, `OnPageHandlerExecutionAsync`), because the new message has no strip and would look unsent, and
  with it every filter when any would hide the message (`data-just-sent` for a send with files); Mark as done, Close,
  *Start it* and *Ask which are still open* leave it. With no script a link to a hidden message, such as one in *Waiting on
  you*, still shows that message (`:target`). It keeps the Requests with a strip, worked on or stopped, and each one's latest
  message, and hides notes and placed files. With no strip the bar says that no Request is *known* to be worked on, never
  that none is.
 The bar names both kinds of agent, on a line each, from the same list as the strips (`DetailModel.Work`), never
  a second reading. Its words take two lines at most at every width and text size: they are written whole, for a screen
  reader and the title, and the style cuts the names, never the count.
- **On a phone the message box is one row that is always there**: the words, the paper clip, *Send*. Tapped, it says who the words go to
  and grows with them to five lines, then scrolls. While the focus is in it, `data-typing` on the root hides the bar of pages and the
  timeline; it is the focus that decides, never the window's height, and with no script `:focus` does it. The attribute goes a moment after the focus
  does and a press in the box keeps the focus, so *Send* never moves from under a finger. A reply, a refused send and attached files have rows of
  their own above it and are never put away. Only a conversation's page sets `interactive-widget=resizes-content`: on another page the bar
  of pages would stand on the keyboard. `keepPlace` keeps the message just above the box where it is while the box and the keyboard come and go.
- **What is stacked shares its edges.** The bar over the message box has no ground of its own: it starts where *To* and the box start and
  ends where *Send* ends. The buttons under a message are one height. Everything in a sheet starts 16 px from its left edge.
- **The message box is at the bottom of the screen because the page is a column**, at least as tall as its room, and the box takes
  the space left above it. It stays `position: sticky`, never fixed: the folded box, `--composer-h` and the phone's bar of pages
  need it so. Where the panel is above the conversation (60rem and under) it scrolls in itself, and with no script it comes after,
  or a long one pushes the box off the screen. Measure a change to it in a real browser, short and long, at the three sizes.
- **An agent that read the person's message and stopped is said in the same strip**, with *Start it*
  (`NotWorkingHere`, `specs/059-says-not-working/`). It says *has stopped, and still has work to do here*, or *is not working* with the reason, never *held up*: it does not
  ask whom the agent waits on in other conversations. A start that ended with the work unfinished says when it began and stopped, and offers
  *Start it again*. One that waits for memory says so, with *Start anyway*, whose form field is `anyway`, so a *Start it* on a page drawn
  earlier never overrules the wait. An attached agent needs a turn known to have ended since it read the message, and while a project cannot be read it *may
  not be working*, with no button. Its reasons and its offer come from `WorkNow`, and the press decides again. While Claude cannot work on the agent's machine
  (`RestReason.Runner`) nothing is offered: the notice says why, and the banner says what to do. The button names a form outside
  the followed region, because a token inside it would change the region's digest at every read. `StartsAsked` keeps the start asked, in
  memory, so one press is one start whichever window made it.
- **Computers (`/Computers`, `specs/081-memory-use/`) says how a computer's memory stands**. A line that says *waiting for memory* links to it with *See memory* in the Inbox,
  in a conversation's work and on the agent's page. The list of all agents, the graph and its menu, the work bar, the move page and a page embedded in another
  program only say it: the menu keeps its few acts, and the others have no room or nowhere to go. Its words and its sums are `MemoryWords`', which the terminal's *See memory* shares: the parts are in tenths of a GB, so they add up to
  the whole as it is written. It asks every project that has an agent there, because a node names to a broker only that project's own work. It is
  changed in place every ten seconds, a `data-live` part at a time, so focus, scroll and what is open stay; nothing in such a part may hold a token, so
  *Forget* names a form outside them. The graph is laid out in percentages by `MemoryChart` and its readout reads the table under it. Windows' memory is
  never called free.
- **Adding a computer (`/Computers/Add`, `specs/083-add-computer/`) shows commands and runs none.** Every choice is in the address, so there is nothing
  to store and Back works; `AddChoices` reads and checks each one, and only what it passed reaches a command, because a link can be made by anybody.
  The project field is `into`, not `project`, which the frame takes for being inside a project. A step's words are in `StepWords`, and the saved
  file (`as=file`) is made from the same blocks; what a text cannot ask or show goes by `saved`. What `parley connect` prints is in `ConnectWords`, for the
  command and the page. The lines for Antigravity come from `AntigravityRules` and are never written to its file. `ThisComputer` says the name, the account and
  whether SSH answers here: a test gives its own, because the real one looks at the machine it runs on.
- **An agent that is not set up is a second kind of hold on the same banner** (`WorkHold`, with `RunnerHold` and `SetupHold`;
  `specs/065-says-why-not-set-up/`). Its words are `SetupHolds`', for every surface, and none is written in a page. It is said of
  an agent that is not attached, where a runner's hold is said of one that is (`SetupHolds.HeldAcross`: attached in any project, it
  took its name there and works). Every place that would offer *Start it* (never *Start* on the agent's own page, which reads the setup again) offers *What to do*, which opens the banner's steps
  (`_HoldAct`). A start that is pressed all the same is asked, since the file may be right by now, and answered with the node's reading of it.
  A reason about the runner's own file (`.agents/mcp_config.json`) is told by its path and has its own banner and key
  (`SetupHolds.KeyFor`), because `parley enroll .` fixes it and `parley repair` does not.
- **A missing folder has no steps but a question** (`WorkHold.Question`, its words in `MissingFolders`): Parley can't tell moved from deleted, so it gives
  an answer for each. **A move of a repository has one page and one address** (`/Projects/Move`, `specs/067-moved-folder/`), read from the
  banners' shared read (`RunnerBanners.MoveOf`); `steps=true` in the address is how a page left open knows that its move has ended. Its words are
  `Moves`', for every surface, and whether the folder is safe is `RepositoryMove`'s alone: a read that missed a project is never safe.
- **The graph says what its filter leaves out at work** (`WorkPicture.Outside`), so an empty picture is never taken for nothing happening.
- **What counts as held up has one rule**, `WorkNow.Stalled`, for the graph and All Agents' Held-up work. Nothing on the
  graph posts anything new: every entry is a page that already asks (`specs/044-graph-actions/`).
- **When Claude cannot work on a machine, one banner says it**, a machine and a reason, on every page (`RunnerBanners`,
  `RunnerHolds`, `specs/049-runner-cannot-work/`). Every page shares one read at most every five seconds; a page that waits for
  brokers waits for that read when it is older, and the home page, which does not, asks for the region once loaded and every 30 seconds after. One project's read is
  given five seconds (`RunnerReading.ReadFor`), so a hung broker cannot hold every page. Its help is a `<details>` that a script lifts into a dialog, so it works with no script. A held-up card for
  such an agent links to the banner instead of offering *Start it*. No act the console offers gives a turn to a running agent
  whose runner cannot take turns (`AgentState.CannotWork`, from `RunnerHolds.HeldBy`, and from `SetupHolds` for a setup that is wrong), since the turn would stop the same
  way (FR-009): the card's *Start it* and the Inbox's *Ask to look now* are withheld; *Restart* stays. *Start everything* is a page (`/StartHeld`), because
  the held-up region is refreshed and holds no form; it plans with `StartEverything` and starts with `StartEverything.PressAsync`, the press the terminal's Alt+h uses too.

## Start, Stop and Restart

- **The bar over the ticked agents acts by `AgentActs` and `AgentActing`** (`specs/079-stop-the-ticked-agents/`; [architecture.md](architecture.md)). Its counts are
  drawn by the server for each row and added up by the script, never worked out in the script. On a phone it stays above the bottom navigation,
  with the three acts on it, and *Add to project* and *Start a conversation* in a menu; every target there is at least 44 px, the tick boxes included.
- **The question is one partial, `_ActQuestion`, and one address, `/Projects/ActMany`.** A link marked `data-act-ask` opens it in a dialog, from the bar, an
  agent's page, the graph and a held-up card alike; with no script the same link is the page. *Start* asks nothing: it is a POST
  with the antiforgery token.
- **A notice says who is stopping, or who is stopped** (`_StopNotice`, `StopShown`): on the agents pages always, on other pages only while messages wait for a stopped
  agent, in a conversation only of its own agents, beside the message box (`_StopBar`). While any agent is stopping it speaks of
  those alone.
- **A stop is never ended by accident.** Only a button that says *Start* ends one. *Start everything* and the Inbox's *Ask to look now* leave a stopped
  agent stopped, because the broker takes a person's start as the end of a stop.
- **A project that could not be read may hold a stop**, so *Start it* and *Restart* are not offered in the graph and on a held-up card while there is one.

## Find in all projects

- **One search over every project** (`specs/084-find/`): the field in the top bar (`_Find`, `_FindScript`), the page `/Find`, and `/Find/Live`, which streams whole
  drawings to the script, one after each project's answer, ended by `FindShown.Ends`. The field is a form that leads to `/Find`, so it works with no script.
- **What was typed, who is asked, the order and every sentence are `Parley.Client/Finding`'s**, and the terminal's window uses the same. The script only
  shows what the server drew: it sorts nothing and writes no sentence of its own.
- **One match is marked (`gf-only`), never opened.** Only a click or Enter goes anywhere.
- **`/Find` and `/Find/Live` are GETs that change nothing**, and a search is not recorded, by the broker or here.
- **`/Find` sets `ViewData["Deferred"]`**, as the home page does, so its frame waits for no broker. `_DeferredFrame` asks for what the frame left out: the banners, the file problems,
  the count on the Inbox entry and *Not connected*.
- `_FindScript` is drawn at the end of the body, because it needs the page's `<main>`. While its panel is open the page is not reloaded for news.

## Somebody else's text

- **Anything drawing somebody else's text** (a payload, a broker detail, a path, a log line)
  neutralises control characters one for one and keeps every header at column zero with
  nothing else there.
