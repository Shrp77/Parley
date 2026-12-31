# Plan 082: `parley connect`

Spec: [spec.md](spec.md).

## Decisions

**D1. devbox does its own part.** `connect` runs one command there, `ssh you@devbox parley connect --accept`, with the open half of the key and
the name of this computer on its input. Parley on devbox writes the key and answers with one line of JSON: version, protocol, computer name, projects with ports.
So there is no command written for `cmd` or `sh`, and one password covers both the key and the list. `parley` may not be found in a session
that is not a sign-in one, so the known place of .NET's tools is tried next, by one command each system can run.

**D2. The key can only reach Parley.** Its line on devbox is

    restrict,port-forwarding,permitopen="127.0.0.1:19100",permitopen="127.0.0.1:19101",permitlisten="127.0.0.1:1",command="exit" ecdsa-sha2-nistp384 ... parley:laptop

`restrict` alone still lets a command run, so a fixed one takes its place. A project made later has a port that is not on the line: `connect`
run again adds it, and asks for the password again. Said by `enroll` when it finds a project missing.
`port-forwarding` alone also lets the key open a port on devbox that leads back to laptop, so `permitlisten` allows only port 1, which on Linux only an administrator may open. Nothing on a key's line refuses a socket file that leads back (review, OpenSSH 8.0 to 10.0); `AllowStreamLocalForwarding no` on the server does.
Tried on 2026-12-29 with OpenSSH 10.0 on Debian: Parley's port answered; a command, a terminal, a file transfer, another port, `localhost` in place of the
number, a socket file, a SOCKS proxy and a port that leads back did not. Windows' own server is tried by the `connect over SSH` job of each pull request.

**D3. The node keeps it open, not another entry.** `connections.json` beside the node's registry holds, for each connection: computer, address, account,
and for each project its port there and here. The machine's node, which starts at sign-in already, runs one `ssh -N` for each and starts it again when it ends. A tunnel
of its own per system (a task, a unit, an agent) would be three things to install and to explain, and could be there without the node.
`serve --with-node` runs the same loop, for a computer with a broker of its own.

**D4. A port here is free, not the same.** The port of devbox is taken when it is free here, no agent was told of it for a project, and it is one of the
256 Parley gives its own projects (19100 to 19355); otherwise another, of laptop's choosing. Else whoever has devbox would choose what answers at an address of laptop. It is written down and kept, since
an agent's inclusion holds the address.

**D5. `enroll --into`** asks this machine's projects first, then the connections. The address goes into the registry as it does today with `--broker`, which stays.

**D6. The file of keys on devbox** is `~/.ssh/authorized_keys`, and for an administrator on Windows `administrators_authorized_keys` in ProgramData, with only
administrators and the system allowed to change it. Parley's line ends with `parley:` and the computer's name. Written whole to a new file and moved, under a lock,
keeping every other line byte for byte.

**D7. What is checked.** Account and computer: letters, digits, dot, hyphen, underscore, and a domain before the account; never a hyphen first, because SSH would take it for an option.
The answer: at most 64 KB, one JSON line after whatever a sign-in prints, names that are project names, ports from 1024 to 65535, at most 100. The key given to `--accept`: one line,
`ecdsa-sha2-nistp384`, its base64 exact, nothing else. The key was `ssh-ed25519` until 0.90.1: NIST disallows it after 2027, and SSH's post-quantum keys (OpenSSH 10.6) are too new to count on.

**D8. SSH is the system's own `ssh`**, started with an argument list and never through a shell. Its own questions, the fingerprint and the password, go straight to the person's terminal. The node's
runs with `BatchMode=yes`, `ExitOnForwardFailure=yes`, `ServerAliveInterval=15`, only that key, and no configuration of the person's that could add a port.

**D9. Version** 0.88.0. The wire does not change.

## Phases

- **A. Prove it** (T001): two containers and a Windows client, by hand, before anything is built on it.
- **B. devbox's part**: `--accept`, `--list`, `--remove`.
- **C. laptop's part**: `connect`, `connections.json`, the node's loop, `enroll`.
- **D. Words and guides**, then the page's two steps are drawn again.

## Risks

- **Windows as devbox** is tried with an administrator's account on a hosted Windows runner; the person's own computer is not changed for it.
- An SSH process that outlives the node would hold the port. The node's own end ends it; one left by a node that was ended by force is noted beside the key and ended at the next start.
- A laptop that sleeps: the keep-alive ends a dead connection after about a minute (58 to 59 seconds measured; with OpenSSH 8.2 and busy agents up to three).
