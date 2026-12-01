---
description: Open named files from Parley's file location to read, in place or as a checked copy read through the broker.
disable-model-invocation: true
---

# Open files from Parley's file location

Takes one or more file names. Each opens to read in the application this machine has registered for it: in place in
the file location on the broker's machine, or as a checked copy anywhere else. A placed file is never changed: a correction is a new file, placed under a new name with
`/parley:files-place`. Bytes saved over a placed file make every later fetch of it refused.

Pass the names and any `--conversation <id>` or `--project <name>` the person gave. Run it from this repository: when the person named no project, `parley` takes the one this machine includes this repository in. If it is in more than one here, the command refuses and lists them; ask the person which, and run it again with `--project <name>`. Never read `.mcp.json` for a project: it names none. Then run:

```
parley files open $ARGUMENTS
```

Show the person what it says. On the machine running the project's broker it opens each file where it is. Anywhere else
it reads the file through the broker, checks it against its hash, and opens a copy kept in the person's own folder. If a
name is in more than one conversation it says which; ask the person which one they mean and use `--conversation`.

Only `.md`, `.txt` and image files are ever opened. **Do not read the file's contents into this conversation yourself**: opening
it is for the person, to read.
