#!/usr/bin/env bash
#
# Starts, stops or restarts this machine's Parley broker.
#
# The counterpart of `parley-broker.ps1`, and the same as `parley broker start`, `stop` and `restart`, which do
# the work and can be typed from any folder. It acts on the broker the `parley-broker` logon entry runs. A broker
# somebody started by hand is left alone.
#
#   ./parley-broker.sh --start              start the broker
#   ./parley-broker.sh --stop [--safe]      stop it, and the web console with it; it still starts at the next logon
#   ./parley-broker.sh --restart [--safe]   stop it and start it again
#
# --safe freezes every agent so that no new work starts it, waits for each turn under way to end, and only then
# stops the broker. The next start unfreezes them. Ctrl+C while it waits leaves the broker running and unfreezes
# them at once. An agent here working for a project on another broker is asked to stop instead of frozen.
set -euo pipefail

action=""
safe=""

say_usage() {
    echo "Say what to do: --start, --stop [--safe] or --restart [--safe]." >&2
    exit 64
}

while [ $# -gt 0 ]; do
    case "$1" in
        --start|--stop|--restart)
            [ -z "$action" ] || say_usage
            action="${1#--}"
            ;;
        --safe) safe="--safe" ;;
        *) say_usage ;;
    esac
    shift
done

[ -n "$action" ] || say_usage

if ! command -v parley >/dev/null 2>&1; then
    echo "The parley tool is not installed, or not on PATH. Run install.sh first." >&2
    exit 69
fi

exec parley broker "$action" ${safe:+"$safe"}
