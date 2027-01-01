[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir,[switch]$Test)
$ErrorActionPreference = 'Stop'
$app = [IO.Path]::GetFullPath($OutputDir)
$tools = Join-Path $app 'tools\Coordination'
dotnet publish "$PSScriptRoot\Host\HubCoord.csproj" -c Release -o $tools -v quiet --nologo
if ($LASTEXITCODE) { throw 'Coordinator build failed' }
dotnet publish "$PSScriptRoot\View\HubView.Coordination.csproj" -c Release -o "$app\views\Coordination" -v quiet --nologo
if ($LASTEXITCODE) { throw 'Coordination view build failed' }
Push-Location "$PSScriptRoot\Berth"
try {
    go build -trimpath -buildvcs=false -ldflags '-s -w' -o "$tools\BerthSafe.exe" .
    if ($LASTEXITCODE) { throw 'BerthSafe build failed' }
    if ($Test) {
        go test -count=1 ./...
        if ($LASTEXITCODE) { throw 'Cooperative handoff checks failed' }
    }
} finally { Pop-Location }
if ($Test) {
    dotnet run --project "$PSScriptRoot\Plan\Tests\Hub.Plan.Tests.csproj" -c Release
    if ($LASTEXITCODE) { throw 'Resource planner checks failed' }
    python -I -B -S "$PSScriptRoot\Tests\test_gate.py"
    if ($LASTEXITCODE) { throw 'Worker gate checks failed' }
}
