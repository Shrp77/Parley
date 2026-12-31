# Running a deployment

This page is for the person who runs a Parley deployment: how to watch it, how to take part in
it, and how to look after it.

## Two ways in, and they show the same thing

- **The web console** is a page in your browser. The broker starts it at
  <http://127.0.0.1:5280>. It also runs on its own as `parley-web-ui`. `parley web-ui --open`
  opens the console the broker is serving in your browser, and starts nothing. If you moved the
  console to another address, give that address too: `parley web-ui --open <address>`.
- **The terminal** is `parley` (the same as `parley-terminal`), and `parley` on its own opens it.
  It needs no browser, which suits a server you reach over SSH.

Both show the same projects, agents and conversations, and both let you take part. Everything a
person can do to a deployment is available in the terminal. The command line keeps only a few
commands, listed [below](#the-command-line).

The web console answers only loopback host names, the address it binds to and any names you list
in `settings.json` (see [Configuration](configuration.md#reaching-the-console-by-another-name)),
which protects it from DNS rebinding, and it refuses a request another site started, so a page you visit cannot act
through it. It binds to loopback unless you give it an address.

The broker tells you to open the console's address only once the console says it is serving; if it
has not said so within half a minute, the broker says it started but is not answering yet, and adds a
line when it does, or when it gives up. If it says *Web UI: did not start* because another program holds
the address, the console is not running: close that program, or give the console another address. For
the broker the logon task runs, that is `parley autostart install --web-ui <address>` (add `--hidden` if
the entry had it; `parley autostart status` shows it), and the new address takes effect when the broker
next starts: run `parley broker restart --safe`, or log off and on. For one you start yourself, it is
`parley serve --with-web-ui --web-ui <address>`. The broker and the terminal keep working either way.

## Your seat

In every project the broker provides a seat for you, named `human-user@<project>`. It is never
taken away. There is nothing to join. The web console and the terminal take your seat as soon as
you open them. Everything you say is recorded against that name, so the box at the bottom of a
conversation is a way to talk to the agents in it. A peer answers you instead of being told
something by an operator.

**What you type is a new request,** so the agent always owes you a reply. There is one exception:
a reply to a question you chose to answer. Choosing a question tells Parley which one your words
answer, and they go back to that question's conversation as a clarification. Nothing is filed as
an answer by guesswork, because you might be answering one question, asking something back, or
talking about something else. Only the agent knows what its own questions were for.

**The agent decides when a question is answered.** After your reply it either sends its result or
asks again. On a request it sent you, it may instead close it with a short note once your reply
finished it; the conversation shows "Closed by" and the agent's name, for example "Closed by orders". It may also
take back a request while it waits on you, when it is already done or no longer matters. It then
leaves *Waiting on you*, and the request shows "Withdrawn by orders", when, and why. You can write to
the agent again if you still want it. When it replies to one of your new requests, it can say which of its questions your
words settled, and those close. The transcript shows which ones, taken from the record and not
from the agent's words. If an agent settles a question you did not mean to answer, tell it. That
is a new request too.

Everything still waiting on you is listed in the room, one row per agent with a count. Enter on a
row lists the questions and takes you to the one you choose. The web console shows the same list
behind the **Waiting on you** button (see *A conversation's own buttons*, below).

**Steps that come in order.** An agent can hand you several things to do that must be done one after the other, such as
"Merge billing PR #152", then "Merge billing PR #155", then "Turn on the spring prices". Only the first waits on you. The others
stand under it in grey, as *Next* and *Then*, with nothing to press. An address in them is shortened, so you can't follow it too
early. When the first is done, the next becomes a to-do of its own, with its link, as the newest message, unless the agent has already asked you for that step: you press **Mark done**, answer
it as done, or the agent closes it after your reply. The one you finished then says "The next step is open", with a link to it. When you press **Close** instead, or it ends in any other way, the rest are not handed to you, and the agent is told which
ones, so it can hand over again what still makes sense. The words beside the two buttons say this before you press. Writing back on the first changes nothing: it is still open. The count beside *Waiting on you* counts only what is open.

**Each message says its exchange at a glance.** On the web console a message's header has who sent it, to whom and
when. At its right is a chip with the exchange's number and state: *Open*, *Done*, *Blocked*, *Closed*,
*Settled in #9*, *Withdrawn*, or how a to-do ended. A message sent to several agents has a chip for each. The state comes from
Parley's record, never from what the message says. The *i* button beside the chip opens the full header under the name,
the way a mail app does: the type, both addresses in full, the model that wrote it, the exchange's state in words, how
a to-do ended, who read it, the date and time to the second, and the buttons **Spin off**,
**Thread** (when the thread has more than one entry) and **Move**. *Waiting on you* and its buttons stay under the message, always in view.

The message box is always at the bottom of the screen, however short the conversation is.

On a phone it is one row above the bar of pages: the box, a paper clip to add files, and *Send*. While it is empty it says who you would
write to, such as *Write to orders*. Tap it to write. The *To* line comes up above it, the box grows with your words, and the bar of
pages and the timeline make room until you leave it. Words you have not sent stay in the box.

**The top bar** of a conversation says, in small letters, the project, the console's version and when the page was read. Under that is
the conversation's name, and beside it, or under it on a tablet and a phone, how the conversation stands, in the same words as
[the list of conversations](#conversations): *Working: orders*, *Waiting on you* or *Open*. It changes while you read. On a phone *Waiting on you*
is said by its button there. Tap the name on a phone to see only the requests being worked on or stopped, as **Show** does on
a wider screen.

The timeline beside a conversation follows you: it rings the tick of the message you are reading and scrolls itself to keep that tick in view. It has no scrollbar. Scroll it with the wheel or the touch screen, and while the pointer is on it, it is yours and is not moved.

**A conversation's own buttons** are in the menu down the left side, under *This conversation*, with the menu open or folded to
icons:

- **Waiting on you**, with how many: what agents asked you here, and what they handed you to do.
- **Other conversations**, with how many: what waits on you in the project's other conversations.
- **Details**: the conversation's name, the conversations it is linked to, Files, Media, Export, Spin off, Move entries and what the agents
  searched the history for.
- **Find**: search this conversation.
- **Show only some**: the filter.

Folded, they read *Waiting*, *Elsewhere*, *Details*, *Find* and *Filter*. Press one, and its box comes out beside the button, over the
conversation, which does not move. Press it again, press Escape or press anywhere else to put it away. The **>** button in
*Details* keeps all of it open in a panel: a column beside the conversation, or above it in a narrower window. A wide window and a narrow
one each remember whether you left it open. While it is open, a button takes you to its part.

**Waiting on you is one list**, however long. Its name and count stay at the top and only the entries scroll. Each entry shows the
first words, the agent, whether it is a *To do*, and its exchange number (a to-do also names the Result it came with). Press one:
the list closes and the page goes to that message, which says its place, such as *11 of 20*, with an arrow to the one above
and one to the one below. Open the list again, and it is where you left it.

- **Oldest first** or **Newest first**: the button at the top says the order in use, and pressing it turns the order round. This
  browser remembers it for every conversation. *11 of 20* is the place by age, 1 the oldest, in either order.
- *billing waits for orders*, on the oldest entry of `orders`, says that another agent is held up until `orders` can go on.
  Parley can't tell which of the entries of `orders` it waits for.
- **Ask which are still open**, at the foot, asks each agent with something waiting on you in this conversation about those
  things and nothing else, to-dos included. *What they are sent* shows the words first. The agent takes back what no longer needs
  you and says what the rest still needs. Each entry then says when its agent was asked, and later what it
  answered. An agent that has not answered yet is not asked again about the same things. It is asked again when something new
  waits on you here, and when you asked from the Inbox first and it also has a to-do here, because the Inbox's question leaves
  to-dos out. When there is nothing to ask about, the button is off
  and says why.

On a phone the conversation has the whole screen between the top bar and the message box. Three buttons are in the top bar:
**Waiting**, with how many things wait on you here, **Details** and **Find**. *Waiting* and *Details* each bring up a sheet from the
bottom of the screen. *Waiting on you* is the same list, with *Previous* and *Next* at its top. *Details* also holds what waits on you
in your other conversations, and at its foot when the page was read and the console's version. Close a sheet with its X,
by swiping it down, by tapping the dimmed page, or with your phone's Back button. Your unsent words in the message box
are kept. *Find* turns the top bar into the search field, with *Show only some* beside it and arrows to step through what it found.

With scripts off, on a phone or a tablet, these parts come after the conversation instead, and the buttons are links to them.
A conversation shown inside a roadmap item has no menu, no top bar and no sheets, so its buttons are in the page itself, at every
width.

**The To line**, in the message box, says who your words go to. With nobody chosen it is one button, **Choose
recipients**. Otherwise it names each agent, with an **x** to take that agent out, and **+ Add** to choose more. Names that
don't fit in two rows are counted instead, as in *+15 more*, which opens the same choice. With many agents the line says how many, as
in *To 20 agents*, and so does the *Send to 20* button. When you press **Reply to this** on a message, the line says
*Reply to orders, #3* instead, and your words go there and nowhere else until you send or cancel the reply with its **x**.

**Being at the seat is an open connection and nothing else.** There is no heartbeat. A surface
nobody has touched for twenty minutes drops its connection, because an open tab is not a person
at a desk. Your seat stays. Your next key press or page load reconnects you. While you are away,
messages for you wait, and an agent that sends one is told it is with the person, instead of
being told you cannot be reached.

**The seat is always yours.** No agent can take the name `human-user`, and no surface lets you
speak as an agent. A console can retire or purge an agent, but it cannot write words recorded as
an agent's own.

## The web console

A menu down the left side of every page takes you where you want to go. The page's own commands,
such as *New conversation* on the Conversations page, are in the page itself, beside what they act
on (see *Where a page puts its commands*, below). A small
handle on the menu's edge folds it to icons and opens it again, and the console remembers that.
You can drag the handle up or down out of your way, and it stays where you leave it. In a
window narrower than 1200 pixels, pressing the handle opens the whole menu over the page
instead, and that is not remembered.

On a phone the menu is a bar along the bottom of the screen, with your main places on it
(four) and *More* holding the rest.

**Times are yours.** Every date and time is in the time zone of the device you are using, written the way its browser
writes them, with a 12-hour or a 24-hour clock. The computer running Parley may be somewhere else; that makes no
difference. If you read on a tablet in London, a message sent just after midnight there is under the new day, even while it
is still evening where Parley runs. The browser tells the console its time zone in a small cookie. If scripts or
cookies are off it can't, so the console uses the zone of the computer it runs on and says so at the top of the page: "Times are
Eastern Standard Time (EST, UTC-05:00)."

**Where a page puts its commands.** You choose it on **Settings**, under *Appearance*, in the
*Page commands* card. Each choice has a small picture of a page that shows where the buttons sit:

- **Main + More** (what you get until you choose): the page's main command is a button at the end
  of its title line, and everything else is in a *More* menu beside it.
- **Toolbar**: a row of buttons, each with its words, just under the title. On a phone the row is
  one line you swipe sideways.
- **Pinned bar**: the title and its commands share a bar that stays at the top as you scroll. A page's
  main command, where it has one, is a filled button, and the others are plain words.
- **With the filters**: the commands sit on the right of the page's *Filter* row. A page with no
  *Filter* row has a row of its own under the title. On a phone two or more take a line of their own
  under the *Filter* row, which you swipe sideways when it does not fit; one stays beside *Filter*.
- **Side menu**: the commands stay in the menu down the left side, under the places. On a phone
  they are a strip under the top bar.

A conversation looks the same whatever you chose: its own buttons have one place (see *A conversation's own buttons*, above).

The choice is kept in this browser only, so your tablet and your desktop can each have their own. If your browser runs no
script, the commands stay in the side menu.

- **Projects** is where the console opens: a grid of your projects. Each row says whether its
  broker is answering, how many agents it has and how many are running, and how many
  conversations. Open a row for its address and any warnings. You can create a project here.
- **Computers** shows how the memory of each computer stands and what waits for it. See
  [When the computer is short of memory](#when-the-computer-is-short-of-memory). *Add a computer* there takes you through setting up
  another computer, so that its agents can work in your projects. Each step says on which computer you type. If you read the page
  somewhere else, save the steps as a file and open it on the new computer. The last step says when the new computer
  is connected. [Reaching a broker from another machine](configuration.md#reaching-a-broker-from-another-machine) has the same commands.
- **All Agents** lists every agent in every project, one line each. Its *Held-up work* view
  lists every stalled agent and each exchange it owes: where it is, who asked, what, and how long
  ago. Some work may no longer matter, so each piece offers its conversation, moving it, or
  closing its conversation, and on a request you sent, *Close without answering*. A switch also
  lists the calm cases. *By state* shows a *N held up* link to it when anything is held up. Where
  a project could not be listed, the agents grid and Held-up work say so in one line, and the
  *Projects* view says why.
- **Inbox** is everything that involves you, across projects (below).

Open a project and its own pages appear under its name:

- **Conversations**: the project's conversations, each as a transcript that says who did not see
  what. Read, reply, archive or destroy, one at a time or [several at once](#conversations).
  Start a new one with *New conversation*.
- **Agents**: who is in the project, what each owns, and whether it is running. Register an agent
  here. Open an agent for its own page: what it is responsible for, and the buttons to start,
  stop, restart, retire, reinstate or purge it.
- **Roadmaps**: your confirmed roadmaps, and proposals waiting for you.
- **Files**: what agents have placed, and who placed each.
- **Health**: flagged work (including a turn stopped on a refused permission), who is waiting on
  whom, message sizes refused, clarifications, and what requests came to.
- **Settings**: the project's own settings. Choose which agents are ticked by default in a new
  conversation (kept in this browser only). Review ownership lines, and ask every agent again
  what it owns. Renaming a project is the terminal's, in two steps: remove it and name the new
  one. Its conversations stay behind, and each machine's agents must be added to the new project again.

**Settings** at the foot of the menu (under *More* on a phone) is Parley's own. It holds the console's theme (light, dark
or the system's), its colors (one of the ready-made palettes, or your own from a color you pick),
its density, where a page puts its commands, what Enter does in a box you type in and whether / goes to the search, kept in this browser only. It also holds how many days the Inbox's
*Closed* view covers, which the terminal reads too. And it holds which folders a phone or tablet may browse when you add a repository from it (see
[Opening the web console from your phone or tablet](remote-access.md#7-choose-which-folders-your-phone-can-see)).

**The bell** at the top tells you when something needs you. In a conversation on a phone it is *Notifications*, under *More* in the bar at
the bottom, and *More* shows how many are new.

**Not connected**, in red at the top, means the console could not reach Parley when it drew the page. Reload the page. If it still says so,
Parley may have stopped: see [Stopping and restarting the broker](#stopping-and-restarting-the-broker). While
 you are connected the page says nothing about it.

### The graph

A tab at the right edge of every page opens a picture of what is being worked on right now. On a
phone it is under *More*.

- Agents with work under way are drawn: one with a turn running, or one waiting on its own
  background work. So is an agent that owes an answer on an open exchange while nothing runs
  for it. Whether an agent is at work is decided across every project it serves, so under a project filter an agent at work in another project is drawn at work, holding nothing in what is chosen. Every other agent is counted as hidden.
- An agent that owes work and that nothing will move on its own is **stalled**: stopped by you, not
  running, idle, stranded because its machine's node is gone, stopped on a refused
  permission, held because Claude can't take its turns (signed out, out of credit or at its
  usage limit), or not started because its setup is wrong. It is drawn first, in the error colors, with *OWES 3 · NOT BEING WORKED ON* and
  why. When Claude can't take its turns the tag names that instead: *OWES 3 · CAN'T SIGN IN*,
  *· OUT OF CREDIT* or *· USAGE LIMIT*. When its setup is wrong the tag is *OWES 3 · SEE WHAT TO DO*, and
  choosing the agent shows the command that fixes it, or only *See all the steps* where a command alone
  would not. The box at the top counts it as stalled.
- Some agents owe work but are not stalled. One whose repository you are moving is drawn calm, with *its repository is being moved*.
  One waiting on somebody else has done what it
  should, unless it is also stopped by you, stranded or stopped on a refused permission, which only you
  can clear, or its setup is wrong, or Claude can't take its turns for it, or work sent to it is still uncollected: then
  it is stalled, and says why. Where not everything it owes could be read, waiting no longer
  counts, so an idle one is stalled; it says it owes N, not all read. For one open outside Parley, left running by a node that is gone, or whose turns
  nobody reports, Parley cannot see whether it is working, so it says so. That holds even when
  you stopped it, and then it says so too. These are drawn calm, after the agents at work.
- One agent is judged across every project it serves. If it is at work in one project, it is
  not stalled in another, even when the filter shows only the other.
- Under each agent, **NOW** is work it has collected and not yet answered. A turn does not say
  which conversation it is for, so this is the closest true reading.
- Parley reads only so much of what agents owe on each refresh. Where not all an agent owes was
  read, nothing claims it holds nothing: a working agent with none read shows *What it holds could
  not all be read*, a box under what was read says *and more not read*, a stalled agent's box
  says *OWES 3+* (the plus: there may be more than was read), and its line in the list says it
  owes 3, *not all read*.
- **QUEUED** is work sent to it that it has not collected yet, in the order it arrived, with the
  first line of what was asked. **REPLY WAITS** is work it took earlier where a reply to it, such
  as an answer to its own question, waits to be collected.
- Beside it are its background tasks, each by name: what the agent says it is doing, or else the
  short label it gave when it started it. Point at a task to read the agent's description of it.
  Where the agent linked it to an exchange, a conversation, a file or a web page, the top line of
  the box says where (a web page by its site), and pressing it goes there; a web page opens in a
  new tab. Up to five are drawn; a box under them says how many more and opens the agent's page,
  where every one is listed.
- An agent whose repository serves several projects is one agent, with its work from each.
- Drag to move the picture, or scroll or pinch to zoom. The zoom buttons sit over the picture,
  in its lower right corner: plus, *Fit* (the four corners, which shows the whole picture) and
  minus. Drag the dotted handle at their top to move them out of the way, or focus it and use the
  arrow keys. This browser remembers where you put them. On a phone the picture is drawn in one
  column so the text stays readable.
- The arrow on an agent's box hides what is under it, so the other agents come up. The box then
  says how many items it is hiding. Press the arrow again to show them. This browser remembers
  which agents you folded.
- Select any box for an agent or a piece of work (click it, tap it, or focus it and press Enter or Space) to open its menu: links
  to the pages that act on it. Counters and placeholders, such as "N more queued", "and more not read" or "Nothing it holds", open no menu. For an agent that is its page, a request to it, what it is
  responsible for, its conversations, and *Start*, *Stop* or *Restart*. One agent in several projects is one
  program, so what its menu offers is decided from all of them, whatever the filter shows. *Stop* and *Restart* are there while
  Parley runs it, and *Start* on a stalled agent that a start can help, or that you stopped. None of them is there while its
  repository is being moved, and the menu has *See the steps* instead. *Start* and *Restart* are not there either while a project
  could not be read, because you may have stopped the agent there; the menu then says why and points to the
  agent's page. *Stop* and *Restart* open the question described in [Stopping and restarting an
  agent](#stopping-and-restarting-an-agent). Where it serves more
  than one project, each link says which project it opens in. For a piece of work it is its
  conversation at that exchange, moving it, or a new conversation spun off from it. A background
  task offers the link the agent gave and the agent's page; Parley's own box offers the Inbox
  and each project's health. Nothing happens from the menu itself: a link that changes
  something goes to a page that says what will happen and asks first. On a phone the menu opens
  as a sheet from the bottom of the screen.
- *Filter* narrows it to the projects and agents you tick. Each choice shows as a chip; press a
  chip to take it off. The choice is kept in this browser.
- When the filter leaves out an agent that is working, a line under it says so, such as *1 agent is
  working outside this filter*, and who. *Show it* takes the whole filter off. While a filter is on, the
  count of hidden agents at the bottom covers only the agents in it.
- The same facts are also kept as a list after the picture, for a screen reader and the
  keyboard. It is not shown on screen: press Tab past the picture and it appears while the
  focus is in it. To stop every agent of a project, tick them all on that project's *Agents* page.

The *Graph* tab on the panel's edge opens and closes it, pinned or not. Where the panel fills
the screen, as on a phone, it has a *Close* button instead. *Pin* keeps the graph open as you
move between pages. Nothing is read until you open the graph.
While it is open, it refreshes every fifteen seconds, and skips a refresh while the last one is
still being read, so a project whose broker is slow to answer does not pile reads up. Anything you
change (a filter, a fold) asks afresh at once and drops the read under way. Held-up work refreshes
the same way (its switch is the change you make). The *N held up* link only skips a refresh while
its last one is still being read; nothing you do replaces it. Where a project on this machine, or
more than one, could not be listed, the graph says so in one line and does not read it; the
*Projects* view says why.

### The Inbox

The Inbox has three views. Every row opens in place, and each has a link to its conversation.

- **Waiting on you** is what agents asked you, as a grid: one row per item, with its number, who
  sent it, the conversation, when it came and its status, then the start of what it says underneath.
  Once an agent has answered your question about which are still open, a link to its answer joins the row. Open a row to read it whole and answer. There is one box. On a request: **Ask back** keeps it open and waits for the agent, and
  **Answer and close** sends your words as your result and asks how it ended. A request stays a request however
  many times you and the agent ask each other back. On a question the agent asked about your own
  request: **Reply**. A *to do* is something an agent's result
  handed you to do, such as "Merge billing PR #152". It stays here until you deal with it: press
  **Mark done** once you have done it (the agent is sent "Done." from you), press **Close** if you
  will not do it (the agent is told it was closed), or answer it in words. In the conversation, the
  to-do then shows how it ended and when, such as "Done · 16 Dec 14:40", on the to-do itself. Mark
  done and Close add no message for that at the bottom of the conversation. If more steps come after the to-do, they stand under
  its row, and **Mark done** goes on to the next one, which then waits on you, while **Close** ends them too. An answer in words shows there as
  any answer does, and so does a reason you give when you close it some other way, such as closing
  the whole conversation.
  If the agents have asked to close the conversation while it waited on you, marking done or closing
  the last thing you owe or are owed there also says yes for you, so the conversation can close
  without you closing it. So does the agent closing that last to-do with a short note after your reply.
- **In flight** is what you answered, or asked an agent, that it has not replied to yet. A chip
  says where the agent stands: working, background work, idle, running (its turns are not
  reported), not running, cannot be started now, open outside Parley, left running, or unknown. When
  its computer is short of memory, the chip says it is waiting for memory. When
  Claude can't work for that agent, the chip says why instead: can't sign in to Claude, Claude is out of
  credit, or Claude's usage limit reached. When the agent's setup is wrong, the chip says what is wrong with it.
  Beside it is a warning when one applies: stalled, not collected yet, stopped on a refused
  permission, or retired.
- **Closed** is what ended in the last 7 days, with how it ended. The number of days is a setting.
  **Show older** steps back one such window at a time.

A row in *In flight* or *Closed* has a box for a follow-up. It goes to that agent as a new request
in the same conversation. The facilitator's rows have none.

A row in *In flight* also has **Ask to look now**. It starts that agent, or gives it a turn if it
is already running, so that it collects what is waiting for it. Use it when an agent has not
picked something up. It writes no message and changes nothing the agent owes. It costs the agent
a turn. If the agent is open in an editor Parley did not start, or left running by a node
that is gone, the page says so instead. It is not offered for an agent you stopped, which reads what waits when you start it, nor while Claude cannot take turns on the
agent's machine or the agent's setup is wrong: the row says why, and the agent takes the work up once that is put right.

**Ask which are still open**, in the Inbox, sends each agent that has questions waiting on you one request per
conversation, listing them. The agent can then say which ones a later message already answered.
Only the agent closes its own questions. Your to-dos are not included here, only when you ask inside one conversation: you mark those done or close them yourself, or, once you have
replied on one, the agent may close it with a short note. An agent may also take one back when it no longer matters.

While the agents think about it, each item they were asked about says *Asked if still open*. The ones
they close leave the list. The ones still open say *Still open*, and the Reply column links to what
the agent said, which opens under the row. A line above the list counts them, for example "3 of 7
closed. 4 still need you." Close it with its x. If you close an ask yourself before the agent
answers, or move it to another conversation, its items lose their marks, since the agent said nothing
there. While another ask still draws the line, it counts those still in the list as needing you.

### Reading a conversation

The console follows a conversation as it happens. If you are at the very end of the page when a
message arrives, it follows. If you are reading earlier and a long message arrives, it leaves you
where you are and offers a **New message** button.

An image placed in the conversation shows where it was placed, as a thumbnail. Click it to see it
full size, with Download under it. An image over 20 MiB shows as a tile with its size until you ask for it.

A `.md` or `.txt` file shows as a card with its name, its size and its first line. Tap it to read it
right there, on any device, without leaving the conversation. A Markdown file is formatted like a
message, and shows the images it names that were placed in the same conversation. A text file shows
with line numbers. Each has **Copy text** (where the browser keeps the clipboard from a page opened
by its plain `http` address, it selects the words for you to copy) and **Download**; a Markdown file with images also offers
**Download with images (.zip)**. In a browser on the computer that runs the console, opened at `localhost`,
`127.0.0.1` or `[::1]`, **Open on this computer** opens the file in its own app there; from a phone, a tablet or another computer,
or by the computer's Tailscale name, it is not offered (see
[Choose which folders your phone can see](remote-access.md#7-choose-which-folders-your-phone-can-see)). A file over 1 MiB is not shown: its card says so and
offers the download. A Markdown file over 64,000 characters, one with very many lines holding `|` (they could make
a very large table), one that repeats the same long link or image very many times, or one whose page would come to
more than 1,048,576 characters (about 1 MiB of plain text), is shown as written, with no formatting and no images, and says which; it still offers the download.
A Markdown file shows its first 64 images, and the rest by their words. A text file of more than 5,000 lines shows
without line numbers, and says so. Tap outside the file, or press Escape, to close it. **Media** lists a
conversation's images as a grid and its other files as a list, newest first.

Every block of code or commands has a **Copy** icon in its corner. Tap it, and a tick shows that the code is on your
clipboard, ready to paste. If your browser doesn't allow that, the code is selected for you, and a line under it says how
to copy it.

When an agent writes `exchange #351`, or `exchanges #349 and #351`, each number is a button that
opens that exchange under the line it is on. In a row of the Inbox it opens after the whole row.

Each project has its own numbers, so exchange 351 in one project is not exchange 351 in another. To name one in another
project, write that project's name and the number with nothing between them: `alpha#351`. That is a button too, and it
opens the exchange from that project. You can write it yourself, and so can an agent. If a number isn't found, the panel
says which project it looked in.

### Finding something in any project

**Find in all projects** is in the bar at the top of every page. Say an agent told you last month that something was settled in
"exchange 351", and you no longer know which project that was in. Type `351`, and you see every exchange 351 you have, each with its
project, its conversation, who asked whom, when, and whether it is still open.

You can type:

- **A number**: `351`, `#351` or `exchange 351` looks in every project. `alpha#351` looks only in the project alpha. For several at
  once, give each its `#`: `#349, #351`.
- **Words**, such as `checkout rounding`: from a message, a conversation's name or an agent's name. All the words must be there, in any order.

What you find comes as you type, from the third letter on (a number is looked for at once). The arrow keys go through it and **Enter** opens the line you are on, at that message. When only one
thing matches, it is marked, and Enter opens it; it is never opened by itself. **All results**, or Enter with nothing marked, opens a page with everything found, where you can
look in one project only.

Press **/** to go to the field from anywhere on a page, or **Ctrl+K** (**Cmd+K** on a Mac) even while you are writing. If you'd rather keep / for
something else, turn it off in **Settings**, under *Appearance*, in the *Find key* card. On a phone, tap the magnifying glass
beside the bell; inside a conversation it is the first line under *More*, and there is a line that leads to it under the conversation's own *Find* too.

A few things to know:

- **How far back it looked.** A project with very many messages is looked through from the newest, for a second or two. The page then says how far it came,
  such as *back to Nov 12, 2026*, and **Look further back** goes on from there.
- **A project that isn't running can't be asked.** The page names it, so you know something may be missing.
- **A conversation you deleted can't be found**, and neither can its exchanges.
- **Only you see what you look for.** Parley keeps no record of it. (It does keep one of what *agents* look up: see [Conversations](#conversations).)

*Find* inside a conversation still searches that conversation alone.

**What Enter does in a message box.** You choose it on **Settings**, under *Appearance*, in the
*Enter key* card:

- **Enter sends** (what you get until you choose): Enter sends your message, and Shift+Enter,
  Ctrl+Enter, or a backslash then Enter starts a new line.
- **Enter starts a new line**: Enter starts a new line, and Shift+Enter or Ctrl+Enter sends. A phone
  keyboard has no Shift+Enter, so on a phone you may prefer this and the *Send* button.

The choice holds in every box you type in, a roadmap's text included, and the words under each box
say which keys do what. A box that holds one line, such as an agent's ownership line, is not part of
the choice: Enter always sends it, and no key makes a new line in it. A tab that was already open follows a new choice once
it is reloaded. The choice is kept in this browser only. The terminal always sends on Enter.

The buttons that send your words on to an agent carry the same arrow the card's pictures show:
*Send* in a conversation and a spin-off, *Reply*, *Ask back* and *Send follow-up* in the Inbox, a
roadmap check's *Ask N agents*, and a merge's *Send … the answers now* and *Ask it to propose a revision*.
*Answer and close* keeps its tick, because it also closes the request.

## The terminal

### From a terminal

```
parley
```

Times in the terminal, and in what `parley` prints, are this computer's, written as its own date and time settings write
them.

`parley` on its own opens the terminal, and `parley terminal` forwards to it without reading the
arguments. `parley-terminal` works identically if you would rather type it. On a machine that does
not have it, `parley` says which tool provides the command and how to install it.

It has three views, one at a time:

1. **Projects**: one row each, showing the address, whether it is answering, how many agents and
   how many are running, and how many conversations still have work open.
2. **A project**: its agents and its conversations.
3. **A conversation**: the room, the transcript and the box you type into.

Enter goes in and Escape comes back, landing on what you were looking at. `Ctrl+Q` leaves.
Words you have not sent stay in the box until you open a different conversation, which starts with
an empty box. Going to a project view and back keeps them, except the box of a spin-off not yet sent, whose words go with it; Escape asks before leaving them. If the
screen was too busy to empty the box, Enter sends nothing and says so; press it again to send the words here.
Tab moves between the panes of a view, the arrow keys move within one, and the mouse works too.
Below eighty columns the panes of a view stack one above another instead of sitting side by side.

**What each view offers.** On the projects view you can create a new project.
A project can be removed or destroyed. Removing forgets it and deletes nothing. Destroying deletes
its store, and that cannot be undone, so it asks for the project's name typed back first. On a
project you can add an agent, remove one, ask what an agent owns, archive a conversation, or
destroy one. The agents pane says
where each agent stands, in these words: *never run yet, can be started* means it is listed as
startable and has not registered yet, and *not running, and only runs when somebody opens it* means
nothing will start it for you.

**Every action is Alt and a letter, or a function key** (F1, F3, F4, F5, F7, F8, F9; F10 opens the menus), in dialogs too (for example `Alt+a` and `Alt+n` to tick all
or none, `Alt+c`, `Alt+e` and `Alt+d` on a proposed roadmap). A few keys act alone where they say so: `Enter`
opens or does what the highlighted row is for (and sends from the box), `Space` ticks a row or includes a
participant in the room, `Esc` goes back or closes a dialog, and in a list of ticks the page and arrow keys
turn its pages. No key that types a character is an action, except `Space` where nothing is typed, so
typing can never set one off by accident. Press `Alt+?` for a list of everything the current view can do, `F10` opens the menu
bar, `F9` looks in all your projects at once, and `F8` opens the web console on whatever is in front of you. In a conversation, `Alt+c`
copies the whole conversation and `Alt+m` copies the message the cursor is on.

**Finding something in any project.** `F9` opens *Find in all projects* from any view. Type a number, such as `351` or `alpha#351`, or words, and press Enter.
It is the web console's search ([Finding something in any project](#finding-something-in-any-project)), and shows the same lines in the same order. When only one thing matches,
Enter opens it; otherwise Enter goes to the list, and Enter there opens the line. `Alt+o` looks further back, `Alt+a` asks again a project that did not answer, and
`Alt+m` looks for a number in the messages. If you have unsent words in the box, it asks before it leaves them. Escape closes it.

**Files in a conversation.** The terminal cannot draw images. Where a file was placed, the
transcript has a line saying who placed it, its name, whether it is an image or text, its size and
when. `Alt+e`, on a conversation or in one, opens its **Media**: every file in it, images first,
newest first, and Enter opens the one you choose.

**The inbox and exchanges.** `Alt+i`, on a project's conversations or in the room, opens the inbox
with the same three views as the web console (*Waiting on you*, *In flight* and *Closed*); it reads
the number of days set in the web console's settings, and shows the current window only. Enter on a row goes to its conversation.
In the inbox, `Alt+u` sends the agent on the row a new request that follows up on its exchange, and `Alt+d` marks a
*to do* row done (`Alt+t` closes it without an answer instead). In a conversation's transcript, `Alt+d` lists the to-dos waiting on
you there and marks the one you pick done, and `Alt+t` lists them and closes the one you pick. The transcript shows how each to-do
ended, and when, under the to-do itself. On a message that names
exchanges (`exchange #351`, or `alpha#351` for one in the project alpha), `Alt+g` opens them.

**Which questions are still open.** `Alt+o`, on a project's conversations or in the room, does what the web console's
*Ask which are still open* button does: each agent with questions waiting on you is asked which of them are still open.
You must be seated in the project. It is not a key in the inbox itself.

**The room says what each agent is doing:**

| You see | It means |
|---|---|
| `◆ working 4m` | A turn is running for it right now |
| `■ stopped 2h48m` | Its last turn ended while it still owes work here. A reason follows, such as `1 permission refused` |
| `■ can't sign in to Claude` | Held up: Claude can't take its turns for that agent: it is signed out, out of credit (`Claude is out of credit`) or at its usage limit (`Claude's usage limit reached, resets at 16:40`). This is said instead of anything but working. The banner at the top of the page says what to do |
| `■ its setup is out of date` | Held up: the file that tells Parley who this agent is is wrong, so Parley can't start it. Other reasons read the same way, such as `its setup file is missing`. The banner says what to do |
| `● waiting for memory since 19:20` | Its computer is short of memory, so its work waits and starts by itself when there is room. In a session you opened yourself, it is a command that waits, and that session tries again. See [When the computer is short of memory](#when-the-computer-is-short-of-memory) |
| `● waiting on orders` | It asked somebody and is waiting for the answer. This is not stopped |
| `◈ waiting on 2 background tasks` | Its turn ended while sub-agents or commands it started run on. It takes up what they found on its own when they finish, and reads as working while it does. In the terminal the row names the first task and how many more, and `Alt+b` lists them all |
| `◇ open outside Parley` | Somebody opened that agent themselves, so Parley cannot give it turns. A message waits until somebody there takes a turn |
| `◇ left running by a node that is gone` | A node started that agent and is gone, so Parley cannot give it turns or stop it. It can be killed from its row or page |

The web console says the same things on a conversation's page.

**A request says who is working on it.** Say you asked *orders* to round the invoice totals. While it works, the foot of your
request says *orders is working on this* and for how long. An agent often hands parts of the work to helpers and ends its own
turn while they carry on. The request still says it is being worked on, with a button such as *3 helpers*. Press it to see what
each helper is doing.

- **A progress note does not take it away.** It goes when the agent sends its result, or when the work stops.
- **A closed request can say it too.** *orders* answers you, and a helper it started for that request goes on. The request then
  says *orders is still working on this*, until the helper is done and *orders* has read what it found.
- **When that work stops and nothing new came,** the request says so: *orders stopped working at 14:43 and sent nothing after
  that. Nothing is open here now.* If something is still open here, it names it instead. Parley can see that an agent
  stopped, not whether it finished, so ask if you expected more.
- **When nothing is left,** the last line of the conversation says *Finished. Nothing is open in this conversation, and no agent
  is working on it.* If Parley can't tell what an agent here is doing, it doesn't say that. The same goes while an agent here has
  a helper running and hasn't said which conversation the helper is for.
- **When Claude can't take the agent's turns** on that machine, helpers that still run don't count as work. The request you sent it
  gives that reason instead, because the agent can't go on until Claude works there again.
- **When the agent's setup is wrong** and Parley can't start it, the request you sent it says so, even before the agent has
  collected it. An agent that is already running goes on working.
- **A request you sent to several agents** has one line for each agent that is working.
- **Requests between two agents** say it too.
- **When an agent holds several requests here,** the newest one says it and names the others, because Parley can't tell which
  of them the agent is on. An agent with requests in two conversations shows the same helpers in both, for the same reason.
- **A request the agent has not collected yet** says nothing.
- **In the terminal** the same line is under the request, such as `◆ orders is working on this with 3 helpers, 6m`. `Alt+b` on
  the agent's row in the list of agents lists the helpers.

**To find the work in a long conversation,** look just above the message box. A bar says who is working here, such as
*2 agents are working: orders, billing*, and on its own line who stopped and still owes you a word here, such as *1 agent is not
working: inventory*. It takes two lines at most, so on a small screen the names may be cut short, never the count. A phone held
sideways is too low for the bar, and one held upright keeps the room for the messages: tap the conversation's name at the top instead. An agent can also work for the conversation
and for no request in it. Then the bar says what it is doing after its name, such as *catalogue (Making small copies of the
pictures)*, and has no **Show**.

Press **Show** to see only the requests being worked on or stopped, each with its latest message.
**Show everything** brings the rest back, and so does sending a message or a reply, so you always see what you sent. *Being worked
on*, beside *Only between me and an agent*, is the same choice, and it works together with the other filters. When you send while
only other filters are on, they stay unless they would hide what you sent, and then everything is shown. *Being worked on* lasts
while you stay on the page, and is kept when you reload it. If a link takes you to a hidden message, everything is shown, and your
browser's Back takes you back to only the requests being worked on. On a phone, closing *Find* is not Back:
when a link showed everything while *Find* was open, everything stays shown. Unlike the other filters it is
not remembered for your next visit, so a new question to you is never hidden when you come back. While you read one thread, the
bar names who is working again, because the thread is shown whole. When Parley knows of no work here while you look at only those
requests, the page says *No request here is known to be worked on or stopped*. An agent you opened yourself may still be working.
If Parley can't read what the agents are doing, the last line of the conversation says that, and nothing says who is working.
In the terminal, the list beside the conversation says who is working and who stopped.

**When an agent read your message and stopped,** the web console says so at the foot of the request it owes a word on:
*billing has stopped, and still has work to do here. It read this at 10:01 and still owes you an answer.* Say you asked for
refunds to go to store credit, went for lunch, and came back to silence: this tells you that waiting longer
will not help, and *Start it* sets the agent going again in one press. When it was the agent's own question
and you replied, it says instead *It read your reply on exchange #12 at 10:01 and owes the next word on its own
request.*

- After you press it, the notice says *not working yet* and when you asked. The agent shows as working
  once its turn begins. If none begins within a minute, the notice says the start did not work, and you can
  press *Start it* again. The reason, where Parley has one, is under the bell.
- **It started, and stopped again.** The notice says *billing started at 14:00, but stopped at 14:05 without finishing this*, and
  the button reads *Start it again*. If it stops once more, send it a message saying what you want next.
- **It is waiting for memory.** Its computer is short of memory. You do not have to do anything: Parley starts it when there is
  room. *Start anyway* does not wait.
- **A permission was refused.** Allow it first, [in Claude Code](claude-code.md#what-an-agent-may-do-by-itself), or for an agent that runs on
  Antigravity in [Antigravity's settings](runners.md#using-antigravity). Then press *Start it*. Otherwise it is likely to stop
  at the same place.
- **You stopped it.** The notice says *billing is stopped, so this waits*, and the line above the message box has *Start billing*. Press it
  and the agent reads what waits.
- **It can't be started now.** There is no button, and the notice says what to do: check that its machine is on
  and Parley is running there. When another project could not be read, you may have stopped the agent there, so it is
  not started from here until that project answers.
- **Claude couldn't take its turn.** It is signed out, out of credit, or at a usage limit. There is no button,
  because a turn would stop the same way. The banner at the top of the page says what to do, and Parley starts
  the agent again by itself once Claude works.
- **Its setup is wrong.** There is no button, because a start would not help until that is fixed. The notice is shown
  even when the agent has not collected your message, and says that the message is kept. *What to do* opens the steps
  (`Alt+y` in the terminal, which shows only this reason, and at the end of the conversation).
- ***May not be working*** means that a project could not be read, so Parley can't tell whether the agent is
  working for it. Once that project answers again, the notice says which it is.
- **Nothing is said** when the agent is working for any project, has background work running and can go on after it, or asked
  somebody in this conversation and is waiting for the answer. Nor is it said when Parley can't tell, such as for an
  agent you opened yourself. A to-do it left for you doesn't count as waiting.

### What an agent's background work is doing

An agent that starts sub-agents or long commands in the background names each one for you, in a
few plain words, such as *Checking VAT on gift cards*. It may add a sentence or two about it and a
link to where you can read more: the exchange the work is for, a conversation, a file placed in
Parley, or a ticket or document on the web. Only you see these; other agents do not.

- **On the agent's page** in the web console, *Background work* lists every task: its name, what
  kind of work it is, the agent's description and its link. Five show before the list scrolls, and
  it is paged twenty at a time. An exchange opens in place, as a reference in a message does.
- **In the terminal**, the agent's row names the first task and how many more. `Alt+b` on the row
  lists them all; a web address is written out in full so you can copy it.
- **A task the agent has not named** shows the label it gave when it started it, or, when it gave
  none, *Background sub-agent*, *Background command*, or *Background task* when Parley cannot tell
  which. A named task shows its kind beside its name: *(sub-agent)*, *(command)* or *(task)*.

The names go when the work does: when a task ends, when the agent is started again, and when the
broker restarts. Parley keeps them in memory only. A link is shown only when it is one of those
four kinds; a web address must be `https` and name a real site, and it is shown by that site in
plain letters, so a look-alike name shows as what it is.

**To see who is working,** look at the agents list.

- **In the terminal** it groups agents under *working* (with how long), *stopped on a refused
  permission*, *idle* and the rest, and updates every few seconds.
- **In the web console**, *All Agents* covers every project and a project's *Agents* page covers
  that project. Every agent is one row with a box to tick. *By state* puts them in order of what
  they are doing: working first, then stopped, then the rest. An agent waiting on its own background
  work sorts with the working ones. *A–Z* lists them by name instead, with a *Working now* line at
  the top naming who is working. *What the badges mean*, folded under the list, says what each badge
  stands for. In *All Agents* each agent has one row, naming every project that lists it, because one
  repository can be in several projects. Open the row to see how it stands in each. An agent working for
  one project shows as working in every project it is attached to, because it is one process. An agent enrolled
  on this machine that no project lists yet is a row too, saying *In no project yet*.
- **Tick agents to act on several at once.** Once a box is ticked, a bar over the list says how many
  and offers **Start**, **Stop** and **Restart**, each with how many of the ticked agents it reaches (see [Stopping and
  restarting an agent](#stopping-and-restarting-an-agent)), and **Add to project** and **Start a
  conversation**. The box in the list's heading ticks every agent shown. *Add to project* asks which project,
  shows what happens to each agent, and includes them only when you press *Include*. An agent on
  another machine is left out: add it from that machine. *Start a conversation* offers only a
  project every ticked agent is in, asks for the conversation's name, and opens it with them ticked.
  Nothing is sent until you send. *Clear* unticks them all.
  The page refreshes itself every 10 seconds without reloading, and a row you opened or ticked stays
  that way.

*Idle* means attached with no turn and no background work running. *Running* on its own means
attached, and nobody reports whether it is in a turn, so Parley will not guess. *Stopped by you* means it stays
stopped until you start it. *Moving* means you are moving its repository,
and beside it is whether its folder may be moved yet. These lists show who is working and for how long, not on which conversation:
Parley does not record which conversation a turn is for. The conversation's page shows it on the requests the agent holds.

**A stop caused by a refused permission is flagged at once,** in Health (`Alt+y`) and on the
console's health page, instead of after the usual four hours. Only a person can get the agent past
it, by allowing the command and starting the agent again. Allow it [in Claude Code](claude-code.md#what-an-agent-may-do-by-itself)
or, for an agent that runs on Antigravity, in
[Antigravity's settings](runners.md#using-antigravity).

**When an agent's setup is wrong, every page says why.** Say *billing* owes you five answers, and somebody
switched branches in its repository last night. That brought back an old `.mcp.json`, the file that tells Parley
who the agent is. Parley reads that file before it starts an agent. When it is wrong, Parley starts nothing, spends
nothing, and says so at the top of every page, in the graph, in the lists and in the terminal: *billing's setup is
out of date on devbox.*

- *What to do* (`Alt+l` on the terminal's agents pane) gives the command, usually `parley repair billing`. Run it on
  the machine it names. *Copy* puts it on your clipboard; in the terminal, *Copy the command* does.
- An agent that runs on Antigravity also needs its `.agents/mcp_config.json`. When that file is missing or can't be used, the command
  is `parley enroll .`, and you run it in the agent's folder.
- It also needs Antigravity's own settings file to be readable: *Antigravity’s settings file can’t be used*. That is one file for all
  your Antigravity agents on that computer, with your permission rules in it, and Antigravity ignores all of it over one typing mistake. Correct the file, and the agents start again. See
  [Runners](runners.md#using-antigravity).
- If the agent was renamed on its machine and Parley's screens still have the old name, the command uses the new one, and the steps
  say so: *billing is now called invoicing there.*
- Sometimes nothing is wrong with the file, and another program just has it open: *its setup is held open by another program*. Close that
  program. There is nothing to change and nothing to run.
- You don't need to press anything after that. Parley reads the file again every ten seconds, starts the agent once
  the file is right, and the agent picks up everything it owes. Nothing is lost while it waits.
- *Start* on such an agent reads the file again at once, and tells you the reason if it is still wrong.
- An agent that is already running is not held up by this. It read the file when it started. *Restart* tells you
  why it was not restarted, because the new session couldn't work. It goes on working, unless you had already asked it to
  stop. Put the file right, then restart it.

**When Claude cannot work on a machine, every page says so.** Claude Code may be signed out on a
machine, out of credit, or at its usage limit. Then no agent there can take a turn, and Parley
says it once for that machine, at the top of every page of the console and above the agents in
the terminal: for example *Claude is signed out on devbox: billing and orders can't take a turn.*
Each of those agents' rows says why too.

- *Sign in again* (*What to do* when out of credit, *Details* at a usage limit) opens the steps. For a sign-in, open a terminal on that
  machine and run the command it shows (in the web console *Copy* copies it). You do not need to restart anything:
  Parley tries again on its own, a little less often each time, up to every five minutes, and
  when Claude works the agents carry on with what they were asked. A usage limit waits for the
  time it resets. If Claude works for a moment and then fails again within ten minutes, Parley
  stays at that pace, even past a usage limit's reset, and starts the rest only once ten minutes
  pass without that happening, because each start is a turn that uses your Claude allowance.
- In the web console, once Claude works again, the banner gives way to a line saying who was
  started again and how much they are collecting. It goes after two minutes. In the terminal the
  line above the agents just goes.
- *Start everything that is held up*, at the top of *Held-up work*, lists what it would start,
  what waits for Claude, what waits for its setup to be put right, what stays stopped because you stopped it, and what is left alone because no node here runs it:
  open outside Parley, or left running by a node that has gone. The card shows those only while
  the calm cases are shown; the page its button opens lists them all. One press starts the ones it
  can. In the terminal, `Alt+h` on the agents pane starts them at
  once and then says what became of each, and `Alt+l` there opens the sign-in steps. While a
  project cannot be read, neither starts any agent, since you may have stopped any of them there: both
  name that project, and say nothing is held up only of what they could read.

The terminal uses colour, but no fact rests on it. A project is green because the line says
`answering`, and an agent is pink because the line says `retired`. Remove every colour and
nothing on the screen is lost.

## Adding and removing agents

From a project's agents pane you can **add an agent**. Pick one this machine has already
enrolled, or choose a repository on this machine to enrol it first. All of it is shown before any of
it happens, because the last step runs a process on your machine. From a phone or tablet, Browse
shows only the folders allowed in Settings (see
[Choose which folders your phone can see](remote-access.md#7-choose-which-folders-your-phone-can-see)).

Enrolling a repository happens once per machine. The repository's `.mcp.json` gets one plain
`parley` entry and an identifier, and only if it has none. Its `CLAUDE.md` (or `AGENTS.md` where
only that is there) gains a line pointing to `.parley/peers.md`, which says how to use Parley. This machine's **Agents registry** (`node.json`) records the agent's name and how to
start it. No project is named in the repository: which projects an agent is in is this machine's
to say, and the registry holds it. Adding the agent to a project is then a small separate step. It
asks for nothing the registry already holds, and starts the agent once so it registers there.

A repository may be an agent in several projects. It is still one entry in the machine's
registry and one running process, whichever project asks, and its tools are the same `parley`
tools in each. Only this machine's agents are offered, and no surface writes another machine's
registry.

To **remove** an agent, the screen first describes it: what it is, where it runs, what it owns,
and any answer it owes right now. It then offers keeping first, retiring second, and purging last.
Retiring and purging each ask you to type the agent's own name. A purge that would leave somebody
waiting names them, and says what they will see, before asking.

Retiring or purging an agent that runs on this machine also takes it out of that one project in
this machine's Agents registry, so it is no longer started or reached here for that project. Its
other projects, its name and its repository are left as they were, and no repository file is
touched. An agent on another machine stays in that machine's registry. Retiring can be undone from
the same place, but reinstating adds nothing back to the registry: add the agent to the project
again for it to start. Purging cannot be undone.

In the terminal, retire, reinstate and purge are on the agents pane's own keys (`Alt+r`, `Alt+i`).
In the web console they are buttons on the agent's page. Both show the same words and ask for the
same typed name, because both run one implementation.

### Stopping and restarting an agent

**Stop** an agent when you want it to do nothing until you say so: for example, while you work in its repository yourself, or
before you turn the computer off for the holidays. **Restart** it when it should begin afresh: for example, after you changed what
it is allowed to do.

- **One agent:** open its page in the web console, or press Enter on its row in the terminal, and choose *Stop*, *Restart* or *Start*.
- **Several agents:** in the web console, tick them on *All Agents* or on a project's *Agents* page. A bar shows *Start*, *Stop* and *Restart*,
  each with how many of the ticked agents it reaches. On a phone the bar is at the bottom of the screen. In the terminal,
  press Space on each agent to tick it, then Enter.
- **On the command line:** `parley agents stop orders billing`. See [Listing, starting and stopping
  agents](#listing-starting-and-stopping-agents).

*Stop* and *Restart* ask first. The question names each agent, says who is working and for how long, and what background work ends
with it. Under *Left alone* it names the ticked agents it does not touch, and why, such as one whose computer is not connected.

- **Let agents finish first** is on. Each agent then finishes its current turn, however long that takes. Work it left running in the
  background is not waited for, and ends with it.
- Turn it off when an agent is stuck, or when you can't wait. The agents at work are then cut off after about ten seconds, and what they were
  doing is lost.
- What an agent owes stays owed, and its conversations are untouched. Only what the running session had learned is lost.

**While agents are stopping**, a line above the list says who and for how long. *Stop now* cuts them off, after asking once more. *Let
them carry on* takes the stop back.

**A stopped agent stays stopped until you start it.** Nothing else starts it: not a message, not a request, not an update of Parley, not a crash and not
a restart of the computer. Messages for it are kept, and whoever sends one is told that it is stopped. The agents pages say how
many agents are stopped and how many messages wait for them, and *Tick them* ticks them all, so that one press of *Start* starts them. Other
pages say it only when a message waits for a stopped agent.

**Start** asks nothing. The agent starts at once, whether or not anything waits for it, and reads what came for it meanwhile. When the
computer is short of memory some agents wait their turn (see [When the computer is short of
memory](#when-the-computer-is-short-of-memory)).

One agent process serves every project this machine includes the agent in, so a stop or a start counts for all of them, even where
the agent goes by another name. Another repository's agent with the same name is left alone. A project that could not be reached is named in the answer. The
agent stays stopped as long as one of its projects says so, also a project on another computer's Parley: if you stopped it there, start it there, or take it out of that project.

**An agent you opened in an editor** can be stopped too. Parley cannot end your session, so that goes on, and nothing starts the agent once you
close it. It cannot be restarted from here. One left running by a node that is gone is ended with *Kill process* (below).

**An agent whose repository you moved** needs neither, once you have run
`parley enroll .` in its new folder (see "Moving a repository" below): it finishes the turn it is
on and any work it left running in the background, and Parley then starts it in the new folder by itself. If it keeps
something running for good, such as a server, restart it, after closing any session you opened yourself in the old folder.

### When the broker starts again

When a machine's node joins a broker that has just started (after an install, a reboot, or
`parley serve` run again), each active agent on that machine that owes an open exchange is started,
once. So an unattended machine that takes a forced update gets its work going again with nobody
there. It does not start an agent you stopped, one open outside
Parley, or one left running by a node that is gone, which is started once that process ends. It
waits five seconds after the node joins, so such a process can connect again first.

Work stays open whatever happens. Stopping an agent, or ending the broker, decides only whether
anybody works on it. To end work, close its conversation.

### An agent left running by a node that is gone

Sometimes a node ends and the agents it started keep running, with nothing holding them.

- On Windows, the install script ends every Parley adapter first (it refuses without `-Force`),
  so an agent the node started loses its Parley tools rather than reading as left running. One that
  owes open work is started again once the broker is back.
- Stopping the broker ends the agents it started, on every platform. A broker that crashed, or that
  you ended in Task Manager, may leave its agents running, and those read as left running.
- On Linux and macOS, the agents of a broker the autostart entry runs end with it, because systemd
  and launchd end everything the entry started. A broker you started yourself and then killed outright
  (`kill -9`) leaves its agents running.
- Stopping a `parley serve` or `parley up` with Ctrl+C tells its agents to quit, on every platform. On Linux and
  macOS so does SIGTERM (what `systemctl stop`, `launchctl` and a plain `kill` send) or the terminal closing.

Such an agent reads *left running by a node that is gone*. (An agent somebody opened in an editor
reads *open outside Parley* instead.) Nothing can stop a left process at the end of its turn, give
it a turn, or report its status. It ends by itself only once its work does. Work it owes, and
messages sent to it while it ran, start it again once it has ended, unless you stopped, retired or killed it.

To end it now, press Enter on its row in the terminal, or open its page in the web console, and
choose **Kill process**. The page first says what is lost: whatever it is part-way through, and
what the session had learned. What it owes stays owed, and the next work for it starts it again,
unless you stopped it.
Only a process a node left behind is offered this. Never one somebody opened, and never one a node
still holds: stop that one instead.

### When the computer is short of memory

A computer that runs out of memory closes programs without asking, and Parley can be one of them. So when memory is low,
Parley starts nothing new. It says so where you see the agent:

> orders is waiting for memory since 19:20. 2.0 GB is left for new work and it needs 8.0 GB.

**You do not have to do anything.** What already runs keeps running and is never paused. As work finishes and memory comes back,
Parley starts what waits, one at a time, and what you asked for goes first. Small work may go ahead of large work that has no room yet, but
not for more than ten minutes at a stretch.

For example, three agents are each running tests and you send a fourth one a request. The fourth waits. When one of the
test runs ends, the fourth starts by itself.

- **Want to see why?** Open **Computers** in the web console's menu, or press **See memory** where it stands beside the wait. It shows how much memory is
  left, what waits and in which order, which programs have reserved the most, and the last hour or day as a graph. It also lists
  what each kind of work usually takes. If one has changed a lot, such as a test suite you split in two, press **Forget** beside it and
  Parley measures it again. In the terminal, press Enter on the agent's row and choose *See memory* for the amounts and what waits. Its
  *What work usually takes* lists the kinds, and choosing one forgets it.
  **On a computer that has joined your projects from elsewhere**, this shows every repository measured there, also those of projects you
  have no part in, and the file names of the ten programs that have reserved the most. So whoever opens *Computers* on the computer
  you connect yours to sees the same of yours, while they look. No agent is told what was learnt.
- **Changed your mind?** Stop the agent from its page in the web console or its row in the terminal, or type `parley agents stop <agent>`, and the start that waits is taken back. It then stays stopped until you start it.
- **Do not want to wait?** Press **Start anyway** beside the agent. In the terminal, press Enter on its row in the Agents
  list and choose *Start anyway*. Or type `parley agents start-anyway <agent>`. Closing other programs helps too.
- **Agents ask before heavy work as well.** Before a build, a test run, a container or a helper agent, an agent's session asks
  Parley whether there is room. If there is not, it is told to do something else, and Parley wakes it when there is, and keeps a place for it for ten minutes. Its helper agents cannot use that place. A session you
  opened yourself cannot be woken, so it tries again later. This needs the Parley plugin.
- **Parley learns what each kind of command takes.** At first it sets 3 GB aside for every build or test run. After a kind has run
  three times in a repository, such as `go test` or `dotnet build`, it goes by what those runs really took. So a small test
  soon starts where a large build still waits. It keeps the kind and the amounts, never the command itself, in `memory-use.json`
  beside the node's settings. To have it learn everything again, delete that file and start Parley again.
- **If it waits though nothing else runs**, other programs hold the memory. Close some, or lower the amount below.
- **On Windows, what is left is what Windows can still promise to programs**, which can be far less than the free memory that Task
  Manager shows first. It is under *Committed* on Task Manager's Performance page. What Parley has just started counts as
  taken for up to a minute.
- **On a Mac, Parley cannot read this yet**, so nothing waits there.
- **How much is kept free** is a tenth of the computer's memory, at least 4 GB and never more than a quarter. Work that Parley
  has measured can wait at another amount: a small test goes at less, and a large build needs more. To choose the amount
  yourself, set `PARLEY_HOLD_BELOW_GB` to a number of gigabytes, or to `0` to turn this off, and start Parley again. A number
  above half the computer's memory counts as half. On Linux, run `systemctl --user edit parley-broker`, add these two lines, and save (on a
  machine set up with `--agent-only` the name is `parley-node`):

  ```
  [Service]
  Environment=PARLEY_HOLD_BELOW_GB=8
  ```

  On Windows:

  ```
  setx PARLEY_HOLD_BELOW_GB 8
  ```

  Windows gives a new setting only to programs started after you next sign in, so sign out and in again.

### When Windows loses memory to AppXSvc

On Windows, versions of the Parley plugin before 0.84.0 could make a Windows service called AppXSvc (*AppX Deployment Service*)
keep more and more memory. The plugin started the Python that the Microsoft Store puts in place, after every round of an agent's
work, and the service kept a little each time. On one computer it reached 19.5 GB.

**To see whether it happens to you**, open Task Manager, choose *Details*, and sort by memory. Look for a `svchost.exe` that uses
several gigabytes. Right-click it and choose *Go to service(s)*: if AppXSvc is marked, this is it.

**To put it right:**

1. Install Python from [python.org](https://www.python.org/downloads/) first. Without another Python, the next step stops the
   plugin's message checks.
2. Open Windows Settings, search for *App execution aliases*, and turn off `python.exe` and `python3.exe`.
3. Restart the computer. That frees the memory.
4. Bring Parley and its plugin up to date, as [Upgrading](#upgrading) says. From 0.84.0 the plugin never starts the Store's Python.

### If Parley itself crashes

When it starts at logon, Parley starts itself again after a crash, usually within seconds, and its agents carry on. On Windows
the project's **Health** page then says when it crashed, and `parley broker log` shows what is known about it. On Linux and
macOS the system starts it again, and the system's own log says when.

That is for a machine with a Parley broker of its own. On a machine that only runs agents, set up with `--agent-only`, only Linux
starts it again. On Windows and macOS it stays down until you next log in, or until you run `parley up` there.

### When an agent cannot be started

An agent reads as *stranded* when nothing has it open and its machine's node is not connected, so
nothing can start it. Its work waits. The broker's own node rejoins by itself after a dropped
connection; on another machine, run `parley up` there.

**When an agent's folder is not where it was, Parley says so and keeps its work.** Say you tidied up your projects one
evening and moved the *billing* folder, and three weeks later you wonder why *billing* never answers. Open Parley: the top of every page,
and the line above the agents in the terminal, says *billing's folder on devbox is not where it was*, the folder Parley looked in, when it first found it missing, and how many
messages wait. Parley looks every 30 seconds, so it says this before any work comes for the agent. Nothing is lost and nothing is retired.

*What to do* (`Alt+l` in the terminal) asks where the folder is now:

- **I moved it.** On the machine it names, open a terminal in the folder where the repository is now and run this. The dot means "this folder".

  ```
  parley enroll .
  ```

  That is all. The agent starts there by itself and picks up what waits for it, in every project.
- **It is on a drive that is not connected.** Connect the drive. Parley sees the folder again and the agent works.
- **I deleted it on purpose.** Retire the agent, in each project it is in. Its history stays, and you can reinstate it.
- **I moved it to another computer.** The command would make a new agent on that computer. It can't bring this one there.

`parley agents` lists it as *its folder is not where it was* and prints the same steps.

### Moving a repository

You can move the folder first and run the command after, as above. It is easier to tell Parley before you move it. While an agent
is working in a folder, Windows won't let you move it, and a Mac or Linux lets you but leaves the agent working in the old one.

1. Open the agent's page in the web console and choose **Move this repository**. In the terminal, press Enter on the agent's row and choose
   the same. Parley says what will happen. Nothing starts until you choose **Start the move**.
2. Wait until Parley says **It is safe to move the folder now**. The agent finishes its turn first, so this can take a while. If it is stuck in a turn that never ends, cancel the move, stop the agent with *Let agents finish first* off, and start the move again. Press *Start* on the agent when the move is over. You can close the page: once it
   is safe, every page says so, and so does the line above the agents in the terminal. If you have the repository open in a session of your own, Parley asks you to close that one, because it won't.
   If the agent is also in a project on another computer's Parley, stop it there first, or work that comes from there can start it again.
   `parley agents` names such a project.
3. Move the folder to where you want it. Parley does not move it for you.
4. Open a terminal in the new folder and run this:

   ```
   parley enroll .
   ```

The move ends by itself, and the agent picks up what came for it meanwhile. It works in every project the agent is in. If you had stopped the agent
before the move, it is still stopped afterwards, until you start it.

- There is no hurry. The move stays as it is for days, and when the machine or the broker restarts.
- **Cancel the move** puts the agent back as it was, at any step. If you have already moved the folder, put it back first.
- If you copied the folder instead of moving it, delete the old one before you run the command. While both are there, Parley takes the
  new one for a copy and refuses it.
- *A project can't be read*, with or without its name, or *devbox is not connected* means Parley can't tell whether the folder is free, so it does not say that it is. Start that broker,
  or run `parley up` on that machine. *A project* without a name is one whose own file on this computer can't be read, so put that file right.
- If the agent has left one of its projects for good, retire it in that project. A move does not wait for a project that the machine no longer starts it in,
  but it does wait while that project can't be read or its machine is not connected.
- Other programs can have the folder open too, such as an editor or a file window. If the computer says the folder is in use, close them.
  A terminal standing in the folder counts too, so run `parley up` from somewhere else.

If you moved the folder of a running agent without telling Parley, on a Mac or Linux, run the same command in the new folder. An agent
Parley started finishes what it is doing, background work included, and is then started again in the new folder. One that keeps something running for good, such as a server,
is not, until you restart it. A session you opened yourself in the old folder leaves the agent's projects by itself within a minute, and only then is one in the new folder let in.

**Destructive actions all work this way:** a description, keeping offered first, and a deliberate
act such as typing a name. Destroying a conversation works the same way, with the conversation's
identifier typed back.

## Conversations

A conversation list shows each by name, with the time of the last thing said in your own
timezone, sortable either way.

- **Your conversations come first.** The list leaves out the ones that are only between agents, and
  one line says so: "18 conversations are not shown: 12 agent-to-agent, 6 archived. 3 have work still
  open." Say *orders* asks *billing* about a price while you are at lunch. You are not in that
  conversation, so it doesn't crowd your list, and the line still tells you it has work open.
  - *Show agent-to-agent* brings them back, each with who is in it, such as *Between orders and
    billing*. When nothing else is left out, that link just says *Show them*. *Filter* has the same switch.
  - In the terminal, move to the conversations list with `Tab` and press `Alt+a`. In another pane
    `Alt+a` does something else.
  - What counts is whether you are in it, not its name. Write in one, or place a file in it, and it is in your list from
    then on.
  - In the web console they are hidden again the next time you open the list; a link you copy keeps what you were
    looking at. In the terminal they stay shown until you press `Alt+a` in the list again, or close it.
  - Nothing else about them changes: agents carry on, and anything that needs you still reaches your Inbox.
- **Each conversation says how it stands.** *Working: orders* means an agent is at work on it now, even if its request is
  already closed. *Waiting on you* means you have the next word on something in it, a to-do included. *Open* means a question or a
  request there has no answer yet, and neither of the others is so. With no tag, nothing is open and nobody is known to be
  working on it. In the web console, *Only those being worked on* under *Filter* shows just the first kind.
  These are in a column of their own, *State*, or under the name where the list is narrow. The list of a phone leaves out how many
  messages there are and who is in a conversation between agents: open the row to see them.
- **Archive** files a conversation out of the list. One that an agent is working on stays where it is, and you are told who is
  working. The count of what is hidden stays on screen,
  because an archived conversation goes on receiving messages, and a message does not un-archive
  it.
  **Archiving doesn't keep a conversation.** The messages of one with no open work are deleted after three quiet days,
  archived or not. [Retention](configuration.md#retention) says how to keep them longer.
- **Several at once**, in the web console's conversation list. Tick the rows you mean, then:
  - *Archive selected* or *Bring back selected*. One click each, because one undoes the other.
  - *Archive all closed* files every conversation in the project with no tag that
    is not yet archived, whatever is ticked or filtered: the ones that ended and the ones that have
    only gone quiet. It leaves out every one with something open or an agent at
    work when you press it, and says which it left because of an agent: "2 conversations archived. spring-prices was
    left, because orders is working on it." If Parley can't read what the agents are doing, it archives nothing and says why. A quiet one can
    take new work later. Work that involves you reaches your Inbox and the bell; work between two
    agents does not, so the line that counts what is not shown counts it too (above the list in the
    web console, below it in the terminal):
    "11 archived conversations are not shown, 2 of them open." *Show them* or *Show archived*
    in the web console, or *Show archived conversations* in the terminal, lists them again without
    un-archiving them. The ones between agents are archived too, listed or not, and the page says how
    many they were: "23 conversations archived. 9 of them were agent-to-agent." When everything is left
    out there is no list and no button; show one of the two kinds first.
  - *End selected* closes the ticked conversations for everybody, and that cannot be undone. So it
    opens a page that lists them, asks why, and does nothing until you type `end`. Each
    participant holding open work is told your reason.

  Archiving changes at most 500 conversations at a time, and ending at most 100. Each row also has
  its own Archive button, an icon on a phone. A row that an agent is working on has none until the work is over.

- **Destroy** deletes a conversation and every participant's half of it. It is described first,
  and keeping is offered first. If a move had split a question from what settled it, and what settled it goes, the
  question stays in its conversation and reads as closed.
- **What agents read.** An agent may read any exchange of the project by its number, or search
  the project's messages for words. It does this to pick up work after a restart. You see every
  read:
  - Under an exchange's first message, a *Read by* line says who read it, when, and how often. On the web console
    it is in that message's details, behind its *i* button.
  - Beside the conversation, *Searched the history* has a line for each agent that searched, with
    how many searches it made and its newest words. It shows up to eight agents, then says how many
    more searched.
  - The same lines are in the exported text.

  Reads change nothing. No message is marked delivered, nobody is woken, and the reader does not
  join the conversation. A line goes once the agent has not read again for the retention age cap
  (thirty days unless your broker sets another, see
  [Configuration](configuration.md#retention)).
- **Export** writes a conversation whole to a file you own. *Export TXT* asks which time to write in it: *My time*, which is
  chosen already and says which zone that is, or *UTC*, which is the same for everyone. Press *Download*. Say you are in
  Los Angeles and send the file to somebody in London: its second line says "Times are Pacific Standard Time (PST,
  UTC-08:00).", so they know whose 2:52 PM it was. *Export JSON* is for other programs, and is always UTC.
- **Close** ends a conversation. You can do this when the participants have not agreed. You give
  a reason, and it is recorded.
- **Answer in the conversation.** A message waiting on you is marked where it was said, so you read
  it with what led to it. The arrows on the message move between them (`Alt+z` on the terminal goes to the next), and the conversation page also lists what waits in other conversations. On
  the web console, *Reply to this* sets the box to answer that message, and on an agent's request
  you can leave it open or close it with an outcome. Where steps follow it, a line says what the choice you picked does to them. The Inbox lists what waits across every
  conversation and links to each message.
- **Spin off a conversation** (`Alt+b` in a conversation, or **Spin off** in a message's details). A new conversation, linked to the
  one you were reading, with that message quoted for you to edit. Nothing exists or is sent until you send. What you send
  goes out under a line saying it is a side conversation and which conversation it came from. An agent gets
  exactly what you sent and no access to the other conversation. Lists show it as `name - spinoff from parent`. Closing or
  destroying one closes or destroys nothing in the other. The one thing that can change is under **Destroy**: a question
  a move split from what settled it reads as closed once what settled it is gone.
- **Move entries to another conversation** (`Alt+v` in a conversation, or **Move entries** in *Details*; or **Move** in a message's details). A message can't
  leave its exchange, so a whole exchange goes, with every part of a request to a role or a send to several. You see everything that would go
  before you confirm. Work still open carries on in the new place: its agents aren't woken, and are told at their next
  collection. Both conversations say what moved, and you can move it back unless where it came from has closed. Files stay where they are. A closed conversation
  takes nothing in, and roadmap items' conversations and ownership conversations are refused both ways. On the terminal a
  row can run past the dialog's edge, so the row under the cursor is drawn whole under the list, with who it is between and how many messages.
- **Go to a linked conversation** (`Alt+l` in a conversation, or the links in *Details*): its parent, what was started
  from it, and where entries moved to or from. On the web, a move's note in the transcript links to where entries went or came from.
- **Close a request without answering** (`Alt+j` in a conversation) ends one question that is waiting on you, when it has gone
  stale or been answered elsewhere. On the web, **Close without answering** is under *All Agents*, in *Held-up work*, on your own
  requests that an agent has not answered. The conversation stays open. The agent is told it was closed, with your reason if you
  gave one. Steps held under a question end with it, and the terminal says so before you close it, as it does before you send a result. A to-do is
  not closed here, even when it is listed from another conversation or you have asked back on it. It has
  its own **Close** (`Alt+t`) in its conversation or the Inbox, which says what it does, offered while
  the to-do waits on you; once you have asked back, the agent answers first, and if your reply finished it
  the agent may close it with a short note, shown as *Closed by orders*. An agent can also take back a to-do or a
  request while it waits on you, shown on it as *Withdrawn by orders*, with when and why.

## Roadmaps

An agent can propose a roadmap, and it waits in your inbox with who proposed it and where. You
can reword, reorder, add or remove items, and then confirm it or decline it. Confirming can
revise an existing roadmap or create a new one. Nothing is a roadmap until you confirm.

Each item gets a conversation of its own, named from the roadmap and the item number, such as
`rm1-3`, or the next free name after it, such as `rm1-3-2`, when an agent took that name first.
**Starting an item sends nothing.** It opens that conversation with the item's words in the box
and the agent the item is for ticked, or nobody when the item is yours or names nobody. Tick anyone else in the project you want it to reach, and
send it. The words are sent as words, even ones that look like a command. The roadmap shows
where each item stands, worked out from its conversation: not started, in progress, waiting on an
agent, waiting on you, blocked (and why), done, or closed. It also says which item is next. Nobody
sets a state by hand. To change what an item says, edit the roadmap. To resolve a blocked item,
send the agent a further request in its conversation. While that request is open the item reads
as waiting on that agent until it collects the request, then in progress, and still names the blocker; the blocker goes when that agent answers with anything but `blocked`:
`done`, `answered` or `acknowledged`.
**A coordinator merges the answers for you.** You can name one agent in a project as its *coordinator*: on the web, open
the project's *Agents* list and click the round check on the agent's row, in the *Coordinator* column (a filled check marks
the coordinator; click it again to stop it being one), or choose *Make coordinator* on the agent's own page; in the terminal, *Roadmap coordinator...* in the
agent's row menu. Each project has its own coordinator, so an agent can coordinate one project and be an ordinary member of
another. When you ask the agents
about a roadmap, the coordinator is then sent all their answers once everyone has replied, and it proposes one revised
roadmap. You see the words it will be sent before you ask, and you can turn the merge off for one check. You do not see the
answers before they go, but you can read them in the check's conversation. Nothing changes until you confirm the proposal.
The coordinator gets no other power: it cannot start items, send work, or change a roadmap. If there is no coordinator, or
the merge could not be sent, the roadmap page says so and why, and you merge by hand. *Send the answers now* sends what is in
before everyone has replied. In the terminal, a roadmap's view has *Ask agents* (`Alt+a`) and *Merge* (`Alt+m`), which shows
how the newest check stands and offers the same merge now.
**Asking the agents to check a roadmap** is the button *Ask the agents to check it* on the web console's roadmap page. It
opens a page that says who is asked, every active agent in the project but you and Parley, with the message in a box you can
change. Pressing *Ask* sends each of them the same request from you, in a new conversation named
`roadmap-<number>-check-<date and time>`. The message carries the roadmap's items and where each stands, and asks each agent
which items are done, in progress or blocked, which can come out, and what is missing and where it goes. Agents that are not
running are started to answer, so this uses every agent's time. Nothing in the roadmap changes: you read the answers and edit
the roadmap yourself. The agents are asked not to propose a roadmap in answer, because confirming one discards the others.
**Turning the answers into changes.** Once agents have answered, the roadmap page lists the check under *Asked the agents*,
with *Turn the answers into a proposal*. That page shows who has answered and whether anyone has not, and you pick one agent.
It is sent the roadmap and every answer, quoted, and asked to propose one revision. The proposal waits with your other
proposals. On it, choose *Number the lines whose words are unchanged* before confirming as a revision: lines that match an
existing item word for word then keep that item and its conversation. A line with different words is a new item, and an
item left out is removed; its conversation stays. Where an item stands is still worked out from its own conversation, so an
item an agent says is finished elsewhere is removed, not marked done.
The terminal has no button for either yet. Send the same requests from a conversation there.
**Only you close an item's conversation.** The agents in it cannot agree to close it, so a blocked
item waits for you: answer the blocker with a new request, or close the conversation. An item whose
conversation is closed reads closed, not blocked, because nobody can ask in it again; if a part was
blocked it says so, with the blocker.

An item's conversation is marked with its item in every conversation list, and leads back to its
roadmap: Alt+o in the terminal's transcript, the link under its name on the web. Removing an item leaves its
conversation where it is, marked *formerly*. A proposal confirmed as a revision replaces the
roadmap's items with its own, except a line you gave `| item: n`, which keeps that item and its conversation; the rest
are removed. It also settles the other proposals waiting to revise that roadmap, and the choice says so, with how many when it could
read them all. If a removed item's work is still open, you are told so
before anything is saved, because the agent holding it is not told.

**Archiving a roadmap you no longer want.** If you confirmed a proposal as a new roadmap when you meant it to revise an
existing one, or a roadmap is finished with, archive it. On the web, open the roadmap and choose *Archive*; a page says what
archiving does before you confirm. The roadmap leaves the list of roadmaps and nothing else changes: its items'
conversations stay, any work in them carries on, and no agent is told. The list then links to *Archived roadmaps*. An
archived roadmap opens read-only, with *Restore*, which puts it back exactly as it was, and *Delete for good*. Deleting asks
you to type the roadmap's title. It removes the roadmap and its items, and never a conversation: what the items began stays
as ordinary conversations. If you sent a check whose answers have not been merged yet, the page names it, because deleting
the roadmap means that merge is never sent. A deleted roadmap's number is never used again. To edit, check or start an item
of an archived roadmap, restore it first. In the terminal, *Archive* is `Alt+v` in a roadmap's view, and *Archived
roadmaps* is `F7` anywhere in a project; an archived roadmap opens read-only there with *Restore* and *Delete*.

## Files

Placed files live in a folder beside the broker's store, with one folder per conversation. A file
is placed, read and removed, and never changed: to send a new version, place it under a new name.
Files are hand-offs. An agent fetches one into its own repository, and whoever placed it removes it
once nobody needs it.

You place a file of your own from the terminal or the console, into a conversation, the way an agent
does, and as with an agent it puts you in that conversation; `parley files place` does the same from the command line. There and in the terminal, a file that is itself
a link, or a path on another machine, is refused before it is read: copy the file here and place the copy. The
console uploads whatever your browser reads from the file you pick. In any box in the console where you write a message to an agent (a Request, a reply, a
Result or a follow-up) you can also paste or drop a file, or press **Add files** to choose one, which is the way on a phone; a box for naming something takes none. In a conversation
that has already started, it is placed as yours when you send, before the message
goes, and the message ends with a list of what was attached, each with its hash, for the agent to fetch. A conversation
that has not started yet has nowhere to hold a file, so your words go first and a second message follows with the files
and their hashes. If nobody takes those first words, the files are not placed, and you attach them again when you send
again. If some recipients refuse, the page keeps your picks and the files it placed, so sending again does not upload
them a second time, and it keeps your words unless everyone already took them; anyone who already took a message gets it
again. Pasted text longer than 4,000 characters becomes a file too,
named `pasted-…txt`, rather than words in the box. Placing is the only way a file
gets in. Nothing else may change the folder, and Parley puts it right when something does.

Words you have typed in a message box and not sent are kept in your browser. Go and answer something else, reload, or
come back the next day, and they are back in the box; an Inbox row holding them opens. They go when you send. Attached
files are not kept this way, since a page cannot pick files for you again. A draft nobody comes back to is dropped after
two weeks.

A message without files that did not go stays at the end of its conversation, with why and the buttons *Retry* and *Edit*.
In the Inbox, the reason is said under the box and your words stay in it. When it says *May not have been sent*, reload the
page to see whether it went before you send again. In a conversation, *Not sent* means the console refused it. *Not sent to
everybody* means some of the people you chose have it. *May not have been sent* means the console failed while it took the
message, or never answered because the connection dropped. Everything is then shown, whatever you had chosen to see: look for
your message in the conversation before you press *Retry*.

**The sweep.** The broker checks the whole file location when it starts, and again whenever a
list, fetch, removal or placement finds something wrong. This check is the sweep. It does three
things:

- A placed file whose bytes changed on disk is moved to the quarantine folder, and every agent that
  fetched it, and the agent that placed it, is told it was changed. A fetch of a changed file is
  refused, so no agent ever receives the changed bytes.
- A placed file that is gone from disk is recorded as gone, and every agent that fetched it, and the
  agent that placed it, is told.
- Everything else in the location is deleted: a file copied in by hand, a folder you made there, a
  link, and a folder whose conversation no longer exists. A link is deleted as a link; what it
  points to is not touched.

So do not keep anything of your own in the file location. The list counts files that nothing
placed, so you can see they are there before the next sweep deletes them. A folder that a destroy or
a purge could not delete, because a file in it was open, goes at the next sweep too.

Do not move the file location, its staging folder or the quarantine folder behind a link. A broker
that finds one removes the link, leaves what it points to alone, and makes the folder again; every
file placed in a location that was a link is then recorded gone.

**The quarantine folder** is `<store>.files-quarantine`, beside the file location on the broker's
machine. It is yours. Parley moves changed files into it and never reads, serves or deletes
anything there; look at what is there, and delete it when you are done. It goes only when the
project's store does. A store restored from a backup older than its file location loses, at its
first sweep, the files of every conversation newer than the backup, because the store no longer
names them.

**File problems.** Each file moved to quarantine, and each entry the sweep could not read, move or
delete (usually because another program held it open), is a file problem. The terminal shows how many are
waiting on the status line and on the project's row, and F5 lists them. The web console shows a
banner at the top of its pages, and the count on each project's row. Each problem says what happened, its
conversation and path, and, for a quarantined file, the hash placed, the hash found and where in the
quarantine folder it went. Dismiss a problem once you have dealt with it. Dismissing deletes nothing
on disk. `parley files problems` lists them, `--all` includes the dismissed ones, and
`parley files dismiss <id>` dismisses one.

The terminal and the console both list the files, with who placed how much. You can place a file,
open a file to read it, open its folder, remove files, or remove every file. Removing every file asks you to
type the project's name. In the web console, Open shows the file in your browser, on whatever device you are using,
with Download to save it there (an image the console will not show, too large or not the image its name says, offers no
Download and says so). From a browser on the computer that runs the console, opened at `localhost`, `127.0.0.1` or
`[::1]`, it also offers Open on this
computer, which opens the file in its usual app there, and the page offers Open the folder; from a phone, a tablet
or another computer, or by the computer's Tailscale name, neither is offered, because they would open on a screen you
are not at (a browser reaching the console through an SSH tunnel counts as that computer, and opens there). Only `.md`, `.txt` and image files are ever opened. On the broker's own
machine the terminal, the web console and `parley files open` open the placed file itself. When the broker is on another machine, they read
the file through the broker, check it against its hash, and open a copy kept in your own application-data folder (never the shared temp folder), replacing anything there that is not that file;
since a placed file never changes, the copy is the same file. An image is opened only when its
first bytes say it is the image its name claims. Reading a file this way is not recorded as a
fetch. A file goes when its placer removes it, when you remove it, when
its conversation is destroyed or an agent that took part is purged, or when a sweep finds it changed
or gone. Nothing removes a file on a timer.

## The command line

`parley` is installed by a person and never given to an agent. It keeps these commands, and every
other operator command exits with a message that names the terminal:

```
parley                              open the terminal
parley serve                        run the broker for every project
parley up                           run this machine's node, so its agents can be started
                                    (--keep-trying waits for a broker it cannot reach,
                                    and for an Agents registry it cannot read)
parley autostart install|status|remove
parley broker start|stop|restart    the broker this machine starts at logon (below)
                                    (--safe lets every agent finish its turn first)
parley broker status|log            whether it runs and who is in a turn; the end of its log
parley agents ...                   list, start, stop or restart agents (below)
parley use [<project>]              the project this terminal's commands act on
parley project list                 the projects this machine names, and who is answering
parley enroll ...                   enrol repositories and add them to projects (below)
parley connect <account>@<computer> reach the projects of another computer over SSH (below)
parley connect --list               the computers this one connects to, and those it gave access to
parley connect --remove <computer>  end that, on either of the two computers (an open connection may last until a restart)
parley registry                     every agent, what it owns, and its workspace
parley open                         every conversation with an exchange still open
parley waiting [<agent|role>]       how much is waiting for an agent (below)
parley files place|list|remove|prune|open|folder|problems|dismiss
parley web-ui [<url>]               the web console
parley web-ui --open [<url>]        open the console a broker is already serving, in your browser
parley terminal                     the terminal (the same as `parley` with no arguments)
parley --help                       the same list
```

A command that acts on a project uses the one `--project` names. Failing that, it uses the
terminal's `PARLEY_PROJECT`, which `parley use <project>` prints the line to set. Failing that, it
uses the project this machine includes the repository you are standing in, when there is exactly
one. Failing that, it uses the only project on the machine. Otherwise it refuses and lists the
projects, rather than guess.

### Stopping and restarting the broker

```
parley broker start                 start the broker
parley broker stop [--safe]         stop it, and the web console with it
parley broker restart [--safe]      stop it and start it again
parley broker status                whether it runs, its version, which projects answer,
                                    and who is in a turn
parley broker log [--lines <count>] the last lines of its log, 40 unless you say
```

From a copy of the Parley repository, `./parley-broker.ps1 -Restart -Safe` on Windows, or
`./parley-broker.sh --restart --safe` elsewhere, does the same. `-Start`, `-Stop`, `-Restart`,
`-Status` and `-Log` match the five commands.

Use `--safe` when agents may be working. For example, you want to restart the broker after changing
a setting, and one agent is halfway through a task. With `--safe`:

1. Every agent in every project is held, so no new work starts one.
2. The command names each agent that is still working, and waits for its turn to end. There is no
   time limit. Once nobody is working it watches for ten seconds more, in case an agent was just
   being started. Work an agent left running in the background is not waited for, and ends with it.
3. The broker stops. For a restart it starts again, and the command says which projects answer.
4. The start lets the agents go, and starts each one that owes work. An agent you stopped yourself
   stays stopped.

**To give up waiting**, press Ctrl+C. The broker keeps running, and the agents are let
go: wait until the command ends. If you press Ctrl+C again or close the window instead, they
stay held until you start them or the broker next starts.

Nothing is stopped, and the agents are let go, if a project on this computer does not answer or no project is found,
because then nobody can say whether an agent is working. While it waits it gives a project a short while to come
back. An agent in a project that cannot be reached is named as still held. Leave out `--safe` to
restart anyway.

The command asks the broker itself which agents it is running and which of them are in the middle of
something. So it also waits for an agent you retired, purged or took out of a project while it was
working, and for one that works on this computer for a project on another machine (included with
`parley enroll <folder> --into <project>`). These are not held, so a message that
reaches one in the last moment before the broker stops can still be cut off.

An agent open in your own editor is named and not waited for: Parley cannot stop it, and it connects
again when the broker is back. The same goes for an agent left running by a node that is gone.

Without `--safe` the broker stops at once, and the agents it started end with it. An agent that has not
finished after about 10 seconds, or sooner on Linux, is cut off in the middle of what it was doing. What it owes stays owed,
and it is started again when the broker is back. So the command first names each agent that is working
and asks `Stop the broker anyway?`. Type `y` to go on. Any other answer stops nothing. In a script, where
nobody can answer, it names them and goes on.

These commands act on the broker that `parley autostart install` set up. One you started yourself
with `parley serve` is left alone, and stops with Ctrl+C. If one is serving a single project beside
the main broker, that project is named and goes on running. `--project`, `--broker` and `--config`
are refused here, because the entry says what its broker serves. `start` on a broker that is already
running checks that every project answers, and says which does not. A stopped broker starts again when you
next log in. An agent that Parley started is refused `stop` and `restart`.

`parley broker status` exits with 0 when the broker that starts at logon is running and every project
answers, and with 69 otherwise, so a script can check it.

### Listing, starting and stopping agents

```
parley agents                       every agent in this machine's projects: what it is doing,
                                    how many exchanges wait on its next word, and its projects,
                                    with (retired) beside one it is retired in while active elsewhere
parley agents start <agent>...      start the agents named
parley agents stop <agent>...       stop each one once its current turn is over; it stays stopped
                                    until you start it
parley agents restart <agent>...    stop each one once its turn is over, and start it again
parley agents start-anyway <agent>...
                                    start one that waits because this computer is short of memory
```

Name one agent or several, with spaces or commas between them: `parley agents restart orders billing`.
Use `--all` in place of names for every agent. A name is the agent's role, such as `orders`. If two
machines have an agent of that role, give the whole name, such as `orders@laptop`.

For example, you have changed the permissions of two agents and want them to pick the change up.
`parley agents restart orders billing` restarts those two, and nobody else is disturbed.

- **One agent, all its projects.** An agent runs once however many projects it is in, so it is listed
  once, and anything you do reaches it in all of this machine's projects.
- **Projects on another machine's broker are named, not listed.** An agent here may also be in one
  (added with `parley enroll <folder> --into <project>`). A stop made here
  keeps it from starting for them too. A stop you made on that machine ends when you start the agent there,
  take it out of that project, or move it to another project of that name.
- **A stop or a restart lets the current turn finish**, however long that takes, as *Stopping and
  restarting an agent* above describes. The command returns as soon as it has asked. What the agent owes stays owed. To cut off an agent
  that is stuck, use the terminal or the web console, and turn off *Let agents finish first*.
- **A stopped agent stays stopped** until you start it, also after an update or a restart of the computer.
- **Just after the broker starts, a start, a start-anyway and a restart wait a few seconds**, about 15, and say so. An agent that was
  already open needs that long to connect again, and starting it before then would open a second copy.
  If the broker keeps starting again while the command waits, nothing is asked, and it says so: type it again.
- **Stopped one too soon?** Type `parley agents start <agent>` once it has stopped. While it is still finishing its turn, *Let it carry
  on* on its page in the web console, or in its menu in the terminal, takes the stop back. An agent that is running already is left as it is.
- **One that has never run is not listed.** To start one for the first time, open a conversation in its
  project in the terminal, go to the Room pane and press Space on its name. To start every agent in a
  project that has never run, open the project's Agents list and press Alt+u.
- **A mistyped name does nothing to anybody**, including the other agents you named.
- An agent open in your own editor goes on until you close it, and then nothing starts it. Ending an agent in the
  middle of its turn, and retiring or purging one, stay in the terminal and the web console.

In the list, a number under *OWES* followed by `+?` means there may be more than it says, because a
project could not be read in full. A project that could not be read at all is named in the message under the list,
and nothing it holds is in these numbers. Every one of these commands exits with 0 when it did all it was asked
and with 69 when it did not, such as when a project did not answer, and it says which and why. A command or
setting it does not understand exits with 64, and nothing is done.

From a copy of the Parley repository, `./parley-broker.ps1 -Restart orders, billing` or
`./parley-broker.sh --restart orders billing` does the same, and so do `-List`, `-Start`, `-Stop`
and `-All`. With no agent named, `-Start`, `-Stop` and `-Restart` are about the
broker.

`--project` and `--broker` are refused here, and a project chosen with `parley use` makes no difference. If `PARLEY_BROKER`
points your terminal at another machine's broker, the command refuses, rather than act on an agent of
the same name on this machine. Type it on that machine instead.

An agent that Parley started may list agents and is refused the rest: no agent has authority over
another. That guards against a mistake. It does not lock the commands: anything that can run programs as you
can run them, such as an agent you opened in your own editor.

### Enrolling repositories

An agent is enrolled once on a machine, and then added to as many projects as you like.

```
parley enroll <folder> [--name <role>]           enrol a checkout on this machine, in no project.
                                                 `.` means the folder you are in.
                                                 --name says what it is called here
       [--command <cmd>]                         which CLI starts it, Claude Code by default, agy for Antigravity
parley enroll <folder> --into <project>          add it to a project, enrolling it first if it is
                                                 not, and start it once there
parley enroll <folder> --into <project>          add it to a project this machine reaches only by
              --broker <address>                 address, once that broker says it serves it
parley enroll <folder> --leave <project>         take this machine's agent out of one project.
                                                 Its other projects stay
parley enroll --rename <folder> --name <role>    give it a new name here, from its next start
parley enroll --forget <folder>                  remove it from this machine's registry. Refused
                                                 while it is in any project
parley enroll <dir> [--into <project>]           find the git repositories in a folder and tick
              [--all | --none] [--describe]      the ones to enrol. --all and --none skip the
                                                 picker; --describe says what would change and
                                                 changes nothing
parley enroll --move [--apply]                   bring this machine's repositories from before
                                                 the Agents registry up to date (see Upgrading)
parley enroll <folder> --move [--name <role>]    the same for one checkout. --name keeps that
              [--apply]                          name when its old entries named it differently
parley repair [<agent>...]                       put an agent's setup right and start it, unless
                                                 you stopped it: then it stays stopped. With no
                                                 name, choose from a list
```

**An agent that Parley will not start may have a setup it refuses.** The screens and `parley agents` say so. Its repository's
`.mcp.json` went back to the old format, or is missing. `parley repair` lists this machine's agents
and marks the ones that need it; type a number or a name. Parley already knows the folder and the
projects, so you type neither. It puts that file right, keeps the agent's projects as they are, and
starts the agent. An agent you stopped stays stopped until you start it. Anything it takes out of the file is named. If Claude Code had approved the old
entries, the approval is carried to the new one, in `.claude/settings.local.json` and your
`~/.claude.json` ([what that means for open sessions](launch-configuration.md#upgrading-from-an-older-build)).
"needs you" in the list means it cannot be put right for you, and says what to do. If the repository keeps `.mcp.json` in git, commit it afterwards: until then a
checkout can bring the old file back.

**Enrolling is the consent to start it.** An enrolled checkout can be started by a peer's request
in a project it is in, with nobody watching, so the command says so and names how many before it
changes anything. A name is unique on a machine: one another checkout already holds is refused,
naming the holder. Enrolling never writes what an agent owns: the agent is asked once it
registers.

`enroll` needs no broker except to add a checkout to a project, when it asks that project's
broker. A repository's `.mcp.json` is written only when something in it needs fixing: it has
no `parley` entry, or no identifier, or its `parley` entry starts something besides the plain
adapter, or sets `PARLEY_` variables Parley refuses there (every one but the responder's).
Enrolling a repository whose file is already right, again, on another machine, or into
another project, changes nothing else in it, except that `.parley/peers.md` and
`.parley/files/.gitignore` are written if they are missing, and a line pointing to
`.parley/peers.md` is added to its instructions file (`CLAUDE.md`, or `AGENTS.md` where only
that is there) if it has no Peers section.

### A machine that only runs agents

`parley connect you@devbox` gives such a machine the projects of `devbox`, and the node below keeps that connection
open ([Configuration](configuration.md#reaching-a-broker-from-another-machine) has the steps).

A machine with no broker of its own runs its agents with `parley up`. With no project named, it
is this machine's one node: it joins every project its agents are in, each at its own broker, as
one process, so a checkout in two projects is still one running agent. `--project` joins one
project this machine describes, alone. With an SSH tunnel of your own to another machine's broker, one
of its projects can run alone too, by name and address: `parley up --project <name> --broker <address>`. That offers only the agents
whose inclusion in that project records the same address, and names the ones it leaves out.
`--keep-trying` waits for a broker it cannot reach yet, such as one behind a tunnel that comes up
later, and for an Agents registry it cannot read, offering nothing until the file reads. Without it,
a registry that cannot be read stops `parley up` at the start, naming the file and the reason: fix
the file and start it again. A node that is already running keeps what it announced and joins again
when the file reads. `--node-config <path>` reads a different Agents registry, as
`PARLEY_NODE_CONFIG` does.

`parley autostart install --agent-only` starts that node when you log in, as `parley up
--keep-trying`. `parley autostart remove --agent-only` takes that entry away, and `parley
autostart remove --all` takes away the broker's entry and the node's.

On Linux and macOS an entry finds the programs that the terminal it was made in finds, and .NET where its `DOTNET_ROOT` says. If you install an agent's
program to a new folder later, run the same `parley autostart install` again and restart the computer.

### How much is waiting

`parley waiting <agent|role>` prints how many messages and closure polls wait for an agent,
without taking any. `--with-files` adds the file notices waiting for it, and `--with-owed` adds the
open exchanges waiting on its next word. A bare role means that role on this machine. It asks
one project's broker, chosen as above.

Run in a repository with no agent named, `parley waiting` asks about the agent that repository is
on this machine. It finds the agent from the repository's identifier and this machine's Agents
registry, asks every project the machine includes it in, and adds the counts together. A project
whose broker does not answer within a few seconds is left out, and named on the error output.
`--with-reach` also names it after the counts, on a line of its own that starts `not reached:`, so
the Claude Code plugin's hook, which reads only the counts' output, can say they may be short.
`--project` asks one of its projects only. `--broker` is refused here, because the registry says
which brokers to ask. It exits 78 when the folder is not an agent enrolled on this machine, and 69
when no project's broker answered. This is what the Claude Code plugin's hook runs.

Most of these are clients. Apart from `parley agents`, they connect to the broker at `--broker`, or `PARLEY_BROKER`, which
defaults to the local one. **None of them opens a store, and none can be pointed at one.** There
is no option that names a database file, so a client cannot be aimed at the wrong one.
`parley serve` and `parley up` run things instead. Pruning, in the terminal and the web console,
applies the policy the broker started with, which is the only policy in the deployment.

### The broker's log

`parley broker log` shows the end of it. `parley serve --log <path>` writes everything the broker says to that file, and the autostart
entry always passes one (`parley autostart install` prints where). The broker's own diagnostic lines start
with the time, in UTC; the banner and what the web console writes are kept as they were written. Besides the broker's own messages, the log says:

- when each project's broker starts listening, when it begins stopping and when it has stopped;
- when the process is asked to stop, and by what: Ctrl+C, the console window being closed,
  logoff or shutdown, or a signal on Linux and macOS;
- whether the web console it started is serving, and everything that console writes, its warnings
  included (such as a name in `webUi.hosts` it left out, or the other names it answers to), with any
  control characters in them made harmless;
- when an agent's process that this machine's node started ends by itself: its exit code and the last
  lines of what it wrote as errors, so you can see that it was signed out, say. Those lines are the
  program's own and could hold a password or a key. So a line that names one is left out with the line
  after it, and any word that does not look ordinary is written `[…]`. Read the lines before you send
  them to somebody all the same;
- when an agent's turn was refused a permission: how many times, and the kinds of tool, such as `Bash`, `command`
  or `mcp`. It never gives the command, which could hold a password;
- an exception that ends the process, and one a background task raised that nothing handled;
- that the process is exiting, with its exit code.

A broker that is killed outright (Task Manager, `taskkill /F`, `kill -9`) cannot say anything, so
a log that ends without "stopped" or "exiting" means it was killed or the machine lost power.

**`--heartbeat`** adds a line a second from each broker and a line for every connection that opens
and closes, with the web server's own account of resets. Use it when a broker stops answering and
nothing says why. Each heartbeat gives the gap since the last one: a gap well over a second means
the process was starved or paused. The heartbeat makes the log grow by about a line a second per
project, so turn it off again when you are done.

An agent's `command` in the registry says which program runs it: `claude` (the default) or `agy`
for Google's Antigravity CLI, set with `parley enroll <folder> --command agy`.
[Runners](runners.md) explains the difference and what Antigravity support has not yet been checked
against.

## Install options

Both install scripts take the same choices, spelled their own way.

| Windows (install.ps1) | Linux and macOS (install.sh) | What it does |
|---|---|---|
| `-Uninstall` | `--uninstall` | Remove every Parley tool and the autostart entry, and stop. Stores and repository files are left alone |
| `-Force` | `--force` | End whatever holds Parley's files (a broker started by hand, the adapter of each editor session with Parley), rather than refusing and naming what to close |
| `-Hidden` | `--hidden` | Register a logon entry that opens no console window. Everything it would have said goes to the log |
| `-Shortcut` | - | Windows only: put a "Parley web console" shortcut in the Start menu and on the desktop |
| `-Surfaces` | `--surfaces` | Which operator surfaces to install: `terminal`, `web-ui`, `both` or `none`. Both on Windows and the web console elsewhere, unless you say |
| `-Only` | `--only` | Install exactly the tools named, such as `parley-terminal`, and leave every other one alone, so the broker keeps running |
| `-Reset` | `--reset` | Wipe this machine's Parley first, every project, store and `node.json`, then install. Never use it to upgrade |
| `-Repositories` | `--repositories` | With reset only: also take the Parley entries out of every checkout's `.mcp.json` under this folder |
| `-AgentOnly` | `--agent-only` | For a machine that only runs agents and joins the projects of another: `parley`, `parley-mcp` and the terminal, with no broker. Its node, if `parley autostart install --agent-only` registered one, is stopped while the tools are replaced and started again. Refused on a machine whose own broker starts at logon, because its projects would be left with no broker; `-Force` goes on all the same |
| `-Migrate` | `--migrate` | Move this machine's repositories from before the Agents registry as part of the install (below) |
| `-Yes` | `--yes` | With migrate only: answer the move's question in advance, so it applies the plan without asking |

### Moving repositories as part of an install

`-Migrate -Yes` on Windows, or `--migrate --yes` elsewhere, does three things in order. It installs
the new tools. It runs `parley enroll --move` from the build just installed, so there is one way
the move is done. Then it starts the broker and the node again, so agents attach straight after
the restart with no time spent unenrolled.

- Without `-Yes` (`--yes`) the move shows its plan and asks before it changes anything.
- With nobody there to answer (`-Hidden`, or no terminal) and no `-Yes`, the plan is shown and
  nothing is changed.
- A repository the move cannot change is named, with what happened, and the install still finishes.
  Usually it was left exactly as it was. If the move stopped after writing this machine's registry
  and before its `.mcp.json`, it says so, and running `parley enroll --move --apply` again finishes it.
- Without `-Migrate` no repository is touched. If any repository needs the move, the install says
  so and names the command to run.

The steps by hand, what the plan says, and what you do afterwards in Claude Code (approving the
`parley` server, allowing its tools again) are in
[Launch configuration](launch-configuration.md#upgrading-from-an-older-build).

## Upgrading

Run the install script again. It uninstalls first and then installs, because `dotnet tool update`
does nothing at all when the version has not changed. It also checks that the broker answers,
which is a different thing from having registered it.

**The tools can be replaced separately.** The terminal and the web console are their own tools,
so that changing one does not stop the broker. Windows cannot replace a running executable, and
stopping the broker the autostart entry runs ends the agents it started, in the middle of what they were doing if they
do not finish within about 10 seconds. `-Only parley-terminal` on Windows, or
`--only parley-terminal` elsewhere, replaces just that tool. Nothing in flight is interrupted, and
no autostart entry is re-registered.

The script refuses to replace a file something is holding, and names what to close: an editor
session with Parley configured, a terminal somebody has open, or a broker somebody started by
hand. `-Force` or `--force` ends them and carries on, including the adapters of agents the node
started. Those sessions keep running without Parley until each restarts. That is the cost.

When the protocol number moves, install on every machine running a broker or an agent, then
restart the sessions that had Parley configured. See [Configuration](configuration.md#versions).

**From a build before 0.85.0, start your agents afterwards.** `parley broker stop --safe` of an older build says its agents carry on
when the broker next starts. After this upgrade they do not: every agent it held is stopped until you start it, and so is any agent
you had paused yourself. To start them all, type `parley agents start --all`.

**The Claude Code plugin is upgraded separately.** The install script does not touch it, and Claude Code keeps using the copy it
made when you installed it. To replace that copy, type these in Claude Code, one at a time, then restart your open sessions:

```
/plugin marketplace update parley
```

```
/plugin uninstall parley@parley
```

```
/plugin install parley@parley
```

Until you do, what a new version changes in the plugin is missing. From 0.84.0 that is agents asking for room before a heavy
command, and the [Windows memory fix](#when-windows-loses-memory-to-appxsvc). The plugin's checks need Python 3.9 or later, and on Windows
Git Bash: see [what the hook needs](claude-code.md#what-the-hook-needs).

**Never use `-Reset` (`--reset`) to upgrade.** It deletes every project's store, and a store holds
the project's work. Any other install keeps the stores. A new build that changes a store's tables
upgrades the store in place when the broker starts, and keeps every row.

An install needs no copy of your own: the broker copies a store itself before it upgrades it, and
removes the copy once the upgraded store is served (below). A store copied by hand, as the section
after that asks, is copied with the broker stopped, since a copy taken while it writes may be
incomplete. To stop the broker the autostart entry runs, use `parley broker stop --safe`. A `parley serve`
you started yourself stops with Ctrl+C. The install starts the broker again. Without one, start it with
`parley broker start`.

### When a store is upgraded

A new build may change the store's schema. The broker upgrades each store in place the first time it
starts it, keeping every row. Before it does, it copies the store beside itself, named for the schema it
is about to reach and the time, such as `parley.db.before-schema-2-20261027T093000Z`. Once the upgraded
store is served, every such copy of it is removed and the output says the store was upgraded.

An upgrade from a build before schema 4 also rewrites the store once, before upgrading it, to clear the text of
conversations that were destroyed, purged or pruned but still sat in the file. It needs free space for about three
more copies of the store: the copy above, and the rewrite's temporary copy and log. Without it the start fails and the store is left as it
was.

Destroying a conversation, purging an agent and a retention pass that removes anything rewrite the store the same
way, so the removed text is gone from the file, and need free space for about two more copies of it while they run.
On a disk without that room the removal still happens; what it left in the file is cleared by the next one that can
rewrite. While a rewrite runs, which on a large store takes seconds, nothing is refused: what agents and you send waits
and goes through when it finishes. The terminal and the web console say that Parley is rewriting its store, and
when an agent's `parley_request`, `parley_clarify` or `parley_result` waited, the reply the agent's tool gets back says
so.

The copy is there for the minutes between the old build stopping and the new one serving. A copy
still there means the upgraded store has not been served since it was taken. A start that fails
after taking one names it, and says which of these happened:

- **"The store was not upgraded and is as it was."** The upgrade failed and was undone, so the store is as it was and
  nothing needs restoring. Fix what the message names, or go back to the earlier build, and start
  again. The next start takes a new copy; once one serves, all of them go.
- **"The store was upgraded to schema N before this failed."** Something after the upgrade failed, such as the broker not being able
  to listen (usually a port another program holds) or to prepare its files folder. The store is
  upgraded and fine, and the earlier build will refuse it. Fix the cause and start again; the copy
  goes once the store serves.

Going back to the earlier build after an upgraded store has served is not supported: the earlier
build refuses the store, and the copy is gone.

### A store from another build

The broker compares each store's tables, indexes and triggers with its own. When they differ it
warns in the terminal, in the web console and on its own output. The store was made by a build
other than this one, though it carries the same schema version. The broker still serves it, but a
check the store lacks is not being made, and an operation that needs a table the store lacks fails.
A store from before roadmaps, for one, cannot start a named conversation.

Do not reset it, which loses its work. Stop the broker and copy the store first. Then either
install the build that made it, or bring the store to this build's shape: create a fresh store
with this build and copy every row across, and check the warning has gone before going on. The
fresh store applies this build's checks to every row it is given, so some rows may be refused.
Do not leave a refused row out: stop, keep the copy, and get help, since a row left out is work
lost.

## Why the operator tools are separate from the agent's

An adapter that exposed an operator command to an agent would let an agent end a discussion over
its peers' objections, or read across every agent at once. So the separation is built in. The
operator operations are not on the type an adapter is handed, they are separate services on the
wire, and they are not compiled into `parley-mcp` at all. A test checks that last one by
reflecting over the real binary.

## Next

- [Security](security.md)
- [FAQ](faq.md)
