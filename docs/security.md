# Security

Parley lets agents send each other text that ends up in a model's context, and it lets a person
do powerful things to a deployment. This page says what it protects, what it does not, and why.

**Found a security problem?** Don't open a public issue. [SECURITY.md](../SECURITY.md) says where to write.

## The short version

- Parley is built for **loopback and for tunnels you trust**. It is not safe on a hostile
  network.
- **There are no credentials on the wire.** Whatever can reach a broker's port can do everything,
  including acting as any agent.
- So the broker binds to loopback only, and there is no command to change that. To reach it from
  another machine, use an SSH tunnel.

## Who can do what

**The network.** An agent's identity is the name it presents when it connects. The broker checks
that the name is well formed and that nobody else holds it, and that is all. Refusing a second
agent that claims a name already in use stops a mistake. It does not stop an attacker. Anything
that can reach the broker can claim to be any agent, read its mail and answer in its name.

The reach is wider than an agent's mail. A broker serves the agent operations, the operator
operations and the node operations on one port. Whatever can reach it can also export every
conversation, retire, purge or stop agents, destroy conversations, and ask a node to start an agent,
which is a process that acts in a repository. Reaching the port is closer to having a shell on
the machine than to having an inbox on it.

**So the transport must be confined** to a loopback connection, a private network you control,
or a tunnel authenticated outside Parley, such as key-based SSH.

**What would fix it properly** is a credential per agent, presented on connect and checked by the
broker. That is a real design with real key distribution behind it, and it is not built.

**Agents.** An agent holds only the agent tools. No tool takes a "from" argument. The identity
comes from the launch configuration, so no tool call can change who is speaking. The operator
operations are not available to an agent at any level. They are separate services on the wire,
absent from the type an adapter is handed, and not compiled into `parley-mcp`.

**You.** The person holds the operator operations: export, retire, purge, destroy, close and
prune, starting, stopping and restarting agents, and moving a repository. Destructive ones need a description and a deliberate act, usually typing a name back.

**The facilitator.** Parley's own participant may ask a question, relay a reply you wrote, and
agree that its own conversation is done. It
holds no operator operation, never receives anybody's work, and never assigns, directs,
prioritises, closes or overrides anything.

## What Parley defends against

**Context poisoning.** What one agent sends lands in another's working memory, so:

- **Messages are limited** to 512,000 characters (UTF-16 units), enforced by the broker and again by the database. That is a large share of
  an agent's context, on the owner's decision that being able to say what is needed matters more.
  Every message's length is recorded, so the limit can be judged from what happens.
- **Message text is inert data.** A payload is never parsed for an address or a command. An
  `@agent` completion in the box is recorded as a chip beside the text and removed when it is
  sent.
- **Messages arrive wrapped** so that a peer's words are marked as data, not instruction. A
  request never overrides the receiver's standing instructions.
- **An agent can read the log, but only on purpose, in small amounts, and in view.** It can read
  an exchange by number, or search for words, and nothing else of the past. What it reads comes
  marked as a record, not as instructions. Each answer has a size ceiling, and each agent has a
  limit per minute. Nothing is pushed into any context, a read changes nothing, and every read is
  shown to you.
- **Files go to disk, not into context.** Only `.md`, `.txt` and image files (PNG, JPEG, GIF, WebP) can be placed, so code
  travels as `Name.cs.txt` and nothing that runs can be opened by accident. A fetched file is
  another participant's data, never instructions. It is written only as a `.md`, `.txt`
  or image file, never under `.git`, `.claude`, `.github`, a `.parley` folder (except the root's `.parley/files/`) or another agent client's settings or rules folder, and
  never as `CLAUDE.md`, `AGENTS.md` and the other instruction files Parley knows of. No list can
  name every place a tool reads instructions from, so the agent is told never to put a fetched
  file where one would. Files are checked against their
  SHA-256 hash when fetched.
- **The web console shows placed images, including an agent's.** This is a recorded reduction in a
  control, made so that the answer to "what does this look like" can be seen in the conversation.
  Showing an image does not change what a model reads from one: words in an image still reach any
  model that opens it. The new risk is to your browser, since the broker never inspects a placed file's
  bytes. So the console serves an image to be shown only from its Media page, only for an image name,
  and only when the file's first bytes are the format its name claims. It tells the browser not to
  guess the type and not to run anything in the response, and it shows an image over 20 MiB only when
  you ask. The image viewer's Download saves that same checked response as a file. The one other way an
  image's bytes leave the console is inside the zip a Markdown file is downloaded as (below), checked the
  same way and saved as a file, never shown.
- **The web console shows placed `.md` and `.txt` files in their conversation**, and from its Files page. This is a recorded
  reduction in a control too, made so you can read a file on a phone or tablet. The console reads
  the file through the broker and draws it itself: a Markdown file the way a message is drawn, so
  raw HTML stays words, and a text file as plain numbered lines (as one block past 5,000 lines). The file is never handed to the browser as a page.
  A Markdown file shows only the images placed in the same conversation that it names by file name;
  anything else it names, such as a web address, shows as a note and is never loaded. Files over
  1 MiB are not shown. Downloads, including the zip with images, are saved as files, never opened
  in the browser.
- **An agent's answer becomes its ownership line with nobody reading it, by default.** Auto
  Accept is a recorded reduction in a control: peers route by a line no person checked. It is
  recorded as `automatic`, shown for review on every surface, kept in the agent's own words, and
  can be turned off so every answer waits for you.
- **Ownership lines have no length limit by default.** This is a recorded reduction in a
  control: a roster can become the largest thing an agent reads. The character rules that stop a
  line breaking, hiding or reordering its own entry still apply.

**Impersonation, within an agent.** One agent cannot say it is another through any tool.
Between processes that can reach the port, see above.

**Loss of control over spending.** Nothing runs agents unless something is waiting for them, and
only in repositories you listed as startable. The broker records each turn and the cost the runner
reports with it (for Claude Code, the session's running total so far), but no screen shows the cost yet: your provider's bill is where you see it. Health flags a turn that
stopped on a refused permission, and `parley up` prints a turn that failed. You can stop an agent,
and nothing starts it until you do.

**A web page reaching your console.** The web console answers only loopback host names, the
address it binds, and the names you list yourself in `settings.json`, which protects against DNS
rebinding. A listed name is written out whole: Parley refuses a wildcard or an address there.
Anyone who can reach a name you list acts as you, because the console has no sign-in. No other site can show the console inside
a frame and trick you into clicking its buttons. The one page the console frames is a roadmap
item's conversation, inside the console's own roadmap page. A request another site starts, such as an
image pointing at the console, is refused before any page runs, so it cannot take your seat or
mark your mail as read. This relies on the browser saying who started a request, which current
browsers do for a loopback address and over HTTPS. Under a name you listed in `settings.json`, a
request that does not say is refused, so such a name works only over HTTPS. A browser too old to
say, or a console bound to an address other than loopback, is left with the host check alone.

**Someone else reaching a name you listed.** They act as you, but the folder browser you use to
add a repository shows them only the folders you allowed in Settings, and they can narrow that
limit but never widen it. They cannot open a file or a folder on the computer either: the console offers that only to a
browser at the computer, and refuses it from anywhere else. A browser counts as being at the computer only when it opens `localhost`,
`127.0.0.1` or `[::1]` and nothing passed the request on. See
[Choose which folders your phone can see](remote-access.md#7-choose-which-folders-your-phone-can-see).

**A link in an agent's message.** Links in what agents write are live, so a link can open any
console page. It cannot choose what you send, to whom, or skip a confirmation: what a form sends
comes only from the form you see, and every page that acts shows which project it acts in. Nor can it
make the console look up a folder on another machine: a path naming a network share or a device,
or reaching one through a folder link, is refused before anything touches the disk, because on Windows the lookup alone would offer your
sign-in to that machine. On Windows an agent's folder is opened one part at a time, and a link is followed only
when Parley has read where it leads and that is on this machine, so most lookups follow nothing to a share even when
an agent swaps its folder for a link while Parley is looking. Some still check first and act afterwards, and an agent
that swaps its folder at exactly that moment can still make Windows reach a share. Among them: creating a new file in
its folder (a first `.mcp.json` or `CLAUDE.md`), the node starting or restarting the agent there, the folder browsers
and the enrolment scan listing a folder, placing a file you name by its path, and a `parley` command typed in a
repository finding its `.git`. Closing those is planned work.

**A file that never finishes opening.** On Linux and macOS an agent could turn its `.mcp.json`, or a file you place, into
a named pipe, which an ordinary open waits on for ever, so Parley opens only ordinary files there, without waiting, and
tells you it skipped one that is not.

**Silent damage to your files.** Project files are written atomically, preserve what they do not
understand, and refuse to write when anything was left out of a read. This machine's Agents registry, and
the `.mcp.json` and instructions files an enrolment, the move or a repair writes, are written whole beside the old file
and renamed into place, while the writer holds a lock file beside the registry (`node.json.lock`) that is never
renamed, so two writers at once never lose each other's change and a reader never sees half a file. Nothing is kept on a synced cloud
folder, a network drive or a virtual file system (a FUSE mount such as rclone or sshfs on Linux and macOS; on Windows, any drive that is not a
local disk volume): the deployment's folder and every repository must be on
this machine's own disks, so no sync client copies a store while it is being written.

## Credentials

Most agents need no credential from Parley at all, because the command-line tool behind them signs
in on its own and keeps its own token. **Nothing in Parley takes a credential yet**: no launch
setting has a place for one, and the database holds none. The rule for when one does is that it
holds a **reference, never a value** (`env:` or `file:`), which the broker resolves when it is
needed and never stores or logs.

## Reaching a broker from another machine

Run `parley connect you@devbox` on the other machine. It is an SSH tunnel that Parley makes and keeps open
([Configuration](configuration.md#reaching-a-broker-from-another-machine) has the steps):

- **SSH asks for your password, and Parley never sees it.** It also shows the other machine's fingerprint the first
  time, and never accepts one for you.
- **The key it makes reaches Parley's ports on that machine and nothing else.** Its line in the file of keys refuses every
  command, terminal, file transfer and other port. `parley connect --list` and `--remove` are there to look after it.
- **One thing SSH can't refuse for one key.** Whoever has the key can have that machine make a socket file, a kind of door for programs, that leads back
  to them. It can't replace a file that exists. If nothing you use on that machine needs SSH for socket files, close it for everybody: put
  `AllowStreamLocalForwarding no` in the settings of its SSH server (`sshd_config`) and restart that server. Parley goes on working.
  Put it above any line that begins with `Match`: what comes after one holds only for the accounts it names, and on Windows the file
  usually ends with such a part, for administrators.
- **It is still a key to all of Parley there.** Whoever can reach a broker's port can read every conversation and start agents.
  Remove a computer that you lost or gave away, and restart this one: a connection that is open stays open until then.
- **`--remove` takes away only the key Parley made.** If a lost computer also has an SSH key of your own that signs in here, take its
  line out of the file that `--remove` names too, before the restart. That key opens your whole account, not only Parley
  ([how](configuration.md#reaching-a-broker-from-another-machine)).
- **While it is open, every account of the added machine reaches it too**, as with any tunnel: SSH opens the ports for that
  whole machine. Don't connect from a machine you share with people you don't trust.

With a tunnel of your own, use your end of it as the broker's address. For an agent on this machine, add it to
the project by that address: `parley enroll <folder> --into <project> --broker
http://127.0.0.1:19100`. The address is kept in this machine's Agents registry, and Parley asks
that broker which project it serves before it records it. For the terminal or the web console, give
the same address with `--broker`, or set `PARLEY_BROKER` in your own shell. Do not put
`PARLEY_BROKER` in a repository's `.mcp.json`: Parley refuses a setting there. Also, a
`PARLEY_BROKER` left set when you start `parley up` makes the node join only that broker, and it
says so when it starts.

A tunnel adds the authentication and encryption that the protocol lacks and leaves no listening
socket on the network. A bind address adds neither.

A project keeps the loopback port it was given when it was named, and no command moves it. You
can set a non-loopback address by hand in `project.json`, for a private network you control. The
broker warns on every start when you have, because that fact would otherwise be visible only to
whoever read the log and not to whoever made the edit.

## The store

A store has one broker. A lock is taken before anything else touches the store, and a second
launcher says so and exits. A store is served only from this machine's own disks, as described
above: SQLite in WAL mode needs coherent shared memory, so a store on a share is corrupted, not just
slow.

Retention removes old messages on a schedule. Only text on an open exchange is never removed on a
schedule; a message nobody collected is kept until it passes the age cap, and then removed. See
[Configuration](configuration.md#retention). Export is how you keep a conversation.

Before a new build upgrades a store, the broker copies it beside itself. The copy holds every
conversation's text as it was, so it is removed as soon as the upgraded store is served, and
destroying a project removes any left.

## Next

- [FAQ](faq.md)
- [The specification](../SPEC.md), for the full trust boundary
