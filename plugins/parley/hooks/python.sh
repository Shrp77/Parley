#!/bin/sh
# Runs one of the hooks beside this file with a Python that is not the Microsoft Store's.
#
# Windows puts `python` and `python3` in a WindowsApps folder. Every start through one of those has the Windows service AppXSvc
# look for an update, and the service keeps some memory each time. These hooks run after every round of tool calls, in every
# session: on one machine the service reached 19.5 GB. So a Python is looked for by path, and one in WindowsApps is never started.
#
# Only what the shell does itself is used until Python starts, because this runs often.

hook="${0%/*}/$1"

run() {
    case "$1" in
        *[Ww][Ii][Nn][Dd][Oo][Ww][Ss][Aa][Pp][Pp][Ss]*) store=yes ;;
        *) [ -f "$1" ] && [ -x "$1" ] && exec "$1" "$hook" ;;
    esac
}

store=
saved="$IFS"
IFS=:
set -f
set -- $PATH
set +f
IFS="$saved"

# Both names: Windows installs `python`, and most Linux and macOS machines have only `python3`, or a `python` that is Python 2.
for name in python3 python; do
    for folder in "$@"; do
        if [ -x "$folder/$name" ]; then
            run "$folder/$name"
        fi
    done
done

# Installed on Windows, and not on the PATH: python.org's installer, then the runtimes of the Python install manager.
if [ -n "$LOCALAPPDATA" ]; then
    for found in "$LOCALAPPDATA"/Programs/Python/Python3*/python.exe "$LOCALAPPDATA"/Python/pythoncore-3*/python.exe; do
        run "$found"
    done
fi

# None at all is silent, as the hooks are about every error. One that is passed over is not: the person has a Python, and would
# not know why nothing arrives. Said once, as a session starts.
if [ -n "$store" ]; then
    case "$(cat)" in
        *'"SessionStart"'*)
            echo "Parley cannot check for waiting messages here: the only Python on this machine is the Microsoft Store's, which Parley does not start because every start makes a Windows service keep more memory. Tell the person that installing Python from python.org fixes it. Until then, call parley_inbox yourself."
            ;;
    esac
fi

exit 0
