# Offline tests. Use only trusted builds of the checks being tested.
[CmdletBinding()]
param([string]$Modules = (Join-Path $PSScriptRoot '..\..\out\dev\app\modules'))
$ErrorActionPreference = 'Stop'
$Modules = (Resolve-Path -LiteralPath $Modules).Path
$fixtures = Join-Path $PSScriptRoot ('obj\smoke\fixtures-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtures)
$encoding = [Text.UTF8Encoding]::new($false, $true)

# Check the published apphosts, not the project setting. A console subsystem
# creates a hidden conhost even when CreateNoWindow is set.
foreach ($file in Get-ChildItem -LiteralPath $Modules -Filter 'HubProbe.*.exe' -File) {
    $reader = [IO.BinaryReader]::new($file.OpenRead())
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE signature in $file" }
        # COFF file header (20 bytes), then 68 bytes to OptionalHeader.Subsystem.
        $reader.BaseStream.Position += 20 + 68
        if ($reader.ReadUInt16() -ne 2) { throw "$file must use the Windows GUI subsystem" }
    } finally { $reader.Dispose() }
}

function Invoke-AgentSample([string]$Id, [string[]]$Requests = @('sample','sample'), [string]$Settings = $fixtures, [switch]$Once) {
    $exe = [IO.Path]::GetFullPath((Join-Path $Modules "HubProbe.$Id.exe"))
    $info = [Diagnostics.ProcessStartInfo]::new($exe)
    if (!$Once) { $info.Arguments = '--stream' }
    elseif ($Requests[0] -eq 'details') { $info.Arguments = '--details' }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = $encoding
    foreach ($key in 'PI','DSH','ORCA','CLAUDE','CUA') {
        $info.EnvironmentVariables["AGENTHUB_" + $key + "_HOME"] = $Settings
    }
    $info.EnvironmentVariables['CODEX_HOME'] = $fixtures
    $info.EnvironmentVariables['AGENTHUB_CLAUDE_BIN'] = $Settings
    $info.EnvironmentVariables['AGENTHUB_DSH_PORT'] = ''
    $info.EnvironmentVariables['AGENTHUB_STRATA_PORT'] = '65536'
    $child = [Diagnostics.Process]::Start($info)
    try {
        if ($Once) { $child.StandardInput.Close() }
        foreach ($request in $Requests) {
            if (!$Once) { $child.StandardInput.WriteLine($request) }
            # The host waits for each reply before sending the next request or closing stdin.
            $reply = $child.StandardOutput.ReadLineAsync()
            if (!$reply.Wait(7000)) { throw "$Id timed out on $request" }
            $line = $reply.Result
            if (!$line) { throw "$Id missing response to $request" }
            $data = $line | ConvertFrom-Json
            if ($data.schema -ne 1 -or $data.module -cne $Id -or !$data.primary -or !$data.title -or
                $data.state -notin 'idle','ok','warning','error','busy' -or $null -eq $data.details -or
                $encoding.GetByteCount($line) -gt 65536) { throw "$Id invalid response" }
            if (($data | ConvertTo-Json -Compress) -match 'NONPUBLIC_SENTINEL|fixtures-[0-9a-f]+') { throw "$Id data exposure" }
            $data
        }
        $extra = $child.StandardOutput.ReadToEndAsync()
        if (!$Once) { $child.StandardInput.Close() }
        if (!$child.WaitForExit(7000)) { throw "$Id timed out on EOF" }
        if ($child.ExitCode -ne 0 -or $extra.Result.Length) { throw "$Id unexpected output or exit code" }
    }
    finally {
        if (!$child.HasExited) { $child.Kill() }
        $child.Dispose()
    }
}

foreach ($id in 'Agy','Claude','Cua','Dsh','Orca','Pi') {
    $readings = @(Invoke-AgentSample $id -Settings (Join-Path $fixtures 'missing'))
    if ('error' -in $readings.state) { throw "$id unexpected error" }
    if ($id -ne 'Cua' -and (!$readings[0].readiness -or $readings[0].readiness.authentication.state -ne 'unknown')) { throw "$id login overclaim" }
    if ($id -eq 'Agy' -and $readings[0].readiness.availability.state -ne 'unknown') { throw 'Antigravity must remain process-only' }
    Write-Host "PASS $id stream, absent config"
}
$settings = Join-Path $fixtures 'settings.json'
[IO.File]::WriteAllText($settings,
    '{"env":{"unused":"NONPUBLIC_SENTINEL"},"defaultProvider":"strata","permissions":{"deny":["Read(NONPUBLIC_SENTINEL)"],"allow":["NONPUBLIC_SENTINEL"]}}',
    $encoding)
$hash = (Get-FileHash -LiteralPath $settings).Hash
$claude = @(Invoke-AgentSample Claude)
if ($claude[0].state -ne 'warning') { throw 'Claude deny' }
if (($claude[0].details -join ' ') -notmatch 'deny.*Read') { throw 'Claude category' }
$pi = @(Invoke-AgentSample Pi @('sample','details','sample'))
if ($pi[0].state -eq 'error' -or $pi[1].state -ne 'error' -or $pi[2].state -eq 'error') { throw 'Pi mode isolation' }
$sample = Invoke-AgentSample Pi sample -Once
$details = Invoke-AgentSample Pi details -Once
if ($sample.state -ne $pi[0].state -or $details.state -ne 'error' -or $details.primary -cne $pi[1].primary) {
    throw 'Pi one-shot sample or --details'
}
if ((Get-FileHash -LiteralPath $settings).Hash -ne $hash) { throw 'Config modified' }
Write-Host 'PASS rule categories, private fields, manual query isolation, config unchanged'
$bins = Join-Path $fixtures 'isolated-cli'
$pkg = Join-Path $bins 'node_modules\@anthropic-ai\claude-code'
[void][IO.Directory]::CreateDirectory((Join-Path $pkg 'bin'))
$shim = Join-Path $bins 'claude.cmd'
$manifest = Join-Path $pkg 'package.json'
$stub = Join-Path $pkg 'bin\claude.exe'
[IO.File]::WriteAllText($shim,'@echo NONPUBLIC_SENTINEL',$encoding)
[IO.File]::WriteAllText($manifest,'{"name":"@anthropic-ai/claude-code","version":"2.1.2","bin":{"claude":"bin/claude.exe"}}',$encoding)
[IO.File]::WriteAllText($stub,'MZ NONPUBLIC_SENTINEL',$encoding)
$broken = @(Invoke-AgentSample Claude -Settings $bins)
if ($broken[0].state -ne 'warning' -or $broken[0].primary -notmatch '2\.1\.2') { throw 'Placeholder accepted' }
if ($broken[0].readiness.installation.state -ne 'partial' -or $broken[0].readiness.availability.state -ne 'no') { throw 'Incomplete entry status' }
Copy-Item -LiteralPath (Join-Path $Modules 'HubProbe.Claude.exe') -Destination $stub -Force
$native = @(Invoke-AgentSample Claude -Settings $bins)
if ($native[0].state -ne 'ok' -or $native[0].primary -notmatch '2\.1\.2') { throw 'Native entry missed' }
if ($native[0].readiness.installation.state -ne 'yes' -or $native[0].readiness.authentication.state -ne 'unknown' -or
    $native[0].readiness.availability.state -ne 'unknown') { throw 'Installation is not authentication or inference' }
[IO.File]::WriteAllText($manifest,'{"name":"@anthropic-ai/claude-code","version":"1.0.0","bin":{"claude":"cli.js"}}',$encoding)
[IO.File]::WriteAllText((Join-Path $pkg 'cli.js'),'NONPUBLIC_SENTINEL',$encoding)
if ((Invoke-AgentSample Claude -Settings $bins)[0].state -ne 'ok') { throw 'Legacy entry missed' }
[IO.File]::WriteAllText($manifest,'{"name":"@anthropic-ai/claude-code","version":"3.0.0","bin":{"claude":"unknown"}}',$encoding)
if ((Invoke-AgentSample Claude -Settings $bins)[0].state -ne 'warning') { throw 'Unknown npm schema' }
Write-Host 'PASS isolated Claude entry, native package, stub, legacy and unknown layouts'
$badRoot = @(Invoke-AgentSample Claude -Settings 'relative')
if ($badRoot[0].state -ne 'error') { throw 'Invalid override accepted' }
[IO.File]::WriteAllText((Join-Path $fixtures 'window-status.json'),'{"checked":"2025-01-01T00:00:00Z","caches":1}', $encoding)
[IO.File]::WriteAllText((Join-Path $fixtures 'activity.jsonl'),'partial line', $encoding)
$cua = @(Invoke-AgentSample Cua)
if ($cua[0].state -ne 'warning') { throw 'CUA missing evidence' }
Write-Host 'PASS invalid override, incomplete monitor evidence'

# A valid document with a different shape must preserve basic detection.
$other = Join-Path $fixtures 'future'
[void][IO.Directory]::CreateDirectory($other)
[IO.File]::WriteAllText((Join-Path $other 'settings.json'),
    '{"permissions":{"deny":{"newField":"NONPUBLIC_SENTINEL"}},"defaultProvider":{"name":"NONPUBLIC_SENTINEL"}}', $encoding)
[IO.File]::WriteAllText((Join-Path $other 'window-status.json'),
    '{"newSchema":{"checked":"NONPUBLIC_SENTINEL"}}', $encoding)
$unsupported = -join ([char[]](0x5f85,0x9002,0x914d))
foreach ($id in 'Claude','Cua','Pi') {
    $sample = @(Invoke-AgentSample $id -Settings $other)
    if ($sample[0].title -ne $unsupported -or $sample[0].state -ne 'warning' -or !$sample[0].secondary) {
        throw "$id format change not detected"
    }
    Write-Host "PASS $id incompatible schema"
}
