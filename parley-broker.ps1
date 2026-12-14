<#
.SYNOPSIS
    Starts, stops or restarts this machine's Parley broker.

.DESCRIPTION
    The same as `parley broker start`, `parley broker stop` and `parley broker restart`, which do the work and
    can be typed from any folder.

    It acts on the broker the `parley-broker` logon entry runs. A broker somebody started by hand is left alone.

.PARAMETER Start
    Start the broker.

.PARAMETER Stop
    Stop the broker, and the web console with it. It still starts when you next log in.

.PARAMETER Restart
    Stop the broker and start it again.

.PARAMETER Safe
    With -Stop or -Restart: freeze every agent so that no new work starts it, wait for each turn under way to
    end, and only then stop the broker. The next start of the broker unfreezes them. Ctrl+C while it waits
    leaves the broker running and unfreezes them at once. An agent here working for a project on another broker
    is asked to stop instead of frozen.

.EXAMPLE
    .\parley-broker.ps1 -Restart -Safe
#>
[CmdletBinding(DefaultParameterSetName = 'None')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Start')] [switch] $Start,
    [Parameter(Mandatory, ParameterSetName = 'Stop')] [switch] $Stop,
    [Parameter(Mandatory, ParameterSetName = 'Restart')] [switch] $Restart,
    [Parameter(ParameterSetName = 'Stop')]
    [Parameter(ParameterSetName = 'Restart')]
    [switch] $Safe
)

$ErrorActionPreference = 'Stop'

$action = $PSCmdlet.ParameterSetName.ToLowerInvariant()

if ($action -eq 'none') {
    Write-Host 'Say what to do: -Start, -Stop [-Safe] or -Restart [-Safe].'
    exit 64
}

$tool = Get-Command parley -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1

if (-not $tool) {
    Write-Host 'The parley tool is not installed, or not on PATH. Run install.ps1 first.'
    exit 69
}

$arguments = @('broker', $action)

if ($Safe) { $arguments += '--safe' }

# Not piped or captured: PowerShell ends a piped program at Ctrl+C, and this one has agents to unfreeze first.
& $tool.Source @arguments
exit $LASTEXITCODE
