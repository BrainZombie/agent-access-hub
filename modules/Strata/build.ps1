[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir, [switch]$ViewOnly)
$ErrorActionPreference = 'Stop'
if ($OutputDir -notmatch '^(?:[A-Za-z]:[\\/]|\\\\)') { throw 'OutputDir must be absolute.' }
$OutputDir = [IO.Path]::GetFullPath($OutputDir)
$view = Join-Path $OutputDir 'views\Strata'
$cli = Join-Path $OutputDir 'tools\Strata'
function Build-StrataProject([string]$project, [string]$target) {
    dotnet publish (Join-Path $PSScriptRoot $project) -c Release -o $target --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project ($LASTEXITCODE)" }
}
Build-StrataProject 'StrataPanel\HubView.Strata.csproj' $view
if ($ViewOnly) { return }
Build-StrataProject 'StrataCtl\StrataCtl.csproj' $cli
