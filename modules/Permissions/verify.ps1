#requires -Version 7.0
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot 'obj\smoke\out'),
    [switch]$LiveShell,
    [switch]$LiveScopes
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $OutputDir).Path
function New-HiddenProbe([string]$FileName) {
    $cfg = [Diagnostics.ProcessStartInfo]::new($FileName)
    $cfg.UseShellExecute = $false
    $cfg.CreateNoWindow = $true
    $cfg.RedirectStandardInput = $true
    $cfg.RedirectStandardOutput = $true
    $cfg.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $cfg.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $cfg
}
function Close-TestProcess([Diagnostics.Process]$Child) {
    try {
        if (!$Child.HasExited) {
            $Child.StandardInput.Close()
            if (!$Child.WaitForExit(3000)) { $Child.Kill(); $Child.WaitForExit() }
        }
    } finally { $Child.Dispose() }
}
function Read-ShellReading([Diagnostics.Process]$Probe, [string]$Command) {
    $Probe.StandardInput.WriteLine($Command)
    $Probe.StandardInput.Flush()
    $reply = $Probe.StandardOutput.ReadLineAsync()
    if (!$reply.Wait(10000) -or !$reply.Result) { throw 'No shell reply' }
    if ([Text.Encoding]::UTF8.GetByteCount($reply.Result) -gt 65536) { throw 'Oversized reply' }
    $sample = $reply.Result | ConvertFrom-Json
    if ($sample.schema -ne 1 -or $sample.module -ne 'Shell' -or $sample.state -eq 'error') { throw 'Invalid shell response' }
    $sample
}
foreach ($target in @('views\Permissions\HubView.Permissions.dll','tools\Permissions\AgentPermissions.exe','modules\HubProbe.Shell.exe')) {
    if (!(Test-Path -LiteralPath (Join-Path $root $target) -PathType Leaf)) { throw "Missing $target" }
}
$cfg = New-HiddenProbe (Join-Path $root 'tools\Permissions\AgentPermissions.exe')
$cfg.ArgumentList.Add('--json')
$cfg.Environment['AGENTHUB_WORKSPACE'] = $root
$monitor = [Diagnostics.Process]::Start($cfg)
try {
    $text = $monitor.StandardOutput.ReadToEndAsync()
    if (!$monitor.WaitForExit(10000) -or !$text.Wait(2000)) { throw 'Monitor timed out' }
    if ($monitor.ExitCode -notin 0,2,3) { throw 'Monitor failed' }
    $report = $text.Result | ConvertFrom-Json
    if ($report.Schema -ne 1 -or $null -eq $report.Processes -or $report.Scope -ne 'Permissions') { throw 'Unexpected monitor schema' }
    if ($report.ObserverLimited -ne @($report.Processes | Where-Object ObserverLimited).Count) { throw 'Invalid observer evidence count' }
    $checked = 0
    foreach ($row in $report.Processes) {
        if (!$row.BornUtc -or $row.Started -le 0 -or !$row.ElevationAdvice -or
            $row.TokenState -notin 'standard','unknown','elevated' -or
            $row.RuleState -notin 'none','denied','unchecked','allowed') { throw 'Missing permission evidence' }
        if ($row.Image -in 'agy.exe','antigravity.exe','antigravity-tools.exe' -or
            $row.PSObject.Properties.Name -contains 'CommandLine') { throw 'Unexpected process details' }
        if ($row.Role -like 'CUA Guard*' -or $row.Checks.Count -lt 2) { continue }
        if (!$row.Checks[0].EndsWith($root) -or !$row.Checks[1].EndsWith($root)) { throw 'Unexpected workspace' }
        $checked++
    }
    "PASS monitor schema, workspace checks on $checked processes"
} finally { Close-TestProcess $monitor }
$cfg = New-HiddenProbe (Join-Path $root 'modules\HubProbe.Shell.exe')
$cfg.ArgumentList.Add('--stream')
$probe = [Diagnostics.Process]::Start($cfg)
try {
    $first = Read-ShellReading $probe 'sample'
    if ($LiveShell) {
        # Run inside a recognized agent PowerShell session. No test process is left running.
        $cfg = New-HiddenProbe (Join-Path $env:WINDIR 'System32\cmd.exe')
        $cfg.ArgumentList.Add('/d')
        $cfg.ArgumentList.Add('/q')
        $child = [Diagnostics.Process]::Start($cfg)
        try {
            $seen = $child.Id
            Start-Sleep -Milliseconds 1200
            $child.StandardInput.WriteLine('exit 0')
            $child.StandardInput.Close()
            if (!$child.WaitForExit(2000) -or $child.ExitCode -ne 0) { throw 'Test shell did not exit' }
        } finally { Close-TestProcess $child }
    }
    $second = Read-ShellReading $probe 'details'
    if ($LiveShell) {
        $match = @($second.details | Where-Object { $_ -match "pwsh #$PID \u2192 cmd #$seen$" })
        if ($match.Count -ne 1) { throw 'No event. Run -LiveShell in a recognized agent PowerShell 7 session.' }
        if (($second.details -join ' ') -match 'exit 0') { throw 'Command contents appeared in the report' }
        'PASS observed a 1.2 s child which exited between samples'
    }
    'PASS shell stream, sample and details'
} finally { Close-TestProcess $probe }
if ($LiveScopes) {
    & (Join-Path $PSScriptRoot 'obj\smoke\build\MonitorTests.exe') --live
    if ($LASTEXITCODE) { throw 'Scope verification failed' }
}
