# Implementation Plan 083: Add a computer

**Spec**: [spec.md](spec.md) | **Date**: 2026-12-29 | **Version**: 0.89.0, protocol unchanged

## Summary

One Razor page, `/Computers/Add`, with every step a GET. What a step says is data: `StepWords` gives parts made of paragraphs, commands and
checks, which the page draws and `StepsFile` writes as text, so the two differ only
where a text can ask nothing. Beside `Parley.Web`, `ConnectWords` and the sign-in entry change in `Parley.Setup`. No wire, store or broker change.

## Design

- **D1 `AddChoices`** reads the address once and checks each field. It gives the step to show, the reason when that is not the one asked
  for, and the address of any other step. Nothing else reads the query.
- **D2 `StepWords`** gives the parts of steps 3 to 7 for the choices and this computer. Its text marks **bold**, `code` and links itself. Values
  from outside cannot hold those marks, because D1 does not take them.
- **D3 `AntigravityRules`** holds the tools, the check of *Something else*, the pattern and the lines. Commands on Windows only.
- **D4 `ThisComputer`** says the name, the account, the system and whether SSH answers here. A test puts another in its place. It dials
  `127.0.0.1:22` and nothing else, and on Windows also looks whether the service `sshd` is there.
- **D5 `NewComputers`** reads the registry of every project: computers with an agent that Parley can start or that runs. The ones
  in `had` are left out. `away` and `missed` name those it knew and did not reach at step 1, and the projects that did not answer: a computer of
  theirs is asked about, and never called the new one.
- **D6 `ConnectWords`**, in `Parley.Setup`, holds the sentences of `parley connect` that both the command and the page say.
- **D7** Two parts of the page look again every 5 seconds and are changed in place: SSH in step 3, the arrival in step 7. After two minutes
  the page asks for the same address with `late=1`.
- **D8** On Linux and macOS `parley autostart install` writes the terminal's `PATH` and `DOTNET_ROOT` into the entry, with `~/.local/bin` and `~/.dotnet/tools`.

## Differences from the drawings

- *Since 11:31 AM* and *runs on Antigravity* are not said: the broker keeps neither for this.
- An agent that never registered because Antigravity's settings can't be used is not known to the broker. `parley enroll` says it in the terminal.
- *Start orders again* posts to the console's own start, which starts it at once. Where its process still runs, *Restart orders* opens the console's own question instead.
- Step 4 has a part that was not drawn: *Say what Claude Code may do by itself*. Started by Parley (`claude -p`) it refuses every tool with no rule, `parley_inbox` too. The card names the same cause.
- For a Mac and Linux no command rule is drawn (the notes ask for that until one was tried).
- The lines for the settings file wait until the folder is given, so that nobody pastes an example.

## Constitution Check

The protocol does not change. No agent operation is added. No network bind: SSH is the person's to turn on, and the page says what it opens.
Credentials: none is asked for, held or shown. The approved mockups are `465-7` to `465-23`. Pass.
