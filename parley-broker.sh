#!/usr/bin/env bash
#
# Starts, stops or restarts this machine's Parley broker, or the agents it looks after, and says how they are.
#
# The counterpart of `parley-broker.ps1`, and the same as `parley broker ...` and `parley agents ...`, which do the
# work and can be typed from any folder.
#
# The broker. It acts on the one the `parley-broker` logon entry runs; one somebody started by hand is left alone.
#
#   ./parley-broker.sh --start              start the broker
#   ./parley-broker.sh --stop [--safe]      stop it, and the web console with it; it still starts at the next logon
#   ./parley-broker.sh --restart [--safe]   stop it and start it again
#   ./parley-broker.sh --status             whether it runs, its version, which projects answer, who is in a turn
#   ./parley-broker.sh --log [--lines <n>]  the last lines of its log, 40 unless you say
#
# Without --safe, a stop or restart of the broker names who is working and asks first, since they would be cut off.
# --safe freezes every agent so that no new work starts it, waits for each turn under way to end, and only then
# stops the broker. The next start unfreezes them. Ctrl+C while it waits leaves the broker running and unfreezes
# them at once.
#
# Agents. Name them after the choice, or say --all; the broker is left running. A stop or a restart waits
# for the turn under way, up to 20 minutes.
#
#   ./parley-broker.sh --list                          every agent, what it is doing, and what waits on it
#   ./parley-broker.sh --restart orders billing        the same for --start, --stop, --freeze and --unfreeze
set -euo pipefail

action=""
safe=""
agents=""
lines=""
rest=()

say_usage() {
    echo "Say what to do: --start, --stop [--safe], --restart [--safe], --status or --log [--lines <count>] for the broker;" >&2
    echo "--list, or --start, --stop, --restart, --freeze or --unfreeze with agent names or --all, for agents." >&2
    exit 64
}

while [ $# -gt 0 ]; do
    case "$1" in
        --start|--stop|--restart|--freeze|--unfreeze|--list|--status|--log)
            [ -z "$action" ] || say_usage
            action="${1#--}"
            ;;
        --safe) safe="yes" ;;
        --lines)
            [ $# -ge 2 ] || say_usage
            lines="yes"
            rest+=("--lines" "$2")
            shift
            ;;
        --all) agents="yes"; rest+=("--all") ;;
        -*) say_usage ;;
        *) agents="yes"; rest+=("$1") ;;
    esac
    shift
done

[ -n "$action" ] || say_usage
[ -z "$lines" ] || [ "$action" = "log" ] || say_usage

case "$action" in
    freeze|unfreeze) agents="yes" ;;
    list|status|log) [ -z "$agents" ] || say_usage ;;
esac

if [ -n "$safe" ]; then
    case "$action" in
        stop|restart) ;;
        *) say_usage ;;
    esac

    if [ -n "$agents" ]; then
        echo "--safe is only for the broker. Stopping or restarting an agent already waits for its turn, up to 20 minutes: leave out --safe." >&2
        exit 64
    fi

    rest+=("--safe")
fi

if ! command -v parley >/dev/null 2>&1; then
    echo "The parley tool is not installed, or not on PATH. Run install.sh first." >&2
    exit 69
fi

[ "$action" != "list" ] || agents="yes"

# An empty list is written this way because the bash macOS ships calls it unset.
if [ -n "$agents" ]; then
    exec parley agents "$action" ${rest[@]+"${rest[@]}"}
fi

exec parley broker "$action" ${rest[@]+"${rest[@]}"}
