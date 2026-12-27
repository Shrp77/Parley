<#
.SYNOPSIS
    Starts, stops or restarts this machine's Parley broker, or the agents it looks after, and says how they are.

.DESCRIPTION
    The same as `parley broker ...` and `parley agents ...`, which do the work and can be typed from any folder.

    With no agent named, -Start, -Stop and -Restart act on the broker the `parley-broker` logon entry runs. A broker
    somebody started by hand is left alone. With agents named, or -All, they act on those agents and leave the broker
    running.

.PARAMETER Start
    Start the broker, or the agents named.

.PARAMETER Stop
    Stop the broker, and the web console with it. It still starts when you next log in. Or stop the agents named.
    Without -Safe, stopping or restarting the broker names who is working and asks first, since they would be cut off.

.PARAMETER Restart
    Stop the broker and start it again, or the agents named.

.PARAMETER Freeze
    Freeze the agents named: each finishes its turn, stops, and is not started by new work until you unfreeze it or
    the broker next starts.

.PARAMETER Unfreeze
    Unfreeze the agents named.

.PARAMETER Agent
    The agents to act on, separated by commas: a role, or role@machine where two agents share the role.

.PARAMETER All
    Every agent, in place of names.

.PARAMETER Safe
    With -Stop or -Restart of the broker: freeze every agent so that no new work starts it, wait for each turn under
    way to end, and only then stop the broker. The next start of the broker unfreezes them. Ctrl+C while it waits
    leaves the broker running and unfreezes them at once. Not taken with names: stopping or restarting an agent already
    waits for its turn, up to 20 minutes.

.PARAMETER List
    List every agent, what it is doing, and how many exchanges wait on its next word.

.PARAMETER Status
    Say whether the broker runs, its version, which projects answer, and who is in a turn.

.PARAMETER Log
    Show the last lines of the broker's log.

.PARAMETER Lines
    With -Log: how many lines. 40 unless you say.

.EXAMPLE
    .\parley-broker.ps1 -Restart -Safe

.EXAMPLE
    .\parley-broker.ps1 -Restart orders, billing
#>
[CmdletBinding(DefaultParameterSetName = 'None')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Start')] [switch] $Start,
    [Parameter(Mandatory, ParameterSetName = 'Stop')] [switch] $Stop,
    [Parameter(Mandatory, ParameterSetName = 'Restart')] [switch] $Restart,
    [Parameter(Mandatory, ParameterSetName = 'Freeze')] [switch] $Freeze,
    [Parameter(Mandatory, ParameterSetName = 'Unfreeze')] [switch] $Unfreeze,
    [Parameter(Mandatory, ParameterSetName = 'List')] [switch] $List,
    [Parameter(Mandatory, ParameterSetName = 'Status')] [switch] $Status,
    [Parameter(Mandatory, ParameterSetName = 'Log')] [switch] $Log,

    [Parameter(Position = 0, ParameterSetName = 'Start')]
    [Parameter(Position = 0, ParameterSetName = 'Stop')]
    [Parameter(Position = 0, ParameterSetName = 'Restart')]
    [Parameter(Position = 0, ParameterSetName = 'Freeze')]
    [Parameter(Position = 0, ParameterSetName = 'Unfreeze')]
    [string[]] $Agent = @(),

    [Parameter(ParameterSetName = 'Start')]
    [Parameter(ParameterSetName = 'Stop')]
    [Parameter(ParameterSetName = 'Restart')]
    [Parameter(ParameterSetName = 'Freeze')]
    [Parameter(ParameterSetName = 'Unfreeze')]
    [switch] $All,

    [Parameter(ParameterSetName = 'Stop')]
    [Parameter(ParameterSetName = 'Restart')]
    [switch] $Safe,

    [Parameter(ParameterSetName = 'Log')]
    [int] $Lines = 0
)

$ErrorActionPreference = 'Stop'

$action = $PSCmdlet.ParameterSetName.ToLowerInvariant()

if ($action -eq 'none') {
    Write-Host 'Say what to do: -Start, -Stop [-Safe], -Restart [-Safe], -Status or -Log [-Lines <count>] for the broker;'
    Write-Host '-List, or -Start, -Stop, -Restart, -Freeze or -Unfreeze with agent names or -All, for agents.'
    exit 64
}

# Asked for by being given at all: -Agent $null or an empty list must not turn into the broker.
$agents = $PSBoundParameters.ContainsKey('Agent') -or $PSBoundParameters.ContainsKey('All') -or $action -in 'freeze', 'unfreeze'

if ($agents -and $Safe) {
    Write-Host '-Safe is only for the broker. Stopping or restarting an agent already waits for its turn, up to 20 minutes: leave out -Safe.'
    exit 64
}

$tool = Get-Command parley -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1

if (-not $tool) {
    Write-Host 'The parley tool is not installed, or not on PATH. Run install.ps1 first.'
    exit 69
}

if ($action -eq 'list') {
    $arguments = @('agents', 'list')
}
elseif ($agents) {
    $arguments = @('agents', $action) + @($Agent | Where-Object { $_ })

    if ($All) { $arguments += '--all' }
}
else {
    $arguments = @('broker', $action)

    if ($Safe) { $arguments += '--safe' }
    if ($PSBoundParameters.ContainsKey('Lines')) { $arguments += '--lines', "$Lines" }
}

# Not piped or captured: PowerShell ends a piped program at Ctrl+C, and this one has agents to unfreeze first.
& $tool.Source @arguments
exit $LASTEXITCODE
