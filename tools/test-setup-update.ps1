#Requires -Version 5.1
# Copyright 2026 Julien Bombled
# Licensed under the Apache License, Version 2.0.
<#
.SYNOPSIS
Prove that the installer updates a folder whose Winsight servers are running.
.DESCRIPTION
Compiles the installer with /DUpdateTest (other identity, no Start menu entries, no stop
switch removal), installs it into a working folder reached through a junction, updates it
with running servers in several situations, then uninstalls it. Prints one pass/fail line
per check. Only processes started by this script are ever stopped by it.
The configuration helper adds a few lines to the real %LOCALAPPDATA%\Winsight\logs: this is
the only trace left outside the working folder.
.PARAMETER PayloadDirectory
Release folder built by build-setup.ps1.
.PARAMETER OutputDirectory
Fresh working folder, deleted at the end. After a failure only its logs folder is kept.
.PARAMETER CompilerPath
Path to the Inno Setup 6 compiler.
.EXAMPLE
.\tools\test-setup-update.ps1 -PayloadDirectory .\artifacts\setup\winsight-0.9.1-win-x64
.NOTES
Exit codes: 0 all checks passed, 2 prerequisite missing, 3 a check failed.
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '', Justification = 'A check report read by a person, like release-preflight.ps1.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'The script asks once, for the whole run.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$PayloadDirectory,
    [Parameter()][string]$OutputDirectory = '',
    [Parameter()][string]$CompilerPath = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ExitOk = 0
$ExitPrerequisite = 2
$ExitCheckFailed = 3
$ExitCannotProceed = 7
$SetupLimitSeconds = 120
$HandshakeLimitMs = 20000
$ProcessExitLimitMs = 10000
$StartIntervalMs = 50
$LoopAliveLimit = 60
$DeleteRetries = 40
$DeleteRetryMs = 250
$ServerName = 'winsight-mcp.exe'
# The junction is created without elevation: Inno Setup 6.7 and later would refuse to follow it.
$QuietSetup = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOREDIRECTIONGUARD'
$RealAppId = '{8EFBA872-AF72-4F33-973B-619BA501DDC6}'
$UninstallRoot = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'

$script:failures = 0
$script:started = New-Object System.Collections.Generic.List[System.Diagnostics.Process]

function Write-Check {
    param([string]$Status, [string]$Name, [string]$Detail = '')
    $line = '[{0}] {1}' -f $Status, $Name
    if ($Detail) { $line += ' - ' + $Detail }
    $color = switch ($Status) { 'PASS' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host $line -ForegroundColor $color
    if ($Status -eq 'FAIL') { $script:failures++ }
}

function Test-Check {
    param([bool]$Condition, [string]$Name, [string]$Detail = '')
    $status = if ($Condition) { 'PASS' } else { 'FAIL' }
    Write-Check $status $Name $Detail
}

function Get-FileDigest {
    param([string]$Path)
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]'ReadWrite, Delete'))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)) } finally { $sha.Dispose(); $stream.Dispose() }
}

# Relative path -> digest for every file of a folder.
function Get-Snapshot {
    param([string]$Directory)
    $root = (Get-Item -LiteralPath $Directory).FullName.TrimEnd('\')
    $snapshot = @{}
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File -Force) {
        $snapshot[$file.FullName.Substring($root.Length + 1)] = Get-FileDigest $file.FullName
    }
    return $snapshot
}

function Test-Unchanged {
    param([hashtable]$Before, [string]$Name)
    $after = Get-Snapshot $script:installDirectory
    $changed = @(@($Before.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object {
        -not $Before.ContainsKey($_) -or -not $after.ContainsKey($_) -or $Before[$_] -ne $after[$_] })
    Test-Check ($changed.Count -eq 0) "$Name no file replaced" ("{0} changed: {1}" -f $changed.Count, (($changed | Select-Object -First 4) -join ', '))
}

function Test-ServerFile {
    param([string]$Name)
    Test-Check (Test-Path -LiteralPath (Join-Path $script:installDirectory $ServerName)) "$Name $ServerName in place"
    $aside = @(Get-ChildItem -LiteralPath $script:installDirectory -Filter '*.old' -Recurse -File)
    Test-Check ($aside.Count -eq 0) "$Name no .old file left" "$($aside.Count) found"
}

function Test-PayloadCopy {
    param([string]$Name)
    $different = @($script:payloadDigests.Keys | Where-Object {
        $path = Join-Path $script:installDirectory $_
        -not (Test-Path -LiteralPath $path) -or (Get-FileDigest $path) -ne $script:payloadDigests[$_] })
    Test-Check ($different.Count -eq 0) "$Name every file equals the payload" ("{0} of {1} differ: {2}" -f $different.Count, $script:payloadDigests.Count, (($different | Select-Object -First 4) -join ', '))
}

# A marked file differs from the payload, so "replaced" can be proven. A trailing space keeps
# the JSON files valid and does not stop a program or a library from loading.
function Set-Marked {
    foreach ($relative in $script:payloadDigests.Keys) {
        $path = Join-Path $script:installDirectory $relative
        if (-not (Test-Path -LiteralPath $path) -or (Get-FileDigest $path) -ne $script:payloadDigests[$relative]) { continue }
        $stream = [IO.File]::Open($path, [IO.FileMode]::Append)
        try { $stream.WriteByte(0x20) } finally { $stream.Dispose() }
    }
}

function New-ChildProcess {
    param([string]$Path, [string]$Arguments = '', [hashtable]$Environment = @{})
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $Path
    $info.Arguments = $Arguments
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($key in $Environment.Keys) { $info.EnvironmentVariables[$key] = $Environment[$key] }
    $process = [Diagnostics.Process]::Start($info)
    $script:started.Add($process)
    $process.BeginErrorReadLine()
    return $process
}

# A server whose standard input is closed ends by itself: it stays open as long as the process object.
function Start-Server {
    param([string]$Directory)
    return New-ChildProcess (Join-Path $Directory $ServerName) '' @{ WINSIGHT_OUTPUT_DIR = $script:serverOutput }
}

# An answer to initialize proves that the server loaded its files and runs.
function Test-Answer {
    param([Diagnostics.Process]$Server)
    $request = "`n" + '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"setup-update-test","version":"1"}}}' + "`n"
    $bytes = [Text.Encoding]::ASCII.GetBytes($request)
    try {
        $Server.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
        $Server.StandardInput.BaseStream.Flush()
        $read = $Server.StandardOutput.ReadLineAsync()
        return $read.Wait($HandshakeLimitMs) -and $null -ne $read.Result -and $read.Result.Contains('"result"')
    } catch { return $false }
}

function Start-FolderServerSet {
    param([string]$Name)
    # The first one by the real path, the others through the junction.
    $script:servers = @((Start-Server $script:realInstallDirectory), (Start-Server $script:installDirectory), (Start-Server $script:installDirectory))
    $answered = @($script:servers | Where-Object { Test-Answer $_ }).Count
    Test-Check ($answered -eq $script:servers.Count) "$Name servers of the folder answer" "$answered of $($script:servers.Count)"
}

function Test-Alive {
    param([Diagnostics.Process[]]$Processes, [string]$Name)
    $alive = @($Processes | Where-Object { -not $_.HasExited }).Count
    Test-Check ($alive -eq $Processes.Count) $Name "$alive of $($Processes.Count) alive"
}

function Stop-Started {
    param([Diagnostics.Process]$Process)
    try {
        if (-not $Process.HasExited) { $Process.Kill() }
        $Process.WaitForExit($ProcessExitLimitMs) | Out-Null
    } catch [InvalidOperationException], [ComponentModel.Win32Exception] {
        # It ended between the test and the call; anything still alive is reported by the check below.
        Write-Verbose $_.Exception.Message
    }
}

# Runs a setup or uninstall program; returns its exit code, or 'timeout' after killing its tree.
function Invoke-Program {
    param([string]$Path, [string]$Arguments, [scriptblock]$WhileRunning = $null)
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $Path
    $info.Arguments = $Arguments
    $info.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($info)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not $process.HasExited) {
        if ($watch.Elapsed.TotalSeconds -gt $SetupLimitSeconds) {
            & "$env:SystemRoot\System32\taskkill.exe" /PID $process.Id /T /F | Out-Null
            return 'timeout'
        }
        if ($WhileRunning) { & $WhileRunning; Start-Sleep -Milliseconds 5 } else { Start-Sleep -Milliseconds 100 }
    }
    $process.WaitForExit()
    Write-Check 'INFO' ('{0} ran for {1:N1} s' -f [IO.Path]::GetFileName($Path), $watch.Elapsed.TotalSeconds)
    return $process.ExitCode
}

function Invoke-Setup {
    param([string]$Step, [string]$Arguments = '', [scriptblock]$WhileRunning = $null)
    $line = '{0} "/DIR={1}" "/LOG={2}" {3}' -f $QuietSetup, $script:installDirectory, (Join-Path $script:logs "$Step.log"), $Arguments
    return Invoke-Program $script:setup $line $WhileRunning
}

# What the test must leave as it found it.
function Get-RealState {
    $state = [ordered]@{}
    $key = Join-Path $UninstallRoot ($RealAppId + '_is1')
    $directory = Join-Path $env:LOCALAPPDATA 'Programs\Winsight'
    $values = 'absent'
    if (Test-Path -LiteralPath $key) {
        $item = Get-Item -LiteralPath $key
        $values = (@($item.GetValueNames() | Sort-Object | ForEach-Object { "$_=$($item.GetValue($_))" })) -join ';'
        $location = [string]$item.GetValue('InstallLocation')
        if ($location) { $directory = $location }
    }
    $state['uninstall key'] = $values
    $group = Join-Path ([Environment]::GetFolderPath('Programs')) 'Winsight'
    $state['Start menu group'] = 'absent'
    if (Test-Path -LiteralPath $group) {
        $state['Start menu group'] = (@(Get-ChildItem -LiteralPath $group -Recurse -File | Sort-Object FullName |
            ForEach-Object { '{0}|{1}|{2}' -f $_.Name, $_.LastWriteTimeUtc.Ticks, (Get-FileDigest $_.FullName) })) -join ';'
    }
    foreach ($entry in @(@('stop switch', (Join-Path $env:LOCALAPPDATA 'Winsight\stop')), @('installed server', (Join-Path $directory $ServerName)))) {
        $state[$entry[0]] = if (Test-Path -LiteralPath $entry[1]) { Get-FileDigest $entry[1] } else { 'absent' }
    }
    return $state
}

function Remove-WorkingFolder {
    # The junction first, without following it.
    if (Test-Path -LiteralPath $script:junction) { [IO.Directory]::Delete($script:junction, $false) }
    # After a failure the logs are what explains it.
    $targets = @($script:work)
    if ($script:failures -gt 0) { $targets = @(Get-ChildItem -LiteralPath $script:work -Force | Where-Object { $_.Name -ne 'logs' } | ForEach-Object { $_.FullName }) }
    foreach ($target in $targets) {
        for ($attempt = 1; $attempt -le $DeleteRetries -and (Test-Path -LiteralPath $target); $attempt++) {
            try { Remove-Item -LiteralPath $target -Recurse -Force } catch {
                if ($attempt -eq $DeleteRetries) { Write-Check 'FAIL' 'Working folder deleted' $_.Exception.Message }
                else { Start-Sleep -Milliseconds $DeleteRetryMs }
            }
        }
    }
}

$repository = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path -LiteralPath $CompilerPath)) { Write-Error 'Install Inno Setup 6.3 or later, or pass -CompilerPath.' -ErrorAction Continue; exit $ExitPrerequisite }
if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory $ServerName))) { Write-Error "No $ServerName in $PayloadDirectory. Build it with build-setup.ps1." -ErrorAction Continue; exit $ExitPrerequisite }
$payload = (Get-Item -LiteralPath $PayloadDirectory).FullName.TrimEnd('\')
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $repository 'artifacts\setup-update-test' }
$script:work = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if ((Test-Path -LiteralPath $script:work) -and @(Get-ChildItem -LiteralPath $script:work -Force | Where-Object { $_.Name -ne 'logs' }).Count -gt 0) {
    Write-Error "The working folder is not empty: $script:work" -ErrorAction Continue
    exit $ExitPrerequisite
}
if (-not $PSCmdlet.ShouldProcess($script:work, 'Install, update and uninstall a test build of Winsight')) { exit $ExitOk }

$script:logs = Join-Path $script:work 'logs'
$script:junction = Join-Path $script:work 'junction'
$script:serverOutput = Join-Path $script:work 'server-output'
$real = Join-Path $script:work 'real'
$script:installDirectory = Join-Path $script:junction 'Winsight Test'
$script:realInstallDirectory = Join-Path $real 'Winsight Test'
# Its name starts like the installation folder: setup must not take one for the other.
$siblingDirectory = Join-Path $script:junction 'Winsight Test 2'
$script:servers = @()
$sibling = $null
$before = $null
$total = [Diagnostics.Stopwatch]::StartNew()

try {
    if (Test-Path -LiteralPath $script:logs) { Remove-Item -LiteralPath $script:logs -Recurse -Force }
    foreach ($directory in @($script:logs, $real, $script:serverOutput)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }
    New-Item -ItemType Junction -Path $script:junction -Target $real | Out-Null

    # Step 0: a test build, and the state of the real installation.
    [xml]$properties = Get-Content -LiteralPath (Join-Path $repository 'Directory.Build.props') -Raw
    $version = [string]$properties.Project.PropertyGroup.Version
    $setupDirectory = Join-Path $script:work 'setup'
    $compileLog = Join-Path $script:logs 'compile.log'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $CompilerPath '/DUpdateTest' "/DPayloadDir=$payload" "/DSetupOutputDir=$setupDirectory" "/DAppVersion=$version" (Join-Path $repository 'installer\winsight.iss') *> $compileLog
    } finally { $ErrorActionPreference = $previous }
    $compiled = $LASTEXITCODE
    $engine = Select-String -LiteralPath $compileLog -Pattern 'Compiler engine version: (.+)$' | Select-Object -First 1
    if ($engine) { Write-Check 'INFO' ('Compiler: ' + $engine.Matches[0].Groups[1].Value) }
    $script:setup = Join-Path $setupDirectory "Winsight-UpdateTest-Setup-$version-win-x64.exe"
    # A script without the switch builds the real product under another name: never run that.
    if ($compiled -ne 0 -or -not (Test-Path -LiteralPath $script:setup)) { throw "No test setup was produced (compiler exit $compiled). See $compileLog" }
    Write-Check 'PASS' '0 test setup compiled'
    $before = Get-RealState
    $script:payloadDigests = Get-Snapshot $payload

    # Step 1: first installation.
    $code = Invoke-Setup 'step1'
    Test-Check ($code -eq 0) '1 first installation through a junction' "exit $code"
    $manifest = Join-Path $script:installDirectory 'client-registration.json'
    $registered = if (Test-Path -LiteralPath $manifest) { (Get-Content -LiteralPath $manifest -Raw).Trim() } else { 'missing' }
    Test-Check ($registered -eq '[]') '1 no client registered' $registered
    if ($code -ne 0) { throw 'Nothing to update: the first installation failed.' }

    # Step 2: marked files, running servers.
    Set-Marked
    Copy-Item -LiteralPath $payload -Destination $siblingDirectory -Recurse
    $sibling = Start-Server $siblingDirectory
    Test-Check (Test-Answer $sibling) '2 sibling server answers'
    Start-FolderServerSet '2 marked'

    # Step 3: the person asked setup not to close applications.
    Test-Alive (@($script:servers) + $sibling) '3 servers alive before setup'
    $snapshot = Get-Snapshot $script:installDirectory
    $code = Invoke-Setup 'step3' '/NOCLOSEAPPLICATIONS'
    Test-Check ($code -eq $ExitCannotProceed) '3 /NOCLOSEAPPLICATIONS with running servers is refused' "exit $code"
    Test-Alive (@($script:servers) + $sibling) '3 servers still alive'
    Test-Unchanged $snapshot '3'
    Test-ServerFile '3'

    # Step 4: something that setup cannot stop keeps the server file. The holder is a process of
    # its own so that a setup which closes applications cannot take the test down with it.
    foreach ($server in $script:servers) { Stop-Started $server }
    Test-Alive @($sibling) '4 sibling alive before setup'
    $snapshot = Get-Snapshot $script:installDirectory
    $hold = '$s = [IO.File]::Open($env:HELD_FILE, ''Open'', ''Read'', ''Read''); [Console]::Out.WriteLine(''held''); [Console]::In.ReadLine() | Out-Null; $s.Dispose()'
    $holder = New-ChildProcess "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" ('-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($hold))) @{ HELD_FILE = (Join-Path $script:installDirectory $ServerName) }
    $ready = $holder.StandardOutput.ReadLineAsync()
    Test-Check ($ready.Wait($HandshakeLimitMs) -and $ready.Result -eq 'held') '4 server file held without delete sharing'
    $code = Invoke-Setup 'step4'
    Test-Check ($code -eq $ExitCannotProceed) '4 setup refuses a server file that stays in use' "exit $code"
    Test-Check (-not $holder.HasExited) '4 the holder was not closed'
    if (-not $holder.HasExited) {
        $holder.StandardInput.WriteLine()
        $holder.StandardInput.Close()
        $holder.WaitForExit($ProcessExitLimitMs) | Out-Null
    }
    Stop-Started $holder
    Test-Unchanged $snapshot '4'
    Test-ServerFile '4'
    # Marked before the servers start: a loaded library cannot be written.
    Set-Marked
    Start-FolderServerSet '4 restarted'

    # Step 5: a normal update while a client keeps starting its server.
    Test-Alive (@($script:servers) + $sibling) '5 servers alive before setup'
    $script:loop = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
    $script:refused = 0
    $script:sinceStart = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Setup 'step5' '' {
        if ($script:sinceStart.ElapsedMilliseconds -lt $StartIntervalMs) { return }
        if (@($script:loop | Where-Object { -not $_.HasExited }).Count -ge $LoopAliveLimit) { return }
        $script:sinceStart.Restart()
        try {
            $process = Start-Server $script:installDirectory
            $process.BeginOutputReadLine()
            $script:loop.Add($process)
        } catch { $script:refused++ }
    }
    Test-Check ($code -eq 0) '5 update with running servers succeeds' "exit $code"
    $log = Join-Path $script:logs 'step5.log'
    $stopped = @(Select-String -LiteralPath $log -Pattern 'Stopped server (\d+)' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value })
    $known = @($script:servers | Where-Object { $stopped -contains $_.Id }).Count
    Test-Check ($known -eq $script:servers.Count) '5 the setup log names the stopped servers' "$known of $($script:servers.Count)"
    Test-Alive @($sibling) '5 sibling alive'
    Test-PayloadCopy '5'
    Test-ServerFile '5'
    $ended = @($script:loop | Where-Object { $_.HasExited }).Count
    Write-Check 'INFO' ('5 client loop: {0} started, {1} refused, {2} ended during setup, {3} alive afterwards' -f $script:loop.Count, $script:refused, $ended, ($script:loop.Count - $ended))
    foreach ($process in @($script:loop) + @($script:servers)) { Stop-Started $process }

    # Step 6: the command line of the measured failure.
    Set-Marked
    Start-FolderServerSet '6 marked'
    Test-Alive (@($script:servers) + $sibling) '6 servers alive before setup'
    $code = Invoke-Setup 'step6' '/CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS'
    Test-Check ($code -eq 0) '6 /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS succeeds' "exit $code"
    $remaining = @($script:servers | Where-Object { -not $_.WaitForExit($ProcessExitLimitMs) }).Count
    Test-Check ($remaining -eq 0) '6 servers of the folder stopped' "$remaining still alive"
    Test-Alive @($sibling) '6 sibling alive'
    Test-PayloadCopy '6'
    Test-ServerFile '6'
} catch {
    Write-Check 'FAIL' 'Test interrupted' ('{0} (line {1})' -f $_.Exception.Message, $_.InvocationInfo.ScriptLineNumber)
} finally {
    # Step 7: leave nothing behind.
    foreach ($process in $script:started) { Stop-Started $process }
    $left = @($script:started | Where-Object { -not $_.HasExited }).Count
    Test-Check ($left -eq 0) '7 every process of the test ended' "$left alive"
    $uninstaller = Join-Path $script:realInstallDirectory 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        $code = Invoke-Program $uninstaller ('{0} "/LOG={1}"' -f $QuietSetup, (Join-Path $script:logs 'uninstall.log'))
        Test-Check ($code -eq 0) '7 test build uninstalled' "exit $code"
        # The uninstaller removes its own file after it returned.
        for ($attempt = 1; $attempt -le $DeleteRetries -and (Test-Path -LiteralPath $uninstaller); $attempt++) { Start-Sleep -Milliseconds $DeleteRetryMs }
    }
    Remove-WorkingFolder
    if ($before) {
        $after = Get-RealState
        foreach ($name in $before.Keys) { Test-Check ($before[$name] -eq $after[$name]) "7 real $name unchanged" }
    }
}

Write-Check 'INFO' ('Total: {0:N0} s' -f $total.Elapsed.TotalSeconds)
if ($script:failures -gt 0) {
    Write-Host "$($script:failures) check(s) failed. Logs: $script:logs" -ForegroundColor Red
    exit $ExitCheckFailed
}
Write-Host 'All checks passed.' -ForegroundColor Green
exit $ExitOk
