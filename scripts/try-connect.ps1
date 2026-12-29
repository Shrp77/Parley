<#
.SYNOPSIS
Tries `parley connect` against this computer's own SSH server, as the two computers of specs/082-connect.

.DESCRIPTION
For a machine that is thrown away, such as a hosted runner: it turns SSH on, makes a key that signs in to this account, installs
Parley in the account's folder of .NET tools and makes a project. It refuses to run anywhere else.

devbox is this account. laptop is the same account with a folder of its own and another name, so each step goes through SSH.
#>
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'This turns the SSH server on and lets a key sign in. It runs on a hosted runner and nowhere else.'
}

$failed = @()
function Check([string]$what, [bool]$holds, $said = '') {
    if ($holds) { "  ok    $what" } else { "  WRONG $what"; if ($said) { ($said | Out-String).Trim() -replace '(?m)^', '        ' }; $script:failed += $what }
}
function Until([scriptblock]$holds, [int]$seconds = 30) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { if (& $holds) { return $true }; Start-Sleep -Milliseconds 300 }
    $false
}
# A broker sends its settings as soon as HTTP/2 is begun. A port that leads nowhere is closed instead.
function Answers([int]$port) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $client.Connect('127.0.0.1', $port)
        $client.ReceiveTimeout = 2000
        $hello = [byte[]][Text.Encoding]::ASCII.GetBytes("PRI * HTTP/2.0`r`n`r`nSM`r`n`r`n") + [byte[]](0, 0, 0, 4, 0, 0, 0, 0, 0)
        $client.GetStream().Write($hello, 0, $hello.Length)
        $client.GetStream().Read([byte[]]::new(9), 0, 9) -eq 9
    } catch { $false } finally { $client.Dispose() }
}
function Tunnels { @(Get-Process ssh -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -like '*ServerAliveInterval*' }) }

$ssh = Join-Path $HOME '.ssh'
$me = if ($IsWindows) { $env:USERNAME } else { (id -un) }
$account = "$me@localhost"

'== SSH is turned on, and a key of this account signs in'
New-Item -ItemType Directory -Force $ssh | Out-Null
if (-not (Test-Path "$ssh/id_ed25519")) { ssh-keygen -q -t ed25519 -N '' -f "$ssh/id_ed25519" }
if ($IsWindows) {
    if (-not (Get-Service sshd -ErrorAction SilentlyContinue)) { Add-WindowsCapability -Online -Name 'OpenSSH.Server~~~~0.0.1.0' | Out-Null }
    Start-Service sshd
    $keys = "$env:ProgramData\ssh\administrators_authorized_keys"
    Get-Content "$ssh/id_ed25519.pub" | Add-Content $keys
    icacls $keys /inheritance:r /grant '*S-1-5-32-544:F' /grant '*S-1-5-18:F' | Out-Null
} else {
    if (-not (Test-Path /usr/sbin/sshd)) { sudo apt-get update -qq; sudo apt-get install -y -qq openssh-server }
    sudo mkdir -p /run/sshd; sudo ssh-keygen -A | Out-Null; sudo systemctl start ssh
    $keys = "$ssh/authorized_keys"
    Get-Content "$ssh/id_ed25519.pub" | Add-Content $keys
    chmod go-w $HOME; chmod 700 $ssh; chmod 600 $keys
}
$null = Until { (ssh-keyscan localhost 2>$null) }
ssh-keyscan localhost 2>$null | Add-Content "$ssh/known_hosts"
Check 'this account signs in' ((ssh -o BatchMode=yes $account 'echo SIGNED-IN' 2>&1 | Out-String) -match 'SIGNED-IN')

'== Parley is installed, with two projects'
$tools = Join-Path $HOME '.dotnet/tools'
dotnet publish src/Parley.Cli --configuration $Configuration --output $tools --verbosity quiet --nologo
if ($LASTEXITCODE -ne 0) { throw 'It did not build.' }
$parley = Join-Path $tools ($IsWindows ? 'parley.exe' : 'parley')
$root = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Parley'
foreach ($project in @{ storefront = 19100; catalogue = 19101 }.GetEnumerator()) {
    $folder = New-Item -ItemType Directory -Force (Join-Path $root "projects/$($project.Key)")
    "{`"endpoint`":`"http://127.0.0.1:$($project.Value)`"}" | Set-Content (Join-Path $folder 'project.json')
}
$temp = New-Item -ItemType Directory -Force (Join-Path ([IO.Path]::GetTempPath()) "parley-try-$PID")
$broker = Start-Process $parley 'serve' -PassThru -RedirectStandardOutput "$temp/broker.log" -RedirectStandardError "$temp/broker.err"
Check 'the broker answers' (Until { (Answers 19100) -and (Answers 19101) }) (Get-Content "$temp/broker.log", "$temp/broker.err")

# From here on this shell is laptop. SSH hands nothing of it to devbox.
$laptop = New-Item -ItemType Directory -Force "$temp/laptop"
$env:PARLEY_MACHINE = 'laptop'
$env:PARLEY_CONFIG = $laptop
$env:PARLEY_NODE_CONFIG = Join-Path $laptop 'node.json'
function Ports { (Get-Content "$laptop/connections.json" -Raw | ConvertFrom-Json)[0].projects.here }

'== It connects'
$said = & $parley connect $account 2>&1; $code = $LASTEXITCODE
Check 'it says so' ($code -eq 0 -and "$said" -match 'Connected to ') $said
if ($code -ne 0) { exit 1 }
Check 'the ports of the broker here are not taken for it' (-not (Ports | Where-Object { $_ -in 19100, 19101 }))
Check 'there is one line of Parley among the keys' (@(Get-Content $keys | Where-Object { $_ -match 'parley:laptop' }).Count -eq 1)
Check 'the line that was there still is' ((Get-Content $keys -Raw).Contains((Get-Content "$ssh/id_ed25519.pub" -Raw).Trim()))
Check 'no connection is left open by it' ((Tunnels).Count -eq 0)

'== It stays connected'
function Node { Start-Process $parley 'up', '--keep-trying' -PassThru -RedirectStandardOutput "$temp/node-$([guid]::NewGuid().ToString('N')).log" }
function Open { -not (Ports | Where-Object { -not (Answers $_) }) }
$node = Node
Check 'the node opens it' (Until { Open }) (Get-Content "$temp/node-*.log")
Tunnels | Stop-Process -Force
Check 'it is opened again after SSH ends' (Until { Open }) (Get-Content "$temp/node-*.log")
$node | Stop-Process -Force; Start-Sleep 1
$node = Node
Check 'it is opened after the node was ended by force' (Until { (Open) -and (Tunnels).Count -eq 1 }) (Get-Content "$temp/node-*.log")
$said = & $parley connect $account 2>&1
Check 'connecting again beside the node changes nothing' ($LASTEXITCODE -eq 0 -and "$said" -match 'keeps this open' -and @(Get-Content $keys | Where-Object { $_ -match 'parley:laptop' }).Count -eq 1) $said

'== The key does nothing else'
$key = Join-Path $laptop 'keys/parley-localhost'
$only = '-F', 'none', '-i', $key, '-o', 'IdentitiesOnly=yes', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5'
$said = '' | ssh @only $account 'echo RAN' 2>&1 | Out-String
Check 'no command' ($said -notmatch 'RAN') $said
$other = [System.Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $other.Start()
$there = $other.LocalEndpoint.Port
$tunnel = Start-Process ssh ($only + @('-N', '-L', "127.0.0.1:28111:127.0.0.1:$there", $account)) -PassThru -RedirectStandardError "$temp/other.err"
Start-Sleep 3
try { $probe = [System.Net.Sockets.TcpClient]::new('127.0.0.1', 28111); Start-Sleep 1; $probe.Dispose() } catch { }
Check 'no other port' (-not $other.Pending())
$tunnel | Stop-Process -Force -ErrorAction SilentlyContinue; $other.Stop()
$back = Start-Process ssh ($only + @('-N', '-o', 'ExitOnForwardFailure=yes', '-R', '28112:127.0.0.1:19100', $account)) -PassThru -RedirectStandardError "$temp/back.err"
Check 'no way back' ($back.WaitForExit(8000) -and $back.ExitCode -ne 0) (Get-Content "$temp/back.err")
if (-not $back.HasExited) { $back | Stop-Process -Force }

'== It says what is wrong'
$said = & $parley connect "$me@no-such-computer.invalid" 2>&1
Check 'a name nobody has' ("$said" -match 'No computer called') $said
$said = & $parley connect "$me@127.0.0.1" 2>&1
Check 'a fingerprint nobody accepted' ($LASTEXITCODE -ne 0) $said

'== It is taken back'
Remove-Item Env:PARLEY_MACHINE, Env:PARLEY_CONFIG, Env:PARLEY_NODE_CONFIG
$said = & $parley connect --list 2>&1
Check 'devbox says who has access' ("$said" -match 'laptop, since .*catalogue, storefront') $said
$said = & $parley connect --remove laptop 2>&1
Check 'devbox takes it back' ($LASTEXITCODE -eq 0 -and -not (Get-Content $keys -Raw).Contains('parley:laptop')) $said
$said = '' | ssh @only -N $account 2>&1 | Out-String
Check 'the key no longer signs in' ($LASTEXITCODE -eq 255 -and $said -match 'Permission denied') $said
Check 'this account still does' ((ssh -o BatchMode=yes $account 'echo SIGNED-IN' 2>&1 | Out-String) -match 'SIGNED-IN')

$node, $broker | Stop-Process -Force -ErrorAction SilentlyContinue
Tunnels | Stop-Process -Force

if ($failed) { "`n$($failed.Count) wrong: $($failed -join '; ')"; exit 1 }
"`nAll of it holds."
